using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Maintenance
{
    /// <summary>
    /// Staff tạo yêu cầu sửa chữa, hoặc chỉnh sửa và gửi lại yêu cầu đã bị Manager từ chối (?id=).
    /// </summary>
    public class CreateModel : BasePageModel
    {
        private readonly AppDbContext _context;

        public CreateModel(AppDbContext context)
        {
            _context = context;
        }

        // Có giá trị khi chỉnh sửa yêu cầu bị từ chối
        [BindProperty(SupportsGet = true)]
        public int? Id { get; set; }

        [BindProperty] public int MachineId { get; set; }
        [BindProperty] public string Title { get; set; } = string.Empty;
        [BindProperty] public string? Description { get; set; }
        [BindProperty] public string Severity { get; set; } = "Medium";
        [BindProperty] public bool MachineStopped { get; set; }

        public bool IsEdit => Id.HasValue;
        public string? RejectionReason { get; private set; }
        public List<Machine> Machines { get; private set; } = new();
        public Dictionary<int, ActiveRepairInfo> ActiveRepairs { get; private set; } = new();
        public ActiveRepairInfo? ConflictRepair { get; private set; }

        // Hiển thị tại chỗ (không dùng TempData) để giữ nguyên dữ liệu đã nhập khi có lỗi
        public string? FormError { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(RoleConstants.Staff);
            if (check != null) return check;

            if (Id.HasValue)
            {
                var request = await _context.MaintenanceRequests
                    .AsNoTracking()
                    .Include(r => r.BrokenReport)
                    .FirstOrDefaultAsync(r => r.RequestId == Id.Value);

                var denied = CheckEditable(request);
                if (denied != null) return denied;

                MachineId = request!.BrokenReport.MachineId;
                Title = IndexModel.DisplayTitle(request.Title, request.Description);
                Description = NoteTags.Plain(request.Description);
                Severity = request.Priority ?? "Medium";
                MachineStopped = request.MachineStopped;
                RejectionReason = request.RejectionReason ?? NoteTags.Get(request.Description, NoteTags.Rejected);
            }

            await LoadMachinesAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var check = RequireRole(RoleConstants.Staff);
            if (check != null) return check;

            MaintenanceRequest? request = null;
            if (Id.HasValue)
            {
                request = await _context.MaintenanceRequests
                    .Include(r => r.BrokenReport)
                    .FirstOrDefaultAsync(r => r.RequestId == Id.Value);

                var denied = CheckEditable(request);
                if (denied != null) return denied;
                RejectionReason = request!.RejectionReason ?? NoteTags.Get(request.Description, NoteTags.Rejected);
            }

            await LoadMachinesAsync();

            string? error = null;
            Machine? machine = null;

            if (MachineId <= 0)
            {
                error = "Vui lòng chọn máy cần sửa chữa.";
            }
            else
            {
                machine = Machines.FirstOrDefault(m => m.MachineId == MachineId);
                if (machine == null)
                {
                    error = "Không tìm thấy máy được chọn.";
                }
                else
                {
                    var activeRepair = await MachineStatusGuard.FindActiveRepairAsync(_context, machine.MachineId, request?.RequestId);
                    if (activeRepair != null)
                    {
                        ConflictRepair = activeRepair;
                        ActiveRepairs[machine.MachineId] = activeRepair;
                        error = request == null
                            ? $"Máy '{machine.MachineCode} – {machine.MachineName}' đang trong quá trình sửa chữa (yêu cầu {activeRepair.Code} – {activeRepair.StatusLabel}), không thể tạo thêm yêu cầu mới."
                            : $"Máy '{machine.MachineCode} – {machine.MachineName}' đang trong quá trình sửa chữa (yêu cầu {activeRepair.Code} – {activeRepair.StatusLabel}), không thể gửi lại yêu cầu cho máy này.";
                    }
                }
            }

            error ??= InputValidator.First(
                InputValidator.Text(Title, "Tiêu đề / hiện tượng", 150, required: true),
                InputValidator.Text(Description, "Mô tả chi tiết", 2000),
                InputValidator.Status(Severity, RepairStatus.PriorityLevels, "Mức độ nghiêm trọng"));

            if (error != null)
            {
                FormError = error;
                return Page();
            }

            var now = DateTime.Now;
            var title = Title.Trim();
            // Khu vực lấy từ danh mục máy, không cho nhập tay
            var location = string.IsNullOrWhiteSpace(machine!.Area) ? "Chưa xác định khu vực" : machine.Area.Trim();
            var detail = InputValidator.Clean(Description);
            var reportText = detail == null ? title : $"{title} — {detail}";

            if (request == null)
            {
                // Tạo mới: báo cáo sự cố + yêu cầu + nhật ký trong cùng một lần lưu
                var report = new BrokenEquipmentReport
                {
                    MachineId = machine!.MachineId,
                    Description = reportText,
                    ReportedBy = CurrentUserId,
                    ReportDate = now,
                    Status = StatusConstants.Reported,
                    Severity = Severity
                };

                var created = new MaintenanceRequest
                {
                    BrokenReport = report,
                    RequestedBy = CurrentUserId,
                    RequestDate = now,
                    Status = RepairStatus.Pending,
                    Priority = Severity,
                    Title = title,
                    Location = location,
                    MachineStopped = MachineStopped,
                    Description = detail
                };
                created.Logs.Add(new MaintenanceRequestLog
                {
                    Action = RepairAction.Created,
                    ToStatus = RepairStatus.Pending,
                    ActorId = CurrentUserId,
                    CreatedAt = now
                });

                _context.MaintenanceRequests.Add(created);

                // Báo máy đã dừng: đổi trạng thái máy sang Ngừng hoạt động và khóa tới khi sửa xong
                if (MachineStopped)
                {
                    var tracked = await _context.Machines.FindAsync(machine.MachineId);
                    if (tracked != null) MachineStatusGuard.MarkDown(tracked);
                }
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Đã gửi yêu cầu sửa chữa REQ-{created.RequestId:D4} cho '{machine.MachineCode} – {machine.MachineName}'. Đang chờ Quản lý duyệt.";
                return RedirectToPage("/Maintenance/Details", new { id = created.RequestId });
            }

            // Chỉnh sửa và gửi lại yêu cầu bị từ chối
            var oldMachineId = request.BrokenReport.MachineId;
            request.BrokenReport.MachineId = machine!.MachineId;
            request.BrokenReport.Description = reportText;
            request.BrokenReport.Severity = Severity;
            request.BrokenReport.Status = StatusConstants.Reported;

            request.Title = title;
            request.Location = location;
            request.MachineStopped = MachineStopped;
            request.Description = detail;
            request.Priority = Severity;
            request.Status = RepairStatus.Pending;

            // Đồng bộ khóa trạng thái máy (máy cũ nếu đổi máy, máy mới nếu báo dừng)
            if (oldMachineId != machine.MachineId)
                await MachineStatusGuard.ReleaseAsync(_context, oldMachineId, request.RequestId);
            if (MachineStopped)
            {
                var tracked = await _context.Machines.FindAsync(machine.MachineId);
                if (tracked != null) MachineStatusGuard.MarkDown(tracked);
            }
            else
            {
                await MachineStatusGuard.ReleaseAsync(_context, machine.MachineId, request.RequestId);
            }

            request.Logs.Add(new MaintenanceRequestLog
            {
                Action = RepairAction.Resubmitted,
                FromStatus = RepairStatus.Rejected,
                ToStatus = RepairStatus.Pending,
                ActorId = CurrentUserId,
                CreatedAt = now
            });

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã chỉnh sửa và gửi lại yêu cầu REQ-{request.RequestId:D4}. Đang chờ Quản lý duyệt.";
            return RedirectToPage("/Maintenance/Details", new { id = request.RequestId });
        }

        // Chỉ người tạo mới được sửa, và chỉ khi yêu cầu đang bị từ chối
        private IActionResult? CheckEditable(MaintenanceRequest? request)
        {
            if (request == null || request.RequestedBy != CurrentUserId)
            {
                TempData["ErrorMessage"] = "Không tìm thấy yêu cầu sửa chữa của bạn.";
                return RedirectToPage("/Maintenance/Index");
            }

            if (RepairStatus.Normalize(request.Status) != RepairStatus.Rejected)
            {
                TempData["ErrorMessage"] = $"Yêu cầu REQ-{request.RequestId:D4} không ở trạng thái bị từ chối nên không thể chỉnh sửa.";
                return RedirectToPage("/Maintenance/Details", new { id = request.RequestId });
            }

            return null;
        }

        private async Task LoadMachinesAsync()
        {
            Machines = await _context.Machines.AsNoTracking().OrderBy(m => m.MachineCode).ToListAsync();
            ActiveRepairs = await MachineStatusGuard.ActiveRepairsByMachineAsync(_context, Id);
        }
    }
}
