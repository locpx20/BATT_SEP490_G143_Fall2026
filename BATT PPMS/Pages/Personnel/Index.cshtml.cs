using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using BATT_PPMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace BATT_PPMS.Pages.Personnel
{
    public class IndexModel : BasePageModel
    {
        private readonly AppDbContext _context;

        public IndexModel(AppDbContext context)
        {
            _context = context;
        }

        // ── Output ──────────────────────────────────────────────────────────
        public List<PlanGroup> Plans { get; set; } = new();
        public List<User> AvailableStaff { get; set; } = new();
        public IReadOnlyDictionary<string, ShiftProductionPlan> ShiftPlans { get; private set; }
            = new Dictionary<string, ShiftProductionPlan>();

        [TempData]
        public string? SuccessMessage { get; set; }

        [TempData]
        public string? ErrorMessage { get; set; }

        [TempData]
        public string? DeleteErrorMessage { get; set; }

        public bool CanCreatePlan { get; set; }
        public bool IsEditingPlan => !string.IsNullOrEmpty(EditShift);
        public bool EditingShiftAlreadyOff { get; private set; }
        public IReadOnlyList<string> ExistingCreateShifts { get; private set; } = [];
        public IReadOnlyList<string> ExpiredCreateShifts { get; private set; } = [];
        public List<PersonnelAssignment> ShiftWorkers { get; private set; } = [];
        public List<ShiftWorkerAbsence> ShiftAbsences { get; private set; } = [];
        public bool AbsenceStorageAvailable { get; private set; }
        public List<AbsenceRequestRow> PendingAbsenceRequests { get; private set; } = [];
        public List<AbsenceShiftOption> StaffAbsenceChoices { get; private set; } = [];
        public sealed record AbsenceRequestRow(ShiftWorkerAbsence Request, string WorkerName, string Username, string AssignedStages, string WorkerRole);
        public List<User> AbsenceReplacementCandidates { get; private set; } = [];
        public sealed record AbsenceShiftOption(DateOnly Day, string Shift);
        public DateOnly? AbsenceDate { get; private set; }
        public string? AbsenceShift { get; private set; }
        public string AbsenceWorkerName { get; private set; } = "";
        public string AbsenceAssignedStages { get; private set; } = "";
        public string StaffAbsenceShiftStartAt => AbsenceDate is { } day && AbsenceShift is { } shift
            ? ShiftStart(day, shift).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) : "";
        public string StaffAbsenceShiftEndAt => AbsenceDate is { } day && AbsenceShift is { } shift
            ? ProductionFlow.ShiftEnd(day, shift)!.Value.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) : "";
        public string StaffAbsenceDefaultStoppedAt
        {
            get
            {
                if (AbsenceDate is not { } day || AbsenceShift is not { } shift) return "";
                var start = ShiftStart(day, shift);
                var latest = ProductionFlow.ShiftEnd(day, shift)!.Value.AddMinutes(-1);
                if (ProductionFlow.Now >= latest) return "";
                return start.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            }
        }
        public string EditWorkerScheduleJson { get; private set; } = "[]";
        public sealed record PlanMachine(string MachineCode, string MachineName, string Status, bool Stopped, string? Repair);
        public sealed record PlanMachineStage(string Name, List<PlanMachine> Machines);
        public sealed record PlanContext(decimal? TotalKg, Dictionary<string, decimal> ExpectedByShift, List<PlanMachineStage> Stages);
        public bool IsStaffView => IsStaff;
        public bool IsOwnerView => IsOwner;
        public bool IsWarehouseView => IsWarehouseStaff;
        public List<AppNotification> WarehousePlanNotices { get; private set; } = [];
        public int StaffWorkerId => CurrentUserId;
        public DateOnly StaffWeekStart { get; private set; }
        public DateOnly SelectedScheduleDate { get; private set; }
        public bool IsDaySchedule => string.Equals(ScheduleView, "day", StringComparison.OrdinalIgnoreCase);
        public DateOnly? PreviousStaffWeek => StaffWeekStart.DayNumber >= 7 ? StaffWeekStart.AddDays(-7) : null;
        public DateOnly? NextStaffWeek => StaffWeekStart.AddDays(6).DayNumber <= DateOnly.MaxValue.DayNumber - 7
            ? StaffWeekStart.AddDays(7) : null;
        public bool InvalidStaffWeek { get; private set; }
        public IReadOnlyDictionary<(DateOnly Date, string Shift), StaffShift> StaffWeekSchedule { get; private set; }
            = new Dictionary<(DateOnly Date, string Shift), StaffShift>();
        public IReadOnlyList<ShiftWorkerAbsence> ScheduleAbsences { get; private set; } = [];
        public static string NormalizeAssignmentStatus(string? status) => status switch
        {
            "Done" or "Completed" => "Completed",
            "In Progress" or "InProgress" => "InProgress",
            "Cancelled" => "Cancelled",
            "Assigned" or null or "" => "Assigned",
            _ => status
        };
        public static string AssignmentStatusLabel(string? status) => NormalizeAssignmentStatus(status) switch
        {
            "Completed" => "Hoàn thành",
            "InProgress" => "Đang thực hiện",
            "Rejected" => "Thủ kho từ chối",
            "Cancelled" => "Đã hủy",
            "Off" => "Nghỉ",
            "Assigned" => "Chờ thực hiện",
            _ => "Chưa xác định"
        };
        public static string AggregateStatus(IEnumerable<PersonnelAssignment> assignments)
        {
            var statuses = assignments.Select(a => NormalizeAssignmentStatus(a.Status)).ToList();
            if (statuses.Count == 0) return "Assigned";
            if (statuses.All(s => s == "Cancelled")) return "Cancelled";
            var active = statuses.Where(s => s != "Cancelled").ToList();
            if (active.All(s => s == "Completed")) return "Completed";
            if (active.Any(s => s is "InProgress" or "Completed")) return "InProgress";
            return "Assigned";
        }
        public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        public bool IsShiftInProgress(DateOnly day, string shift)
        {
            if (day != Today || !ProductionShifts.Contains(shift)) return false;
            var now = ProductionFlow.Now;
            return now >= ShiftStart(day, shift)
                && ProductionFlow.ShiftEnd(day, shift) is DateTime end
                && now < end;
        }
        public bool CanReportAbsenceFor(DateOnly day, string? shift) => day == Today
            || (shift == "Ca 3" && day == Today.AddDays(-1) && ProductionFlow.Now < day.AddDays(1).ToDateTime(new TimeOnly(6, 0)));
        public bool CanSubmitAbsenceFor(DateOnly day, string? shift)
        {
            if (day.Year is < 2000 or > 2100 || shift == null || !ProductionShifts.Contains(shift)) return false;
            var end = ProductionFlow.ShiftEnd(day, shift);
            if (end is null || ProductionFlow.Now >= end.Value) return false;
            return day >= Today || (shift == "Ca 3" && day == Today.AddDays(-1));
        }
        public DateOnly? DisplayDate { get; private set; }

        // ── Filters ──────────────────────────────────────────────────────────
        [BindProperty(SupportsGet = true)] public string? SearchTerm { get; set; }
        [BindProperty(SupportsGet = true)] public string? StatusFilter { get; set; }
        [BindProperty(SupportsGet = true)] public string? ShiftFilter { get; set; }
        [BindProperty(SupportsGet = true)] public DateOnly? PlanDate { get; set; }
        [BindProperty(SupportsGet = true)] public string? Week { get; set; }
        [BindProperty(SupportsGet = true)] public string? ScheduleView { get; set; }
        [BindProperty(SupportsGet = true)] public bool Create { get; set; }
        [BindProperty(SupportsGet = true)] public string? EditShift { get; set; }
        [BindProperty(SupportsGet = true)] public bool AbsenceReview { get; set; }

        // ── Inner DTO ────────────────────────────────────────────────────────
        public class PlanGroup
        {
            public int PlanId { get; set; }
            public IEnumerable<string> Codes => Stages.GroupBy(a => a.AssignedBy)
                .Select(group => $"PLAN-{group.Min(a => a.AssignmentId):D4}");
            public DateOnly AssignmentDate { get; set; }
            public string? Shift { get; set; }
            public string Status { get; set; } = "Assigned";
            public List<PersonnelAssignment> Stages { get; set; } = new();
        }

        public sealed record StaffShift(string Status, ShiftProductionPlan? Plan, IReadOnlyList<PersonnelAssignment> Assignments);

        // ── OnGet ─────────────────────────────────────────────────────────────
        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(
                RoleConstants.Owner,
                RoleConstants.Manager,
                RoleConstants.Staff,
                RoleConstants.WarehouseStaff);
            if (check != null) return check;

            CanCreatePlan = IsManager;
            if (IsEditingPlan)
                return await OpenPlanEditorAsync();
            if (Create && !CanCreatePlan)
                return RedirectToPage("/Auth/AccessDenied");
            if (IsOwner && AbsenceReview)
            {
                await LoadPendingAbsenceRequestsAsync();
                DisplayDate = Today;
                return Page();
            }
            if (IsStaff || IsOwner || IsWarehouseStaff)
            {
                await LoadStaffWeekAsync();
                if (IsWarehouseStaff)
                    WarehousePlanNotices = await WarehouseNavigationNotices.OpenAsync(_context, CurrentUserId,
                        WarehouseNavigationNotice.Plans, HttpContext.RequestAborted);
                return Page();
            }
            if (CanCreatePlan)
            {
                var today = Today;
                NewPlanDate = PlanDate is { } day && day >= today ? day : today;
                ExistingCreateShifts = await FindScheduledShiftsAsync(NewPlanDate, ProductionShifts);
                ExpiredCreateShifts = FindExpiredShifts(NewPlanDate, ProductionShifts);
                await LoadAvailableStaffAsync();
                await LoadStaffWeekAsync();
                await LoadPendingAbsenceRequestsAsync();
                DisplayDate = PlanDate ?? Today;
                return Page();
            }
            await LoadScheduleAsync();
            return Page();
        }

        public async Task<IActionResult> OnGetScheduledShiftsAsync(DateOnly date)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            if (!ModelState.IsValid || date < Today || date.Year > 2100)
                return BadRequest();

            return new JsonResult(new {
                scheduled = await FindScheduledShiftsAsync(date, ProductionShifts),
                expired = FindExpiredShifts(date, ProductionShifts)
            });
        }

        public async Task<IActionResult> OnGetWorkerScheduleAsync(DateOnly date)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            if (!ModelState.IsValid || date.Year is < 2000 or > 2100) return BadRequest();
            Response.Headers.CacheControl = "no-store";
            var start = date.AddDays(-1);
            var end = date.AddDays(1);
            var rows = await _context.PersonnelAssignments.AsNoTracking()
                .Where(a => a.AssignmentDate >= start && a.AssignmentDate <= end && a.StaffId != null
                    && a.Status != "Cancelled" && a.Shift != null)
                .Select(a => new { a.StaffId, a.AssignmentDate, a.Shift, a.TaskDescription })
                .ToListAsync();
            return new JsonResult(rows.Select(a => new { staffId = a.StaffId, date = a.AssignmentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                a.Shift, stage = ProductionAssignmentTasks.MachineName(a.TaskDescription) }));
        }

        public async Task<IActionResult> OnGetEditFormAsync()
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            CanCreatePlan = true;
            var result = await OpenPlanEditorAsync();
            return result is PageResult ? Partial("_CreateDayPlan", this) : result;
        }

        public async Task<IActionResult> OnGetStaffAbsenceFormAsync(DateOnly day, string? shift)
        {
            var check = RequireRole(RoleConstants.Staff);
            if (check != null) return check;
            if (shift == null || !ProductionShifts.Contains(shift) || !CanSubmitAbsenceFor(day, shift)
                || !await EditableAssignments(day, shift).AnyAsync(assignment => assignment.StaffId == CurrentUserId))
                return BadRequest();

            AbsenceDate = day;
            AbsenceShift = shift;
            var staff = await _context.Users.AsNoTracking().Where(user => user.UserId == CurrentUserId)
                .Select(user => user.FullName).SingleOrDefaultAsync();
            AbsenceWorkerName = staff ?? "Nhân viên";
            var assignments = await EditableAssignments(day, shift).Where(assignment => assignment.StaffId == CurrentUserId)
                .Select(assignment => assignment.TaskDescription).ToListAsync();
            AbsenceAssignedStages = string.Join(", ", assignments.Select(ProductionAssignmentTasks.MachineName)
                .Where(stage => !string.IsNullOrWhiteSpace(stage)).Distinct(StringComparer.OrdinalIgnoreCase));
            await LoadStaffAbsenceChoicesAsync();
            if (AbsenceStorageAvailable && !StaffAbsenceChoices.Any(choice => choice.Day == day && choice.Shift == shift))
                return BadRequest();
            return Partial("_StaffAbsenceRequest", this);
        }

        private async Task LoadStaffAbsenceChoicesAsync()
        {
            if (AbsenceDate is not { } day || AbsenceShift is not { } shift) return;
            try
            {
                var hasActiveRequest = await _context.ShiftWorkerAbsences.AsNoTracking()
                    .AnyAsync(a => a.WorkerId == CurrentUserId && a.ShiftDate == day && a.Shift == shift
                        && (a.Status == "Pending" || a.Status == "Approved"));
                AbsenceStorageAvailable = true;
                StaffAbsenceChoices = hasActiveRequest ? [] : [new AbsenceShiftOption(day, shift)];
            }
            catch (SqlException ex) when (ex.Number is 207 or 208) { AbsenceStorageAvailable = false; }
        }

        private async Task LoadPendingAbsenceRequestsAsync()
        {
            AbsenceStorageAvailable = true;
            try
            {
            var pendingQuery = _context.ShiftWorkerAbsences.AsNoTracking()
                .Where(request => request.Status == "Pending");
            if (!IsOwner)
                pendingQuery = pendingQuery.Where(request => !_context.Users.Any(user =>
                    user.UserId == request.WorkerId && user.Role.RoleName == RoleConstants.Manager));
            var requests = await pendingQuery
                .OrderBy(request => request.ShiftDate).ThenBy(request => request.StoppedAt)
                .ToListAsync();
            if (requests.Count == 0)
            {
                PendingAbsenceRequests = [];
                AbsenceStorageAvailable = true;
                return;
            }
            var workerIds = requests.Select(request => request.WorkerId).Distinct().ToArray();
            var workers = await _context.Users.AsNoTracking().Where(user => workerIds.Contains(user.UserId))
                .Select(user => new { user.UserId, user.FullName, user.Username, Role = user.Role.RoleName }).ToDictionaryAsync(user => user.UserId);
            var absenceRoles = new[] { RoleConstants.Staff, RoleConstants.WarehouseStaff, RoleConstants.QCStaff,
                RoleConstants.MaintenanceStaff, RoleConstants.PurchasingStaff };
            if (IsOwner) absenceRoles = [.. absenceRoles, RoleConstants.Manager];
            AbsenceReplacementCandidates = await _context.Users.AsNoTracking().Include(user => user.Role)
                .Where(user => user.Status == StatusConstants.Active && absenceRoles.Contains(user.Role.RoleName))
                .OrderBy(user => user.FullName).ToListAsync();
            var firstDate = requests.Min(request => request.ShiftDate);
            var lastDate = requests.Max(request => request.ShiftDate);
            var assignedTasks = await _context.PersonnelAssignments.AsNoTracking()
                .Where(assignment => assignment.StaffId != null && workerIds.Contains(assignment.StaffId.Value)
                    && assignment.AssignmentDate >= firstDate && assignment.AssignmentDate <= lastDate
                    && assignment.Status != "Cancelled")
                .Select(assignment => new { StaffId = assignment.StaffId!.Value, assignment.AssignmentDate, assignment.Shift, assignment.TaskDescription })
                .ToListAsync();
            var taskLookup = assignedTasks.ToLookup(task => (task.StaffId, task.AssignmentDate, task.Shift));
            PendingAbsenceRequests = requests.Select(request => new AbsenceRequestRow(request,
                workers.GetValueOrDefault(request.WorkerId)?.FullName ?? $"Nhân viên #{request.WorkerId}",
                workers.GetValueOrDefault(request.WorkerId)?.Username ?? "",
                string.Join(", ", taskLookup[(request.WorkerId, request.ShiftDate, request.Shift)]
                    .Select(task => ProductionAssignmentTasks.MachineName(task.TaskDescription))
                    .Where(stage => !string.IsNullOrWhiteSpace(stage)).Distinct(StringComparer.OrdinalIgnoreCase)),
                workers.GetValueOrDefault(request.WorkerId)?.Role ?? "")).ToList();
            AbsenceStorageAvailable = true;
            }
            catch (SqlException ex) when (ex.Number is 207 or 208) { AbsenceStorageAvailable = false; }
        }

        private static DateTime ShiftStart(DateOnly day, string shift)
        {
            var startTime = shift switch { "Ca 1" => new TimeOnly(6, 0), "Ca 2" => new TimeOnly(14, 0), _ => new TimeOnly(22, 0) };
            return day.ToDateTime(startTime);
        }

        public async Task<IActionResult> OnGetPlanContextAsync(DateOnly? date, string? excludeShift)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            if (date is { } planDate && (planDate.Year is < 2000 or > 2100 || excludeShift != null && !ProductionShifts.Contains(excludeShift)))
                return BadRequest();
            Response.Headers.CacheControl = "no-store";
            return new JsonResult(await ReadPlanContextAsync(date, excludeShift));
        }

        private async Task<PlanContext> ReadPlanContextAsync(DateOnly? date = null, string? excludeShift = null)
        {
            var totalKg = await _context.RawMaterials.AsNoTracking()
                .Where(m => m.Unit.Trim().ToLower() == "kg")
                .SumAsync(m => (decimal?)m.CurrentQuantity);
            var expectedByShift = date is { } planDate
                ? await _context.ShiftProductionPlans.AsNoTracking()
                    .Where(plan => plan.PlanDate == planDate && !plan.IsDayOff
                        && (excludeShift == null || plan.Shift != excludeShift))
                    .ToDictionaryAsync(plan => plan.Shift, plan => plan.ExpectedMaterialKg)
                : new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var machines = await _context.Machines.AsNoTracking()
                .OrderBy(m => m.MachineName).ThenBy(m => m.MachineId)
                .Select(m => new { m.MachineId, m.MachineCode, m.MachineName, m.Status }).ToListAsync();
            var openStatuses = new[] { RepairStatus.Pending, "Reported", RepairStatus.Assigned, RepairStatus.InProgress,
                "In Progress", RepairStatus.WaitingMaterial };
            var repairs = await _context.MaintenanceRequests.AsNoTracking()
                .Where(r => r.Status != null && openStatuses.Contains(r.Status))
                .OrderByDescending(r => r.RequestDate).ThenByDescending(r => r.RequestId)
                .Select(r => new { r.BrokenReport.MachineId, r.Status, r.MachineStopped }).ToListAsync();
            var repairGroups = repairs.ToLookup(r => r.MachineId);
            var stageDefinitions = new[] {
                (Name: "Máy băm", Terms: new[] { "băm" }),
                (Name: "Máy nghiền", Terms: new[] { "nghiền" }),
                (Name: "Máy sấy", Terms: new[] { "sấy" }),
                (Name: "Máy nén", Terms: new[] { "máy nén", "máy ép", "ép viên" })
            };
            var stages = stageDefinitions.Select(stage => new PlanMachineStage(stage.Name,
                machines.Where(m => !string.Equals(m.MachineCode?.Trim(), "M-03B", StringComparison.OrdinalIgnoreCase)
                    && stage.Terms.Any(term =>
                    (m.MachineName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)))
                .Select(m => {
                    var activeRepairs = repairGroups[m.MachineId].ToList();
                    var stopped = activeRepairs.Any(r => r.MachineStopped) || m.Status?.Trim() == MachineStatusGuard.Down;
                    var repairStatus = activeRepairs.FirstOrDefault(r => RepairStatus.Normalize(r.Status) == RepairStatus.InProgress)
                        ?? activeRepairs.FirstOrDefault();
                    var status = repairStatus != null ? RepairStatus.Label(repairStatus.Status)
                        : stopped ? "Ngừng hoạt động"
                        : m.Status?.Trim() == MachineStatusGuard.Warning ? "Cần bảo trì" : "Đang hoạt động";
                    return new PlanMachine(m.MachineCode, m.MachineName, status, stopped,
                        repairStatus == null ? null : RepairStatus.Label(repairStatus.Status));
                }).ToList())).ToList();
            return new PlanContext(totalKg, expectedByShift, stages);
        }

        private async Task<decimal> GetPlanMaterialCapacityAsync(DateOnly day, string? excludeShift = null)
        {
            var totalKg = await _context.RawMaterials.AsNoTracking()
                .Where(m => m.Unit.Trim().ToLower() == "kg")
                .SumAsync(m => (decimal?)m.CurrentQuantity) ?? 0m;
            var reservedKg = await _context.ShiftProductionPlans.AsNoTracking()
                .Where(plan => plan.PlanDate == day && !plan.IsDayOff
                    && (excludeShift == null || plan.Shift != excludeShift))
                .SumAsync(plan => (decimal?)plan.ExpectedMaterialKg) ?? 0m;
            return Math.Max(0m, totalKg - reservedKg);
        }

        private async Task EnsureMaxTwoShiftsPerWorkerAsync(DateOnly day,
            IEnumerable<(int StaffId, string Shift)> proposedAssignments, string? excludeShift = null)
        {
            var proposed = proposedAssignments.Distinct().ToArray();
            if (proposed.Length == 0) return;

            var workerIds = proposed.Select(item => item.StaffId).Distinct().ToArray();
            var existing = await _context.PersonnelAssignments.AsNoTracking()
                .Where(a => a.AssignmentDate == day && a.StaffId.HasValue && workerIds.Contains(a.StaffId.Value)
                    && a.Shift != null && a.Status != "Cancelled"
                    && (excludeShift == null || a.Shift != excludeShift))
                .Select(a => new { StaffId = a.StaffId!.Value, Shift = a.Shift! })
                .ToListAsync();
            var combined = existing.Select(a => (a.StaffId, a.Shift))
                .Concat(proposed)
                .Distinct()
                .ToArray();

            var overLimitIds = combined
                .GroupBy(a => a.StaffId)
                .Where(group => group.Select(a => a.Shift).Distinct().Count() > 2)
                .Select(group => group.Key)
                .ToArray();
            if (overLimitIds.Length > 0)
            {
                var names = await _context.Users.AsNoTracking()
                    .Where(user => overLimitIds.Contains(user.UserId))
                    .Select(user => user.FullName)
                    .ToListAsync();
                throw new ProductionFlowException($"{string.Join(", ", names)} đã được phân công đủ 2 ca trong ngày, không thể chọn thêm ca.");
            }

            // Quy tắc nghỉ sau 2 ca: nếu ngày hôm trước đã làm đủ 2 ca thì hôm sau phải nghỉ Ca 1.
            var ca1Workers = proposed.Where(a => a.Shift == "Ca 1").Select(a => a.StaffId).Distinct().ToArray();
            if (ca1Workers.Length > 0)
            {
                var prevDay = day.AddDays(-1);
                var prevDayCounts = await _context.PersonnelAssignments.AsNoTracking()
                    .Where(a => a.AssignmentDate == prevDay && a.StaffId.HasValue && ca1Workers.Contains(a.StaffId.Value)
                        && a.Shift != null && a.Status != "Cancelled")
                    .Select(a => new { StaffId = a.StaffId!.Value, Shift = a.Shift! })
                    .ToListAsync();
                var mustRestIds = prevDayCounts
                    .GroupBy(a => a.StaffId)
                    .Where(g => g.Select(a => a.Shift).Distinct().Count() >= 2)
                    .Select(g => g.Key)
                    .ToArray();
                if (mustRestIds.Length > 0)
                {
                    var names = await _context.Users.AsNoTracking()
                        .Where(user => mustRestIds.Contains(user.UserId))
                        .Select(user => user.FullName)
                        .ToListAsync();
                    throw new ProductionFlowException($"{string.Join(", ", names)} đã làm đủ 2 ca ngày {prevDay:dd/MM/yyyy}, phải nghỉ Ca 1 ngày {day:dd/MM/yyyy}.");
                }
            }

            // Ngược lại, nếu đã có lịch Ca 1 ngày hôm sau thì hôm nay không thể phân công đủ 2 ca.
            var twoShiftWorkerIds = combined
                .GroupBy(a => a.StaffId)
                .Where(g => g.Select(a => a.Shift).Distinct().Count() >= 2)
                .Select(g => g.Key)
                .ToArray();
            if (twoShiftWorkerIds.Length > 0)
            {
                var nextDay = day.AddDays(1);
                var conflictIds = await _context.PersonnelAssignments.AsNoTracking()
                    .Where(a => a.AssignmentDate == nextDay && a.StaffId.HasValue && twoShiftWorkerIds.Contains(a.StaffId.Value)
                        && a.Shift == "Ca 1" && a.Status != "Cancelled")
                    .Select(a => a.StaffId!.Value)
                    .Distinct()
                    .ToArrayAsync();
                if (conflictIds.Length > 0)
                {
                    var names = await _context.Users.AsNoTracking()
                        .Where(user => conflictIds.Contains(user.UserId))
                        .Select(user => user.FullName)
                        .ToListAsync();
                    throw new ProductionFlowException($"{string.Join(", ", names)} đã có lịch Ca 1 ngày {nextDay:dd/MM/yyyy}, không thể phân công đủ 2 ca trong ngày {day:dd/MM/yyyy}.");
                }
            }
        }

        private async Task<string[]> FindScheduledShiftsAsync(DateOnly day, IReadOnlyList<string> shifts) =>
            await _context.PersonnelAssignments.AsNoTracking()
                .Where(a => a.AssignmentDate == day && shifts.Contains(a.Shift) && a.Status != "Cancelled")
                .Select(a => a.Shift!)
                .Union(_context.ShiftProductionPlans.AsNoTracking()
                    .Where(plan => plan.PlanDate == day && shifts.Contains(plan.Shift)).Select(plan => plan.Shift))
                .ToArrayAsync();

        private static string[] FindExpiredShifts(DateOnly day, IReadOnlyList<string> shifts)
        {
            var now = ProductionFlow.Now;
            return shifts.Where(shift => ProductionFlow.ShiftEnd(day, shift) is DateTime end && now >= end).ToArray();
        }

        private async Task LoadScheduleAsync()
        {
            // Load all assignments with navigation
            var query = _context.PersonnelAssignments
                .Include(a => a.Staff)
                .Include(a => a.AssignedByNavigation)
                .AsNoTracking()
                .AsQueryable();

            var day = PlanDate ?? Today;
            DisplayDate = day;
            ShiftPlans = await _context.ShiftProductionPlans.AsNoTracking()
                .Where(plan => plan.PlanDate == day).ToDictionaryAsync(plan => plan.Shift);
            query = query.Where(a => a.AssignmentDate == day);

            if (!string.IsNullOrEmpty(ShiftFilter) && ShiftFilter != "ALL")
                query = query.Where(a => a.Shift == ShiftFilter);

            var daysOff = ShiftPlans.Values.Where(p => p.IsDayOff).ToList();
            if (!string.IsNullOrEmpty(ShiftFilter) && ShiftFilter != "ALL")
                daysOff = daysOff.Where(p => p.Shift == ShiftFilter).ToList();
            var offShifts = daysOff.Select(p => (p.PlanDate, p.Shift)).ToHashSet();

            var assignments = await query.OrderByDescending(a => a.AssignmentDate).ThenBy(a => a.Shift).ToListAsync();
            var shiftStatuses = IsManager && assignments.Count > 0
                ? await LoadShiftStatusesAsync(query)
                : null;

            var grouped = assignments
                .Where(a => a.Shift == null || !offShifts.Contains((a.AssignmentDate, a.Shift)))
                .GroupBy(a => new { a.AssignmentDate, a.Shift })
                .Select(g => new PlanGroup
                {
                    PlanId = g.Min(a => a.AssignmentId),
                    AssignmentDate = g.Key.AssignmentDate,
                    Shift = g.Key.Shift,
                    Status = shiftStatuses?.GetValueOrDefault((g.Key.AssignmentDate, g.Key.Shift)) ?? AggregateStatus(g),
                    Stages = g.OrderBy(x => x.AssignmentId).ToList()
                })
                .Concat(daysOff.Select((p, index) => new PlanGroup
                {
                    PlanId = -1 - index,
                    AssignmentDate = p.PlanDate,
                    Shift = p.Shift,
                    Status = "Off"
                }))
                .OrderByDescending(p => p.AssignmentDate).ThenBy(p => p.Shift).ToList();

            // Filter whole plans so a status filter never removes their coworkers/stages.
            if (!string.IsNullOrWhiteSpace(StatusFilter) && StatusFilter != "ALL")
                grouped = grouped.Where(p => p.Status == NormalizeAssignmentStatus(StatusFilter)).ToList();

            if (!string.IsNullOrEmpty(SearchTerm))
            {
                var kw = SearchTerm.Trim().ToLower();
                grouped = grouped.Where(p =>
                    p.Codes.Any(code => code.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                    p.AssignmentDate.ToString("yyyy-MM-dd").Contains(kw) ||
                    p.AssignmentDate.ToString("dd/MM/yyyy").Contains(kw) ||
                    (p.Shift ?? "").ToLower().Contains(kw) ||
                    p.Stages.Any(s => (s.Staff?.FullName ?? "").ToLower().Contains(kw) ||
                                      (s.AssignedByNavigation?.FullName ?? "").ToLower().Contains(kw) ||
                                      (s.TaskDescription ?? "").ToLower().Contains(kw))
                ).ToList();
            }

            Plans = grouped;
        }

        private async Task<Dictionary<(DateOnly Date, string? Shift), string>> LoadShiftStatusesAsync(IQueryable<PersonnelAssignment> query)
        {
            var shifts = query.Select(assignment => new { assignment.AssignmentDate, assignment.Shift }).Distinct();
            var rows = await shifts.Select(shift => new
            {
                shift.AssignmentDate,
                shift.Shift,
                HasRejectedUsage = _context.MaterialUsageReviews.Any(review => review.Status == "Rejected"
                        && review.Report.ShiftDate == shift.AssignmentDate
                        && review.Report.Assignment.Shift == shift.Shift),
                HasRejectedReceipt = _context.FinishedGoodsReceipts.Any(receipt => receipt.Status == "Rejected"
                        && receipt.QualityRequest.Assignment.AssignmentDate == shift.AssignmentDate
                        && receipt.QualityRequest.Assignment.Shift == shift.Shift),
                HasDeduction = _context.MaterialUsageReviews.Any(review => review.Status == "Approved"
                        && review.Report.ShiftDate == shift.AssignmentDate
                        && review.Report.Assignment.Shift == shift.Shift
                        && _context.ShiftMaterialUsages.Any(usage => usage.ReportId == review.ReportId && usage.ExportId != null)
                        && !_context.ShiftMaterialUsages.Any(usage => usage.ReportId == review.ReportId && usage.ExportId == null)),
                HasReceipt = _context.FinishedGoodsReceipts.Any(receipt =>
                        receipt.QualityRequest.Assignment.AssignmentDate == shift.AssignmentDate
                        && receipt.QualityRequest.Assignment.Shift == shift.Shift
                        && receipt.ReceivedAt != null && receipt.ActualQuantity > 0
                        && (receipt.Status == "Received" || receipt.Status == "AwaitingStaffConfirmation")),
                HasOutstandingLots = _context.ProductionQualityRequests.Any(request =>
                        request.Assignment.AssignmentDate == shift.AssignmentDate
                        && request.Assignment.Shift == shift.Shift
                        && (request.Inspection.Status != "Completed" || request.Inspection.Result != "Fail")
                        && (request.Receipt == null || request.Receipt.ReceivedAt == null
                            || request.Receipt.ActualQuantity == null || request.Receipt.ActualQuantity <= 0
                            || (request.Receipt.Status != "Received" && request.Receipt.Status != "AwaitingStaffConfirmation"))),
                HasActiveAssignment = query.Any(assignment => assignment.AssignmentDate == shift.AssignmentDate
                        && assignment.Shift == shift.Shift && assignment.Status != "Cancelled")
            }).ToListAsync(HttpContext.RequestAborted);

            return rows.ToDictionary(row => (row.AssignmentDate, row.Shift), row =>
                !row.HasActiveAssignment ? "Cancelled" :
                row.HasRejectedUsage || row.HasRejectedReceipt ? "Rejected" :
                row.HasDeduction && row.HasReceipt && !row.HasOutstandingLots ? "Completed" :
                row.HasDeduction || row.HasReceipt ? "InProgress" : "Assigned");
        }

        public static string FormatWeek(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{ISOWeek.GetYear(date):D4}-W{ISOWeek.GetWeekOfYear(date):D2}");
        }

        private static DateOnly? ParseWeek(string? value)
        {
            if (value is not { Length: 8 } || value[4..6] != "-W"
                || !int.TryParse(value.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                || year is < 1 or > 9999
                || !int.TryParse(value.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var week)
                || week < 1 || week > ISOWeek.GetWeeksInYear(year))
                return null;

            return DateOnly.FromDateTime(ISOWeek.ToDateTime(year, week, DayOfWeek.Monday));
        }

        private async Task LoadStaffWeekAsync()
        {
            var selectedDate = PlanDate ?? Today;
            if (!IsDaySchedule && Request.Query.ContainsKey(nameof(Week)))
            {
                var requestedWeek = ParseWeek(Week);
                InvalidStaffWeek = requestedWeek is null || requestedWeek.Value.DayNumber > DateOnly.MaxValue.DayNumber - 6;
                selectedDate = InvalidStaffWeek ? Today : requestedWeek!.Value;
            }
            else if (Request.Query.ContainsKey(nameof(PlanDate)) && !PlanDate.HasValue)
                InvalidStaffWeek = true;

            StaffWeekStart = selectedDate.AddDays(-(((int)selectedDate.DayOfWeek + 6) % 7));
            if (StaffWeekStart.DayNumber > DateOnly.MaxValue.DayNumber - 6)
                StaffWeekStart = StaffWeekStart.AddDays(-7);
            SelectedScheduleDate = !IsDaySchedule && Request.Query.ContainsKey(nameof(Week))
                ? (PlanDate is { } requestedDay && requestedDay >= StaffWeekStart && requestedDay <= StaffWeekStart.AddDays(6)
                    ? requestedDay : Today >= StaffWeekStart && Today <= StaffWeekStart.AddDays(6) ? Today : StaffWeekStart)
                : selectedDate;
            var scheduleStart = IsDaySchedule ? SelectedScheduleDate : StaffWeekStart;
            var scheduleEnd = IsDaySchedule ? SelectedScheduleDate : StaffWeekStart.AddDays(6);
            var cancellationToken = HttpContext.RequestAborted;
            try { ScheduleAbsences = await _context.ShiftWorkerAbsences.AsNoTracking().Where(a => a.ShiftDate >= scheduleStart && a.ShiftDate <= scheduleEnd).ToListAsync(cancellationToken); AbsenceStorageAvailable = true; }
            catch (SqlException ex) when (ex.Number is 207 or 208) { ScheduleAbsences = []; AbsenceStorageAvailable = false; }
            var plans = await _context.ShiftProductionPlans.AsNoTracking()
                .Where(plan => plan.PlanDate >= scheduleStart && plan.PlanDate <= scheduleEnd && ProductionShifts.Contains(plan.Shift))
                .ToDictionaryAsync(plan => (plan.PlanDate, plan.Shift), cancellationToken);
            var query = _context.PersonnelAssignments.AsNoTracking()
                .Where(assignment => assignment.AssignmentDate >= scheduleStart && assignment.AssignmentDate <= scheduleEnd
                    && assignment.Shift != null && ProductionShifts.Contains(assignment.Shift));
            var assignments = await query.Include(assignment => assignment.Staff)
                .OrderBy(assignment => assignment.AssignmentId).ToListAsync(cancellationToken);
            var statuses = assignments.Count == 0 ? null : await LoadShiftStatusesAsync(query);
            var groups = assignments.ToLookup(assignment => (assignment.AssignmentDate, assignment.Shift!));
            StaffWeekSchedule = plans.Keys.Union(groups.Select(group => group.Key)).ToDictionary(key => key, key =>
            {
                var plan = plans.GetValueOrDefault(key);
                var status = plan?.IsDayOff == true ? "Off" : statuses?.GetValueOrDefault(key) ?? "Assigned";
                return new StaffShift(status, plan, groups[key].ToList());
            });
        }

        [BindProperty] public DateOnly NewPlanDate { get; set; }
        [BindProperty] public List<ShiftInput> ShiftInputs { get; set; } = [new(), new(), new()];
        [BindProperty] public DateOnly EstimateDate { get; set; } = DateOnly.FromDateTime(ProductionFlow.Now);
        [BindProperty] public decimal EstimateKg { get; set; }

        public enum ShiftMode { Skip, Work, Off }

        public sealed class ShiftInput
        {
            public bool Included { get; set; }
            public ShiftMode? Mode { get; set; }
            public ShiftMode SelectedMode => Mode ?? (Included ? ShiftMode.Work : ShiftMode.Skip);
            public bool IsDayOff => Mode == ShiftMode.Off;
            public decimal? ExpectedMaterialKg { get; set; }
            public decimal? ExpectedFinishedKg { get; set; }
            public string? Note { get; set; }
            public List<int> Stage1StaffIds { get; set; } = [];
            public List<int> Stage2StaffIds { get; set; } = [];
            public List<int> Stage3StaffIds { get; set; } = [];
            public List<int> Stage4StaffIds { get; set; } = [];
            public List<int> Stage5StaffIds { get; set; } = [];

            public List<int>[] StaffByStage => [Stage1StaffIds, Stage2StaffIds, Stage3StaffIds, Stage4StaffIds, Stage5StaffIds];
        }

        public sealed record ProductionStage(string Name, string Machine)
        {
            public string TaskDescription => $"{Name} ({Machine})";
        }

        public static IReadOnlyList<ProductionStage> ProductionStages { get; } =
        [
            new("Băm nguyên liệu", ProductionAssignmentTasks.Chipper),
            new("Nghiền nguyên liệu", "Máy nghiền"),
            new("Sấy nguyên liệu", "Máy sấy"),
            new("Nén viên", "Máy nén"),
            new("Đóng gói thành phẩm", "Khâu đóng gói")
        ];

        public static IReadOnlyList<string> ProductionShifts { get; } = ["Ca 1", "Ca 2", "Ca 3"];
        public static string ShiftHours(string? shift) => shift switch
        {
            "Ca 1" => "06:00 – 14:00",
            "Ca 2" => "14:00 – 22:00",
            "Ca 3" => "22:00 – 06:00",
            _ => ""
        };

        private IQueryable<PersonnelAssignment> EditableAssignments(DateOnly day, string shift) =>
            _context.PersonnelAssignments.Where(a => a.AssignmentDate == day && a.Shift == shift && a.Status != "Cancelled");

        private async Task<IActionResult> OpenPlanEditorAsync()
        {
            if (!CanCreatePlan) return RedirectToPage("/Auth/AccessDenied");
            var day = PlanDate ?? Today;
            var shift = EditShift;
            if (shift == null || !ProductionShifts.Contains(shift) || !CanReportAbsenceFor(day, shift))
                return PlanEditUnavailable(day);

            var assignments = await EditableAssignments(day, shift).AsNoTracking().ToListAsync();
            await LoadEditWorkerScheduleAsync(day);
            try {
                ShiftAbsences = await _context.ShiftWorkerAbsences.AsNoTracking()
                    .Where(a => a.ShiftDate == day && a.Shift == shift && a.Status == "Approved").ToListAsync();
                AbsenceStorageAvailable = true;
            } catch (SqlException ex) when (ex.Number is 207 or 208) { AbsenceStorageAvailable = false; }
            var absentIds = ShiftAbsences.Select(a => a.WorkerId).ToHashSet();
            ShiftWorkers = assignments.Where(a => a.StaffId.HasValue && !absentIds.Contains(a.StaffId.Value))
                .GroupBy(a => a.StaffId).Select(g => g.First()).ToList();
            var projection = await _context.ShiftProductionPlans.AsNoTracking()
                .SingleOrDefaultAsync(p => p.PlanDate == day && p.Shift == shift);
            EditingShiftAlreadyOff = projection?.IsDayOff == true;
            if (assignments.Count == 0 && projection == null)
                return PlanEditUnavailable(day, "Ca này chưa có lịch để chỉnh sửa.");

            NewPlanDate = day;
            var input = new ShiftInput
            {
                Mode = projection?.IsDayOff == true ? ShiftMode.Off : ShiftMode.Work,
                ExpectedMaterialKg = projection?.IsDayOff == true ? null : projection?.ExpectedMaterialKg,
                ExpectedFinishedKg = projection?.IsDayOff == true ? null : projection?.ExpectedFinishedKg,
                Note = projection?.Note
            };
            var workersByStage = input.StaffByStage;
            for (var i = 0; i < ProductionStages.Count; i++)
            {
                workersByStage[i].AddRange(AssignmentsForStage(assignments.Where(a => !a.StaffId.HasValue || !absentIds.Contains(a.StaffId.Value)), i)
                    .Where(a => a.StaffId.HasValue).Select(a => a.StaffId!.Value).Distinct());
            }
            ShiftInputs = [input];
            await LoadAvailableStaffAsync(assignments.Select(a => a.StaffId).OfType<int>().Distinct().ToArray());
            foreach (var row in ShiftWorkers) row.Staff = AvailableStaff.FirstOrDefault(u => u.UserId == row.StaffId);
            return Page();
        }

        private async Task LoadEditWorkerScheduleAsync(DateOnly day)
        {
            var nearbyStart = day.AddDays(-1);
            var nearbyEnd = day.AddDays(1);
            var nearbyAssignments = await _context.PersonnelAssignments.AsNoTracking()
                .Where(a => a.AssignmentDate >= nearbyStart && a.AssignmentDate <= nearbyEnd
                    && a.StaffId != null && a.Status != "Cancelled" && a.Shift != null)
                .Select(a => new { a.StaffId, a.AssignmentDate, a.Shift, a.TaskDescription }).ToListAsync();
            EditWorkerScheduleJson = System.Text.Json.JsonSerializer.Serialize(nearbyAssignments.Select(a => new {
                staffId = a.StaffId, date = a.AssignmentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                shift = a.Shift, stage = ProductionAssignmentTasks.MachineName(a.TaskDescription)
            }));
        }

        public async Task<IActionResult> OnPostSubmitAbsenceRequestAsync(string? selection,
            DateTime? stoppedAt, string? reason)
        {
            var check = RequireRole(RoleConstants.Staff);
            if (check != null) return check;
            var error = "Không thể gửi yêu cầu báo nghỉ.";
            var parts = selection?.Split('|', 2, StringSplitOptions.TrimEntries);
            var validSelection = parts is { Length: 2 }
                && DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && ProductionShifts.Contains(parts[1]);
            var day = validSelection ? DateOnly.ParseExact(parts![0], "yyyy-MM-dd", CultureInfo.InvariantCulture) : Today;
            var shift = validSelection ? parts![1] : null;
            try
            {
                if (!validSelection || shift == null)
                    throw new ProductionFlowException("Chỉ báo nghỉ cho ca hôm nay hoặc ca sắp tới đã được phân công.");
                if (day.Year is < 2000 or > 2100)
                    throw new ProductionFlowException("Ngày làm việc không hợp lệ.");
                if (ProductionFlow.ShiftEnd(day, shift) is not DateTime shiftEnd || ProductionFlow.Now >= shiftEnd)
                    throw new ProductionFlowException("Ca làm việc đã kết thúc, không thể gửi báo nghỉ.");
                if (!CanSubmitAbsenceFor(day, shift))
                    throw new ProductionFlowException("Chỉ báo nghỉ cho ca hôm nay hoặc ca sắp tới đã được phân công.");
                var start = ShiftStart(day, shift);
                var end = ProductionFlow.ShiftEnd(day, shift)!.Value;
                var note = InputValidator.Clean(reason);
                if (string.IsNullOrWhiteSpace(note) || note.Length > 1000)
                    throw new ProductionFlowException("Nhập lý do báo nghỉ, tối đa 1.000 ký tự.");
                if (!stoppedAt.HasValue || stoppedAt < start || stoppedAt >= end)
                    throw new ProductionFlowException("Thời điểm dừng phải nằm trong giờ làm của ca đã chọn.");
                if (!await _context.Users.AnyAsync(user => user.UserId == CurrentUserId
                    && user.Status == StatusConstants.Active && user.Role.RoleName == RoleConstants.Staff))
                    return RedirectToPage("/Auth/AccessDenied");
                if (!await EditableAssignments(day, shift).AnyAsync(assignment => assignment.StaffId == CurrentUserId))
                    throw new ProductionFlowException("Bạn không được phân công trong ca này.");

                await using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                var existing = await _context.ShiftWorkerAbsences.SingleOrDefaultAsync(request =>
                    request.WorkerId == CurrentUserId && request.ShiftDate == day && request.Shift == shift);
                if (existing is { Status: not ("Rejected" or "Cancelled") })
                    throw new ProductionFlowException(existing.Status == "Pending"
                        ? "Yêu cầu báo nghỉ này đang chờ quản lý duyệt."
                        : "Yêu cầu báo nghỉ này đã được duyệt.");
                if (existing == null)
                {
                    existing = new ShiftWorkerAbsence
                    {
                        WorkerId = CurrentUserId,
                        ShiftDate = day,
                        Shift = shift,
                        RecordedBy = CurrentUserId
                    };
                    _context.ShiftWorkerAbsences.Add(existing);
                }
                existing.StoppedAt = stoppedAt.Value;
                existing.Reason = note;
                existing.ReplacementId = null;
                existing.RecordedBy = CurrentUserId;
                existing.RecordedAt = ProductionFlow.Now;
                existing.Status = "Pending";
                existing.ReviewedBy = null;
                existing.ReviewedAt = null;
                existing.RejectionReason = null;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                SuccessMessage = "Đã gửi yêu cầu báo nghỉ, đang chờ quản lý duyệt.";
                return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ScheduleView = "day" });
            }
            catch (ProductionFlowException ex) { error = ex.Message; }
            catch (SqlException ex) when (ex.Number is 207 or 208) { error = "Cần cập nhật cơ sở dữ liệu bằng Add_StaffAbsenceApproval.sql trước khi báo nghỉ."; }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 }) { error = "Yêu cầu báo nghỉ này đã được gửi."; }
            ErrorMessage = error;
            return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ScheduleView = "day" });
        }

        public async Task<IActionResult> OnPostReviewAbsenceAsync(int id, string? decision,
            string? rejectionReason, int? replacementId, DateOnly? returnDate, string? returnShift)
        {
            var check = RequireRole(RoleConstants.Manager, RoleConstants.Owner);
            if (check != null) return check;
            var error = "Không thể xử lý yêu cầu báo nghỉ.";
            try
            {
                if (decision is not ("Approved" or "Rejected"))
                    throw new ProductionFlowException("Chọn duyệt hoặc từ chối yêu cầu.");
                var note = InputValidator.Clean(rejectionReason);
                if (decision == "Rejected" && string.IsNullOrWhiteSpace(note))
                    throw new ProductionFlowException("Nhập lý do khi từ chối yêu cầu.");
                if (note?.Length > 1000) throw new ProductionFlowException("Lý do từ chối không quá 1.000 ký tự.");

                await using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                if (!await _context.Users.AnyAsync(user => user.UserId == CurrentUserId
                    && user.Status == StatusConstants.Active
                    && (user.Role.RoleName == RoleConstants.Manager || user.Role.RoleName == RoleConstants.Owner)))
                    return RedirectToPage("/Auth/AccessDenied");
                var request = await _context.ShiftWorkerAbsences.SingleOrDefaultAsync(item => item.Id == id);
                if (request == null || request.Status != "Pending")
                    throw new ProductionFlowException("Yêu cầu này đã được người khác xử lý hoặc không còn tồn tại.");
                var requestedWorkerRole = await _context.Users.Where(user => user.UserId == request.WorkerId)
                    .Select(user => user.Role.RoleName).SingleOrDefaultAsync();
                if (IsManager && requestedWorkerRole == RoleConstants.Manager)
                    throw new ProductionFlowException("Chỉ Owner mới có thể duyệt báo nghỉ của Manager.");

                if (decision == "Approved")
                {
                    var workerRole = requestedWorkerRole;
                    var original = await EditableAssignments(request.ShiftDate, request.Shift)
                        .Where(assignment => assignment.StaffId == request.WorkerId).ToListAsync();
                    if (workerRole == RoleConstants.Staff && original.Count == 0)
                        throw new ProductionFlowException("Nhân viên không còn được phân công trong ca này.");
                    if (replacementId == request.WorkerId)
                        throw new ProductionFlowException("Người thay thế phải khác nhân viên báo nghỉ.");
                    if (replacementId.HasValue)
                    {
                        if (!await _context.Users.AnyAsync(user => user.UserId == replacementId
                            && user.Status == StatusConstants.Active && user.Role.RoleName == workerRole))
                            throw new ProductionFlowException("Người thay thế phải đang hoạt động và thuộc cùng bộ phận.");
                        if (await _context.ShiftWorkerAbsences.AnyAsync(absence => absence.WorkerId == replacementId
                            && absence.ShiftDate == request.ShiftDate && absence.Shift == request.Shift
                            && (absence.Status == "Pending" || absence.Status == "Approved")))
                            throw new ProductionFlowException("Người thay thế đang có yêu cầu nghỉ hoặc đã được duyệt nghỉ trong ca này.");
                        if (workerRole == RoleConstants.Staff)
                        {
                            await EnsureMaxTwoShiftsPerWorkerAsync(request.ShiftDate, [(replacementId.Value, request.Shift)]);
                            var existing = await EditableAssignments(request.ShiftDate, request.Shift)
                                .Where(assignment => assignment.StaffId == replacementId).ToListAsync();
                            foreach (var item in original.GroupBy(assignment => ProductionAssignmentTasks.MachineName(assignment.TaskDescription)).Select(group => group.First()))
                            {
                                if (existing.Any(assignment => ProductionAssignmentTasks.MachineName(assignment.TaskDescription)
                                    == ProductionAssignmentTasks.MachineName(item.TaskDescription))) continue;
                                _context.PersonnelAssignments.Add(new PersonnelAssignment
                                {
                                    StaffId = replacementId,
                                    AssignedBy = CurrentUserId,
                                    AssignmentDate = request.ShiftDate,
                                    Shift = request.Shift,
                                    ShiftPlanDate = item.ShiftPlanDate,
                                    ShiftPlanShift = item.ShiftPlanShift,
                                    TaskDescription = item.TaskDescription,
                                    Status = "Assigned"
                                });
                            }
                        }
                    }
                    request.ReplacementId = replacementId;
                    request.RejectionReason = null;
                }
                else
                {
                    request.RejectionReason = note;
                    request.ReplacementId = null;
                }
                request.Status = decision;
                request.ReviewedBy = CurrentUserId;
                request.ReviewedAt = ProductionFlow.Now;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                SuccessMessage = decision == "Approved" ? "Đã duyệt yêu cầu báo nghỉ." : "Đã từ chối yêu cầu báo nghỉ.";
                if (IsOwner) return RedirectToPage(new { AbsenceReview = true });
                return RedirectToPage(new { PlanDate = returnDate, ScheduleView = "day", ShiftFilter = returnShift });
            }
            catch (ProductionFlowException ex) { error = ex.Message; }
            catch (SqlException ex) when (ex.Number is 207 or 208) { error = "Cần cập nhật cơ sở dữ liệu bằng Add_StaffAbsenceApproval.sql trước khi duyệt báo nghỉ."; }
            ErrorMessage = error;
            if (IsOwner) return RedirectToPage(new { AbsenceReview = true });
            return RedirectToPage(new { PlanDate = returnDate, ScheduleView = "day", ShiftFilter = returnShift });
        }

        private static IEnumerable<PersonnelAssignment> AssignmentsForStage(IEnumerable<PersonnelAssignment> rows, int stageIndex)
        {
            var name = ProductionAssignmentTasks.MachineName(ProductionStages[stageIndex].TaskDescription);
            return rows.Where(row => ProductionAssignmentTasks.MachineName(row.TaskDescription) == name);
        }

        private async Task LoadAvailableStaffAsync(int[]? assignedStaff = null)
        {
            assignedStaff ??= [];
            AvailableStaff = await _context.Users.AsNoTracking()
                .Include(u => u.Role)
                .Where(u => (u.Role.RoleName == RoleConstants.Staff && u.Status == StatusConstants.Active) || assignedStaff.Contains(u.UserId))
                .OrderBy(u => u.FullName).ThenBy(u => u.UserId).ToListAsync();
        }

        private async Task<IActionResult> ShowPlanErrorAsync(string message)
        {
            Create = !IsEditingPlan;
            CanCreatePlan = true;
            ErrorMessage = message;
            EditingShiftAlreadyOff = IsEditingPlan && await _context.ShiftProductionPlans.AsNoTracking()
                .AnyAsync(plan => plan.PlanDate == NewPlanDate && plan.Shift == EditShift && plan.IsDayOff);
            ShiftInputs = Enumerable.Range(0, IsEditingPlan ? 1 : ProductionShifts.Count)
                .Select(i => ShiftInputs.ElementAtOrDefault(i) ?? new ShiftInput()).ToList();
            var assignedStaff = IsEditingPlan
                ? await EditableAssignments(NewPlanDate, EditShift!).Where(a => a.StaffId.HasValue)
                    .Select(a => a.StaffId!.Value).Distinct().ToArrayAsync()
                : [];
            await LoadAvailableStaffAsync(assignedStaff);
            if (IsEditingPlan) await LoadEditWorkerScheduleAsync(NewPlanDate);
            if (Create)
            {
                if (NewPlanDate >= Today && NewPlanDate.Year <= 2100)
                {
                    ExistingCreateShifts = await FindScheduledShiftsAsync(NewPlanDate, ProductionShifts);
                    ExpiredCreateShifts = FindExpiredShifts(NewPlanDate, ProductionShifts);
                }
                await LoadStaffWeekAsync();
                DisplayDate = PlanDate ?? Today;
            }
            return IsEditingPlan && Request.Headers["X-Requested-With"] == "XMLHttpRequest"
                ? Partial("_CreateDayPlan", this) : Page();
        }

        private IActionResult PlanEditUnavailable(DateOnly day, string message = "Chỉ được chỉnh sửa phân công của ngày hôm nay.")
        {
            ErrorMessage = message;
            return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        private string? ValidateShiftInput(string shift, ShiftInput input)
        {
            if (input.Note?.Length > 1000) return $"Ghi chú của {shift} tối đa 1.000 ký tự.";
            if (input.IsDayOff)
                return NewPlanDate >= Today ? null : "Chỉ được đánh dấu nghỉ cho ngày hôm nay hoặc ngày trong tương lai.";
            if (!DailyMaterialPlanning.ValidQuantity(input.ExpectedMaterialKg ?? 0))
                return $"{shift} cần khối lượng nguyên liệu và thành phẩm lớn hơn 0 kg, tối đa 2 chữ số thập phân.";
            input.ExpectedFinishedKg = decimal.Round(input.ExpectedMaterialKg!.Value * 4m / 9m, 2, MidpointRounding.AwayFromZero);
            if (!DailyMaterialPlanning.ValidQuantity(input.ExpectedFinishedKg.Value))
                return $"{shift} cần khối lượng nguyên liệu đủ để thành phẩm dự kiến đạt ít nhất 0,01 kg.";
            if (input.Stage1StaffIds.Count == 0)
                return $"Chọn ít nhất một công nhân cho công đoạn băm nguyên liệu của {shift}.";
            if (input.StaffByStage.Any(staff => staff.Any(id => id <= 0)))
                return $"Danh sách công nhân của {shift} không hợp lệ.";
            return null;
        }

        private async Task<bool> HasShiftRecordsAsync(IQueryable<PersonnelAssignment> assignments)
        {
            var ids = assignments.Select(a => a.AssignmentId);
            return await _context.EndOfShiftReports.AnyAsync(r => ids.Contains(r.AssignmentId))
                || await _context.ProductionQualityRequests.AnyAsync(r => ids.Contains(r.AssignmentId))
                || await _context.ProductionMaterialRequests.AnyAsync(r => ids.Contains(r.AssignmentId));
        }

        public async Task<IActionResult> OnPostDeletePlanAsync(DateOnly day, string? shift)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            if (day != Today || shift == null || !ProductionShifts.Contains(shift))
                return DeletePlanUnavailable(day, "Chỉ được xóa phân công của ngày hôm nay.");

            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                var assignments = await EditableAssignments(day, shift).ToListAsync();
                var assignedWorkers = assignments.Where(a => a.StaffId.HasValue).Select(a => a.StaffId!.Value).Distinct().ToArray();
                try {
                    if (assignedWorkers.Length > 0 && await _context.ShiftWorkerAbsences.AnyAsync(a =>
                        a.ShiftDate == day && a.Shift == shift && a.Status != "Cancelled" && assignedWorkers.Contains(a.WorkerId)))
                        throw new ProductionFlowException("Ca đã ghi nhận công nhân dừng làm, không thể xóa lịch sử phân công.");
                } catch (SqlException ex) when (ex.Number == 207) {
                    if (assignedWorkers.Length > 0 && await _context.ShiftWorkerAbsences.AnyAsync(a =>
                        a.ShiftDate == day && a.Shift == shift && assignedWorkers.Contains(a.WorkerId)))
                        throw new ProductionFlowException("Ca đã ghi nhận công nhân dừng làm, không thể xóa lịch sử phân công.");
                } catch (SqlException ex) when (ex.Number == 208) { }
                var plan = await _context.ShiftProductionPlans.SingleOrDefaultAsync(p => p.PlanDate == day && p.Shift == shift);
                if (assignments.Count == 0 && plan == null)
                    return DeletePlanUnavailable(day, "Ca này không còn phân công để xóa.");
                if (await HasShiftRecordsAsync(EditableAssignments(day, shift)))
                    return DeletePlanUnavailable(day, "Ca đã có báo cáo hoặc yêu cầu nghiệp vụ nên không thể xóa phân công.");

                _context.PersonnelAssignments.RemoveRange(assignments);
                if (plan != null) _context.ShiftProductionPlans.Remove(plan);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateException)
            {
                return DeletePlanUnavailable(day, "Không thể xóa phân công vì ca đã liên kết với dữ liệu khác.");
            }
            catch (ProductionFlowException ex)
            {
                return DeletePlanUnavailable(day, ex.Message);
            }
            SuccessMessage = $"Đã xóa phân công {shift} ngày {day:dd/MM/yyyy}.";
            return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        private IActionResult DeletePlanUnavailable(DateOnly day, string message)
        {
            DeleteErrorMessage = message;
            return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        private string? ValidateNewPlanDate() =>
            NewPlanDate >= Today ? null : "Chỉ được tạo phân công công việc từ hôm nay trở đi.";

        public async Task<IActionResult> OnPostCreatePlanAsync()
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            EditShift = null;

            if (!ModelState.IsValid || NewPlanDate.Year is < 2000 or > 2100 || ShiftInputs.Count != ProductionShifts.Count)
                return await ShowPlanErrorAsync("Vui lòng kiểm tra ngày sản xuất và các trường số lượng.");
            if (ValidateNewPlanDate() is { } dateError)
                return await ShowPlanErrorAsync(dateError);

            var shifts = ShiftInputs.Select((input, index) => (Name: ProductionShifts[index], Input: input))
                .Where(shift => shift.Input.SelectedMode != ShiftMode.Skip).ToList();
            if (shifts.Count == 0)
                return await ShowPlanErrorAsync("Vui lòng chọn Phân công hoặc Nghỉ cho ít nhất một ca.");

            var expiredShifts = FindExpiredShifts(NewPlanDate, shifts.Select(shift => shift.Name).ToArray());
            if (expiredShifts.Length > 0)
                return await ShowPlanErrorAsync($"{string.Join(", ", expiredShifts)} đã hết giờ, không thể tạo phân công mới.");

            foreach (var (name, input) in shifts)
            {
                if (ValidateShiftInput(name, input) is { } error)
                    return await ShowPlanErrorAsync(error);
            }

            var shiftNames = shifts.Select(shift => shift.Name).ToArray();
            var offNames = shifts.Where(shift => shift.Input.IsDayOff).Select(shift => shift.Name).ToArray();
            var workingShifts = shifts.Where(shift => !shift.Input.IsDayOff).ToList();
            var staffIds = workingShifts.SelectMany(shift => shift.Input.StaffByStage.SelectMany(ids => ids)).Distinct().ToArray();
            var manager = CurrentUserId;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                var activeManager = await _context.Users.AnyAsync(u => u.UserId == manager
                    && u.Role.RoleName == RoleConstants.Manager && u.Status == StatusConstants.Active);
                if (!activeManager) return RedirectToPage("/Auth/AccessDenied");

                var existing = await FindScheduledShiftsAsync(NewPlanDate, shiftNames);
                if (existing.Length > 0)
                    throw new ProductionFlowException($"{string.Join(", ", existing.Order())} đã có lịch ngày {NewPlanDate:dd/MM/yyyy}. Chỉ chọn ca chưa có lịch khi tạo phiếu mới.");
                expiredShifts = FindExpiredShifts(NewPlanDate, shiftNames);
                if (expiredShifts.Length > 0)
                    throw new ProductionFlowException($"{string.Join(", ", expiredShifts)} đã hết giờ, không thể tạo phân công mới.");
                var proposedWorkerShifts = workingShifts.SelectMany(shift =>
                    shift.Input.StaffByStage.SelectMany(ids => ids.Select(id => (StaffId: id, Shift: shift.Name))));
                await EnsureMaxTwoShiftsPerWorkerAsync(NewPlanDate, proposedWorkerShifts);
                var materialCapacity = await GetPlanMaterialCapacityAsync(NewPlanDate);
                var requestedMaterialKg = workingShifts.Sum(shift => shift.Input.ExpectedMaterialKg!.Value);
                if (requestedMaterialKg > materialCapacity)
                    throw new ProductionFlowException($"Tổng nguyên liệu dự kiến của các ca mới là {requestedMaterialKg.ToString("N2", CultureInfo.GetCultureInfo("vi-VN"))} kg, vượt quá lượng còn có thể phân công trong kho ({materialCapacity.ToString("N2", CultureInfo.GetCultureInfo("vi-VN"))} kg).");
                if (offNames.Length > 0 && await HasShiftRecordsAsync(_context.PersonnelAssignments
                    .Where(a => a.AssignmentDate == NewPlanDate && offNames.Contains(a.Shift))))
                    throw new ProductionFlowException("Ca đã có báo cáo hoặc yêu cầu nghiệp vụ không thể chuyển sang nghỉ.");

                var activeStaff = await _context.Users.CountAsync(u => staffIds.Contains(u.UserId)
                    && u.Role.RoleName == RoleConstants.Staff && u.Status == StatusConstants.Active);
                if (activeStaff != staffIds.Length)
                    throw new ProductionFlowException("Danh sách có tài khoản không còn hoạt động hoặc không thuộc vai trò nhân viên sản xuất.");

                foreach (var (name, input) in shifts)
                {
                    _context.ShiftProductionPlans.Add(new ShiftProductionPlan
                    {
                        PlanDate = NewPlanDate,
                        Shift = name,
                        IsDayOff = input.IsDayOff,
                        ExpectedMaterialKg = input.IsDayOff ? 0 : input.ExpectedMaterialKg!.Value,
                        ExpectedFinishedKg = input.IsDayOff ? 0 : input.ExpectedFinishedKg!.Value,
                        Note = InputValidator.Clean(input.Note)
                    });
                    if (input.IsDayOff) continue;
                    var assignments = input.StaffByStage.SelectMany((ids, index) => ids.Distinct().Select(id =>
                        new PersonnelAssignment
                        {
                            StaffId = id,
                            AssignedBy = manager,
                            AssignmentDate = NewPlanDate,
                            Shift = name,
                            ShiftPlanDate = NewPlanDate,
                            ShiftPlanShift = name,
                            TaskDescription = ProductionStages[index].TaskDescription,
                            Status = "Assigned"
                        }));
                    _context.PersonnelAssignments.AddRange(assignments);
                }

                var projected = workingShifts.Sum(shift => shift.Input.ExpectedMaterialKg!.Value);
                await NotifyWarehouseOfPlanAsync(workingShifts.Select(shift => shift.Name), projected, offNames);

                if (ValidateNewPlanDate() is { } expiredDateError)
                    throw new ProductionFlowException(expiredDateError);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (ProductionFlowException ex)
            {
                return await ShowPlanErrorAsync(ex.Message);
            }
            catch (Exception ex) when (ex is SqlException { Number: 1205 or 2601 or 2627 }
                or DbUpdateException { InnerException: SqlException { Number: 1205 or 2601 or 2627 } })
            {
                return await ShowPlanErrorAsync("Lịch ngày này vừa được cập nhật. Kiểm tra các ca đã phân công trước khi lưu lại.");
            }

            SuccessMessage = $"Đã lưu lịch ngày {NewPlanDate:dd/MM/yyyy} cho {shifts.Count} ca.";
            return RedirectToPage(new { PlanDate = NewPlanDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        public async Task<IActionResult> OnPostEditPlanAsync()
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;
            var day = NewPlanDate;
            var shift = EditShift;
            if (day != Today || shift == null || !ProductionShifts.Contains(shift))
                return PlanEditUnavailable(day);
            if (!ModelState.IsValid || ShiftInputs.Count != 1)
                return await ShowPlanErrorAsync("Vui lòng kiểm tra các trường số lượng và phân công.");

            var input = ShiftInputs[0];
            if (input.Mode == ShiftMode.Skip)
                return await ShowPlanErrorAsync("Vui lòng chọn Phân công hoặc Nghỉ cho ca này.");
            if (ValidateShiftInput(shift, input) is { } error)
                return await ShowPlanErrorAsync(error);

            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                var manager = CurrentUserId;
                if (!await _context.Users.AnyAsync(u => u.UserId == manager
                    && u.Role.RoleName == RoleConstants.Manager && u.Status == StatusConstants.Active))
                    return RedirectToPage("/Auth/AccessDenied");

                var assignments = await EditableAssignments(day, shift).ToListAsync();
                List<int> absentWorkers;
                try { absentWorkers = await _context.ShiftWorkerAbsences.Where(a => a.ShiftDate == day && a.Shift == shift
                    && (a.Status == "Pending" || a.Status == "Approved")).Select(a => a.WorkerId).ToListAsync(); }
                catch (SqlException ex) when (ex.Number == 207)
                {
                    absentWorkers = await _context.ShiftWorkerAbsences.Where(a => a.ShiftDate == day && a.Shift == shift)
                        .Select(a => a.WorkerId).ToListAsync();
                }
                catch (SqlException ex) when (ex.Number == 208) { absentWorkers = []; }
                if (input.StaffByStage.SelectMany(ids => ids).Any(absentWorkers.Contains))
                    throw new ProductionFlowException("Không thể phân công công nhân đã báo nghỉ trong ca này.");
                var projection = await _context.ShiftProductionPlans
                    .SingleOrDefaultAsync(p => p.PlanDate == day && p.Shift == shift);
                if (assignments.Count == 0 && projection == null)
                    return PlanEditUnavailable(day, "Ca này chưa có lịch để chỉnh sửa.");
                if (input.IsDayOff && projection?.IsDayOff != true && IsShiftInProgress(day, shift))
                    throw new ProductionFlowException($"Không thể chuyển {shift} sang nghỉ khi ca đang diễn ra.");
                var proposedWorkerShifts = input.IsDayOff
                    ? Enumerable.Empty<(int StaffId, string Shift)>()
                    : input.StaffByStage.SelectMany(ids => ids.Select(id => (StaffId: id, Shift: shift)));
                await EnsureMaxTwoShiftsPerWorkerAsync(day, proposedWorkerShifts, shift);
                var materialCapacity = await GetPlanMaterialCapacityAsync(day, shift);
                var requestedMaterialKg = input.IsDayOff ? 0m : input.ExpectedMaterialKg!.Value;
                if (requestedMaterialKg > materialCapacity)
                    throw new ProductionFlowException($"Nguyên liệu dự kiến của ca này vượt quá lượng còn có thể phân công trong kho ({materialCapacity.ToString("N2", CultureInfo.GetCultureInfo("vi-VN"))} kg).");

                var removed = new List<PersonnelAssignment>();
                var added = new List<PersonnelAssignment>();
                if (input.IsDayOff)
                {
                    if (absentWorkers.Count > 0)
                        throw new ProductionFlowException("Ca đã ghi nhận công nhân dừng làm, không thể chuyển cả ca sang nghỉ.");
                    if (await HasShiftRecordsAsync(_context.PersonnelAssignments
                        .Where(a => a.AssignmentDate == day && a.Shift == shift)))
                        throw new ProductionFlowException("Ca đã có báo cáo hoặc yêu cầu nghiệp vụ không thể chuyển sang nghỉ.");
                    removed.AddRange(assignments);
                }
                else
                {
                    var workersByStage = input.StaffByStage;
                    for (var i = 0; i < ProductionStages.Count; i++)
                    {
                        var stageRows = AssignmentsForStage(assignments, i).Where(a => a.StaffId.HasValue && !absentWorkers.Contains(a.StaffId.Value)).ToList();
                        var selected = workersByStage[i].ToHashSet();
                        removed.AddRange(stageRows.Where(a => !selected.Contains(a.StaffId!.Value)));
                        foreach (var staffId in selected.Except(stageRows.Select(a => a.StaffId!.Value)))
                        {
                            added.Add(new PersonnelAssignment
                            {
                                StaffId = staffId,
                                AssignedBy = manager,
                                AssignmentDate = day,
                                Shift = shift,
                                ShiftPlanDate = day,
                                ShiftPlanShift = shift,
                                TaskDescription = ProductionStages[i].TaskDescription,
                                Status = "Assigned"
                            });
                        }
                    }
                }

                var addedStaff = added.Select(a => a.StaffId!.Value).Distinct().ToArray();
                if (addedStaff.Length > 0 && await _context.Users.CountAsync(u => addedStaff.Contains(u.UserId)
                    && u.Role.RoleName == RoleConstants.Staff && u.Status == StatusConstants.Active) != addedStaff.Length)
                    throw new ProductionFlowException("Chỉ được thêm công nhân có tài khoản đang hoạt động.");

                var removedIds = removed.Select(a => a.AssignmentId).ToArray();
                if (!input.IsDayOff && removedIds.Length > 0 && await HasShiftRecordsAsync(_context.PersonnelAssignments
                    .Where(a => removedIds.Contains(a.AssignmentId))))
                    throw new ProductionFlowException("Giữ lại công nhân ở công đoạn đã phát sinh báo cáo hoặc yêu cầu.");

                var note = InputValidator.Clean(input.Note);
                var materialKg = input.IsDayOff ? 0 : input.ExpectedMaterialKg!.Value;
                var finishedKg = input.IsDayOff ? 0 : input.ExpectedFinishedKg!.Value;
                var changed = projection == null || removed.Count > 0 || added.Count > 0 || projection.IsDayOff != input.IsDayOff
                    || projection.ExpectedMaterialKg != materialKg || projection.ExpectedFinishedKg != finishedKg || projection.Note != note;
                if (changed)
                {
                    if (projection == null)
                    {
                        projection = new ShiftProductionPlan { PlanDate = day, Shift = shift };
                        _context.ShiftProductionPlans.Add(projection);
                    }
                    projection.IsDayOff = input.IsDayOff;
                    projection.ExpectedMaterialKg = materialKg;
                    projection.ExpectedFinishedKg = finishedKg;
                    projection.Note = note;
                    foreach (var assignment in assignments.Except(removed))
                    {
                        assignment.ShiftPlanDate = day;
                        assignment.ShiftPlanShift = shift;
                    }
                    _context.PersonnelAssignments.RemoveRange(removed);
                    _context.PersonnelAssignments.AddRange(added);
                    await NotifyWarehouseOfPlanAsync(input.IsDayOff ? [] : [shift], materialKg, input.IsDayOff ? [shift] : []);
                    if (day != Today) return PlanEditUnavailable(day);
                    await _context.SaveChangesAsync();
                }
                await transaction.CommitAsync();
            }
            catch (ProductionFlowException ex)
            {
                return await ShowPlanErrorAsync(ex.Message);
            }
            catch (Exception ex) when (ex is SqlException { Number: 1205 or 2601 or 2627 }
                or DbUpdateException { InnerException: SqlException { Number: 1205 or 2601 or 2627 } })
            {
                return await ShowPlanErrorAsync("Lịch ngày này vừa được cập nhật. Kiểm tra phân công trước khi lưu lại.");
            }

            SuccessMessage = input.IsDayOff ? $"Đã đánh dấu {shift} ngày {day:dd/MM/yyyy} là ca nghỉ."
                : $"Đã lưu phân công {shift} ngày {day:dd/MM/yyyy}.";
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest") return new JsonResult(new { success = true });
            return RedirectToPage(new { PlanDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ShiftFilter = shift });
        }

        private async Task NotifyWarehouseOfPlanAsync(IEnumerable<string> workingShifts, decimal projected, string[] daysOff)
        {
            var details = new List<string>();
            if (projected > 0) details.Add($"{string.Join(", ", workingShifts)} dự kiến tiêu thụ {projected:N2} kg.");
            if (daysOff.Length > 0) details.Add($"{string.Join(", ", daysOff)} nghỉ.");
            var keepers = await _context.Users.Where(u => u.Role.RoleName == RoleConstants.WarehouseStaff
                && u.Status == StatusConstants.Active).Select(u => u.UserId).ToListAsync();
            foreach (var keeper in keepers)
                Notifier.Add(_context, keeper, "Phân công lao động đã cập nhật",
                    $"Ngày {NewPlanDate:dd/MM/yyyy}, {string.Join(" ", details)}",
                    $"/Warehouse/Index?tab=plans&PlanDate={NewPlanDate:yyyy-MM-dd}&AllPlanShifts=true");
        }

        public async Task<IActionResult> OnPostSaveDailyMaterialAsync() {
            var check=RequireRole(RoleConstants.Manager);if(check!=null)return check;
            if(!ModelState.IsValid){ErrorMessage="Ngày và khối lượng dự kiến không hợp lệ.";return RedirectToPage();}
            if (EstimateDate != Today) return PlanEditUnavailable(EstimateDate);
            await using var tx=await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            try{await new DailyMaterialPlanning(_context).Set(CurrentUserId,EstimateDate,EstimateKg);await _context.SaveChangesAsync();await tx.CommitAsync();SuccessMessage=$"Đã cập nhật {EstimateKg:N2} kg dự kiến ngày {EstimateDate:dd/MM/yyyy} cho Thủ kho.";}
            catch(ProductionFlowException ex){ErrorMessage=ex.Message;}
            return RedirectToPage(new { PlanDate = EstimateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        public class StageGroup
        {
            public string TaskDescription { get; set; } = string.Empty;
            public List<PersonnelAssignment> Assignments { get; set; } = new();
        }

        public static List<StageGroup> GetStageGroupsForPlan(PlanGroup plan) => plan.Stages
            .GroupBy(a => a.TaskDescription ?? "Công đoạn sản xuất", StringComparer.OrdinalIgnoreCase)
            .Select(group => new StageGroup
            {
                TaskDescription = group.Key,
                Assignments = group.GroupBy(a => a.StaffId).Select(workers => workers.First()).ToList()
            }).ToList();
    }
}
