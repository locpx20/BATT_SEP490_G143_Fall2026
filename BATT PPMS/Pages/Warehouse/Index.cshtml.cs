using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using BATT_PPMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Warehouse;

public class IndexModel(ProductionManagementDbContext db) : BasePageModel
{
    public bool CanReceive => IsWarehouseStaff;
    public bool StaffView => IsStaff;
    // Navigation is optional on POST: receipt forms submit their own handler fields.
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; } = "receipts";
    [BindProperty(SupportsGet = true)] public string? StatusFilter { get; set; }
    [BindProperty(SupportsGet = true)] public string? ShiftFilter { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? ReceiptDate { get; set; }
    public string? ReceiptDateInput => ReceiptDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    public DateOnly SelectedReceiptDate { get; private set; } = DateOnly.FromDateTime(ProductionFlow.Now);
    public string? ReceiptNavigationDate => Tab == "receipts" && !StaffView && !IsWarehouseStaff
        ? SelectedReceiptDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
        : ReceiptDateInput;
    public List<string?> ReceiptShifts { get; set; } = new();
    [BindProperty(SupportsGet = true)] public DateOnly PlanDate { get; set; } = DateOnly.FromDateTime(ProductionFlow.Now);
    [BindProperty(SupportsGet = true)] public bool AllPlanShifts { get; set; }
    public bool PlanDateInvalid { get; private set; }
    public string? PlanDateInput => (IsWarehouseStaff && !Request.Query.ContainsKey(nameof(PlanDate))) || PlanDateInvalid
        ? null : PlanDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    public PageWindow Pagination { get; set; } = new(0, 1);
    public List<FinishedGoodsReceipt> Receipts { get; set; } = new();
    public List<DateOnly> ReceiptDays { get; private set; } = new();
    public IReadOnlyDictionary<int, string> ReceiptGrades { get; private set; } = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, string> ReceiptStorageGrades { get; private set; } = new Dictionary<int, string>();
    public List<PersonnelAssignment> Plans { get; set; } = new();
    public List<string?> PlanShifts { get; set; } = new();
    public List<ProductionQualityRequest> ReadyQc { get; set; } = new();
    public List<AppNotification> Notices { get; set; } = new();
    public DailyMaterialPlan? DailyPlan { get; set; }
    public IReadOnlyDictionary<string, ShiftProductionPlan> ShiftPlans { get; private set; }
        = new Dictionary<string, ShiftProductionPlan>();
    public decimal AvailableStockKg { get; set; }
    [BindProperty(SupportsGet = true)] public int QualityRequestId { get; set; }
    [BindProperty(SupportsGet = true)] public int? Step { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? QcDate { get; set; }
    [BindProperty(SupportsGet = true)] public string? QcShift { get; set; }
    public DateOnly SelectedQcDate { get; set; }
    public List<string> QcShiftsForDate { get; set; } = new();
    public List<ProductionQualityRequest> FilteredQcRequests { get; set; } = new();
    public int EffectiveStep { get; private set; } = 4;
    public bool StaffReceivedView => StaffView && EffectiveStep == 5;
    public int? StaffReceiptStep => StaffView ? (StaffReceivedView ? 5 : 4) : null;
    public static IReadOnlyList<string> OpenReceiptStatuses { get; } = ["Pending", "Rejected"];
    public DateOnly Today => DateOnly.FromDateTime(ProductionFlow.Now);
    public List<QcShiftOption> StaffAssignments { get; set; } = new();
    public List<ProductionQualityRequest> StaffQcRows { get; set; } = new();
    public IReadOnlyDictionary<int, ProductionQcResult> StaffQcResults { get; private set; } = new Dictionary<int, ProductionQcResult>();
    public bool CanManageStaffQc(ProductionQualityRequest request) => request.Inspection.RequestedBy == CurrentUserId;

    public static string FormatShift(string? shift) {
        if (string.IsNullOrWhiteSpace(shift)) return "Chưa ghi nhận ca";
        var trimmed = shift.Trim();
        return trimmed.StartsWith("Ca", StringComparison.OrdinalIgnoreCase) ? trimmed : $"Ca {trimmed}";
    }
    [TempData] public string? SuccessMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }
    public async Task<IActionResult> OnGetAsync() {
        var check = RequireRole(RoleConstants.WarehouseStaff, RoleConstants.Manager, RoleConstants.Owner, RoleConstants.Staff);
        if (check != null) return check;
        if (Tab is not ("plans" or "receipts")) Tab = "receipts";
        if ((IsStaff || IsWarehouseStaff) && Tab == "plans")
            return RedirectToPage("/Personnel/Index", new {
                PlanDate = Request.Query.ContainsKey(nameof(PlanDate)) ? Request.Query[nameof(PlanDate)].ToString() : null,
                Week = Request.Query.ContainsKey("Week") ? Request.Query["Week"].ToString() : null
            });
        var page = PageWindow.ReadRequestedPage(Request.Query, PageNumber);
        if (Tab == "plans") {
            PlanDateInvalid = Request.Query.ContainsKey(nameof(PlanDate))
                && (string.IsNullOrWhiteSpace(Request.Query[nameof(PlanDate)])
                    || (ModelState.TryGetValue(nameof(PlanDate), out var dateState) && dateState.Errors.Count > 0));
            if (PlanDateInvalid && !IsWarehouseStaff) ErrorMessage = "Vui lòng chọn ngày sản xuất hợp lệ.";
            if (!PlanDateInvalid) {
                ShiftPlans = await db.ShiftProductionPlans.AsNoTracking().Where(plan => plan.PlanDate == PlanDate)
                    .ToDictionaryAsync(plan => plan.Shift);
                if (!IsWarehouseStaff) {
                    DailyPlan=await db.DailyMaterialPlans.AsNoTracking().SingleOrDefaultAsync(x=>x.PlanDate==PlanDate);
                    AvailableStockKg=await db.RawMaterials.Where(x=>x.Unit.Trim().ToLower()=="kg").SumAsync(x=>(decimal?)x.CurrentQuantity)??0;
                }
                var query = db.PersonnelAssignments.AsNoTracking().Include(x => x.Staff).Include(x => x.AssignedByNavigation).Where(x => x.AssignmentDate == PlanDate);
                if (IsWarehouseStaff) {
                    PlanShifts = (await query.Select(x => x.Shift).Distinct().ToListAsync())
                        .Union(ShiftPlans.Values.Where(p => p.IsDayOff).Select(p => (string?)p.Shift))
                        .OrderBy(shift => shift).ToList();
                    if (AllPlanShifts) {
                        Plans = await query.OrderBy(x => x.Shift).ThenBy(x => x.AssignmentId).ToListAsync();
                    } else if (PlanShifts.Count > 0) {
                        Pagination = new(PlanShifts.Count, page, pageSize: 1);
                        var shift = PlanShifts[Pagination.Offset];
                        Plans = await query.Where(x => x.Shift == shift).OrderBy(x => x.AssignmentId).ToListAsync();
                    }
                } else {
                    Pagination = new(await query.CountAsync(), page);
                    Plans = await query.OrderBy(x => x.Shift).ThenBy(x => x.AssignmentId).Skip(Pagination.Offset).Take(PageWindow.Size).ToListAsync();
                }
            }
        } else {
            if (IsStaff)
                EffectiveStep = Step is >= 1 and <= 5 ? Step.Value : QualityRequestId > 0 ? 3 : 4;

            if (IsStaff && EffectiveStep == 1) {
                StaffAssignments = await new ProductionFlow(db).QcShiftOptions(CurrentUserId);
            } else if (IsStaff && EffectiveStep is 2 or 3) {
                var staffQcRequests = await new ProductionFlow(db).QualityQuery.AsNoTracking()
                    .Where(x => x.Inspection.RequestedBy == CurrentUserId && x.Assignment.StaffId == CurrentUserId && x.Assignment.Status != "Cancelled")
                    .OrderByDescending(x => x.RequestId)
                    .ToListAsync();
                ReadyQc = staffQcRequests.Where(x => x.Inspection.Status == "Completed" && x.Inspection.Result == "Pass" && x.Receipt == null).ToList();
                SelectedQcDate = QcDate ?? Today;
                QcShiftsForDate = staffQcRequests
                    .Where(x => x.Assignment.AssignmentDate == SelectedQcDate)
                    .Select(x => x.Assignment.Shift!)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct()
                    .OrderBy(s => s)
                    .ToList();

                var qcFiltered = staffQcRequests.Where(x => x.Assignment.AssignmentDate == SelectedQcDate);
                if (!string.IsNullOrWhiteSpace(QcShift)) {
                    qcFiltered = qcFiltered.Where(x => string.Equals(x.Assignment.Shift, QcShift, StringComparison.OrdinalIgnoreCase));
                }
                FilteredQcRequests = qcFiltered.ToList();
            } else if (IsStaff && EffectiveStep == 4) {
                StaffAssignments = await new ProductionFlow(db).QcShiftOptions(CurrentUserId, includePast: true);
                StaffQcRows = await new ProductionFlow(db).QualityQuery.AsNoTracking()
                    .Where(q => q.Inspection.RequestedBy == CurrentUserId || db.PersonnelAssignments.Any(a =>
                        a.StaffId == CurrentUserId && a.Status != "Cancelled"
                        && a.AssignmentDate == q.Assignment.AssignmentDate && a.Shift == q.Assignment.Shift))
                    .OrderByDescending(q => q.RequestId).ToListAsync();
                var qcIds = StaffQcRows.Select(q => q.RequestId).ToArray();
                if (qcIds.Length > 0)
                    StaffQcResults = await db.ProductionQcResults.AsNoTracking()
                        .Where(result => qcIds.Contains(result.RequestId))
                        .ToDictionaryAsync(result => result.RequestId);
                var legacyInspections = await db.Qcinspections.AsNoTracking()
                    .Include(inspection => inspection.Batch)
                    .Include(inspection => inspection.RequestedByNavigation)
                    .Include(inspection => inspection.InspectedByNavigation)
                    .Where(inspection => inspection.RequestedBy == CurrentUserId
                        && !db.ProductionQualityRequests.Any(request => request.InspectionId == inspection.InspectionId))
                    .ToListAsync();
                StaffQcRows.AddRange(legacyInspections.Select(inspection => new ProductionQualityRequest {
                    RequestId = -inspection.InspectionId,
                    Inspection = inspection,
                    CreatedAt = inspection.RequestDate,
                    Assignment = new PersonnelAssignment { AssignmentDate = inspection.Batch.ProductionDate, Shift = "Chưa liên kết ca" }
                }));
            } else {
                await LoadReceiptsAsync(page);
            }
        }
        Notices=IsWarehouseStaff && Tab=="plans"
            ? await WarehouseNavigationNotices.OpenAsync(db,CurrentUserId,WarehouseNavigationNotice.Plans,HttpContext.RequestAborted)
            : await Notifier.TakeUnreadAsync(db,CurrentUserId,preserveWarehouseNavigationNotices:IsWarehouseStaff,urlPrefix:"/Warehouse/Index");
        return Page();
    }

    private async Task LoadReceiptsAsync(int page)
    {
        var query = db.FinishedGoodsReceipts.AsNoTracking().Include(x => x.Requester).Include(x => x.Receiver)
                .Include(x => x.QualityRequest).ThenInclude(x => x.Assignment)
                .Include(x => x.QualityRequest).ThenInclude(x => x.Report)
                .Include(x => x.QualityRequest).ThenInclude(x => x.Inspection).ThenInclude(x => x.Batch).AsQueryable();
        if (IsStaff) {
            if (!StaffReceivedView)
                query = query.Where(x => x.RequestedBy == CurrentUserId || db.PersonnelAssignments.Any(a =>
                    a.StaffId == CurrentUserId && a.Status != "Cancelled"
                    && a.AssignmentDate == x.QualityRequest.Assignment.AssignmentDate
                    && a.Shift == x.QualityRequest.Assignment.Shift));
            // The former confirmation status already recorded the stock movement.
            query = StaffReceivedView
                ? query.Where(x => x.Status == "Received" || x.Status == "AwaitingStaffConfirmation")
                : query.Where(x => OpenReceiptStatuses.Contains(x.Status));
            if (StaffReceivedView || !OpenReceiptStatuses.Contains(StatusFilter ?? ""))
                StatusFilter = null;
        }

        if (StatusFilter == "AwaitingStaffConfirmation")
            StatusFilter = "Received";
        if (string.IsNullOrWhiteSpace(StatusFilter))
            StatusFilter = null;
        var statusQuery = StatusFilter switch
        {
            null => query,
            "Received" => query.Where(x => x.Status == "Received" || x.Status == "AwaitingStaffConfirmation"),
            _ => query.Where(x => x.Status == StatusFilter)
        };
        if (IsWarehouseStaff) {
            if (ReceiptDate is { } warehouseDate) {
                query = query.Where(x => x.QualityRequest.Assignment.AssignmentDate == warehouseDate);
                statusQuery = statusQuery.Where(x => x.QualityRequest.Assignment.AssignmentDate == warehouseDate);
            }
        } else if (!IsStaff) {
            SelectedReceiptDate = ReceiptDate ?? await statusQuery.OrderByDescending(x => x.ReceiptId)
                .Select(x => (DateOnly?)x.QualityRequest.Assignment.AssignmentDate).FirstOrDefaultAsync() ?? Today;
            query = query.Where(x => x.QualityRequest.Assignment.AssignmentDate == SelectedReceiptDate);
            statusQuery = statusQuery.Where(x => x.QualityRequest.Assignment.AssignmentDate == SelectedReceiptDate);
        } else if (ReceiptDate is { } receiptDate) {
            statusQuery = statusQuery.Where(x => x.QualityRequest.Assignment.AssignmentDate == receiptDate);
        }

        var shiftQuery = IsStaff ? statusQuery : query;
        ReceiptShifts = await shiftQuery.Select(x => x.QualityRequest.Assignment.Shift)
            .Where(x => x != null && x.Trim() != "").Distinct().OrderBy(x => x).ToListAsync();
        if (!string.IsNullOrWhiteSpace(ShiftFilter) && !ReceiptShifts.Contains(ShiftFilter))
            ShiftFilter = null;
        if (!string.IsNullOrWhiteSpace(ShiftFilter))
            statusQuery = statusQuery.Where(x => x.QualityRequest.Assignment.Shift == ShiftFilter);
        if (IsWarehouseStaff) {
            var firstReceipt = await db.FinishedGoodsReceipts.AsNoTracking()
                .Select(x => (DateOnly?)x.QualityRequest.Assignment.AssignmentDate).MinAsync();
            var lastReceipt = await db.FinishedGoodsReceipts.AsNoTracking()
                .Select(x => (DateOnly?)x.QualityRequest.Assignment.AssignmentDate).MaxAsync();
            var firstAssignment = await db.PersonnelAssignments.AsNoTracking()
                .Where(a => a.Status != "Cancelled" && a.AssignmentDate <= Today)
                .Select(a => (DateOnly?)a.AssignmentDate).MinAsync();
            var firstDay = new[] { firstReceipt, firstAssignment, (DateOnly?)Today }.Where(d => d.HasValue).Min()!.Value;
            var lastDay = lastReceipt > Today ? lastReceipt.Value : Today;
            if (ReceiptDate is { } selectedDate) {
                Pagination = new(1, page, pageSize: 7);
                ReceiptDays = [selectedDate];
            } else {
                var totalDays = lastDay.DayNumber - firstDay.DayNumber + 1;
                Pagination = new(totalDays, page, pageSize: 7);
                ReceiptDays = Enumerable.Range(Pagination.Offset, Math.Min(7, totalDays - Pagination.Offset))
                    .Select(offset => lastDay.AddDays(-offset)).ToList();
            }
            var firstVisible = ReceiptDays[^1];
            var lastVisible = ReceiptDays[0];
            Receipts = await statusQuery.Where(x => x.QualityRequest.Assignment.AssignmentDate >= firstVisible
                    && x.QualityRequest.Assignment.AssignmentDate <= lastVisible)
                .OrderByDescending(x => x.QualityRequest.Assignment.AssignmentDate)
                .ThenByDescending(x => x.ReceiptId).ToListAsync();
        } else {
            Pagination = new(await statusQuery.CountAsync(), page);
            var ordered = StaffReceivedView
                ? statusQuery.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.ReceiptId)
                : statusQuery.OrderByDescending(x => x.ReceiptId);
            Receipts = await ordered.Skip(Pagination.Offset).Take(PageWindow.Size).ToListAsync();
        }
        var passedRequestIds = Receipts.Where(r => r.QualityRequest.Inspection is { Status: "Completed", Result: "Pass" })
            .Select(r => r.QualityRequestId).ToArray();
        if (passedRequestIds.Length > 0)
            ReceiptGrades = await db.ProductionQcResults.AsNoTracking()
                .Where(result => passedRequestIds.Contains(result.RequestId) && (result.Grade == "A" || result.Grade == "B"))
                .ToDictionaryAsync(result => result.RequestId, result => result.Grade);
        var receiptIds = Receipts.Select(r => r.ReceiptId).ToArray();
        if (receiptIds.Length > 0)
            ReceiptStorageGrades = await db.FinishedGoodsReceipts.AsNoTracking()
                .Where(r => receiptIds.Contains(r.ReceiptId) && (r.StorageGrade == "A" || r.StorageGrade == "B"))
                .ToDictionaryAsync(r => r.QualityRequestId, r => r.StorageGrade!);
    }
    public async Task<IActionResult> OnGetInboxCountsAsync() {
        var check = RequireRole(RoleConstants.WarehouseStaff);
        if (check != null) return check;
        Response.Headers["Cache-Control"] = "no-store";
        return new JsonResult(await WarehouseInboxSummary.ReadAsync(db, CurrentUserId, HttpContext.RequestAborted));
    }
    private async Task<IActionResult> Act(Func<Task<int>> action, string success, string tab, int? step = null, DateOnly? qcDate = null, string? qcShift = null, int? failureStep = null) {
        if (!ModelState.IsValid) {
            ErrorMessage = "Dữ liệu nhập không hợp lệ. Vui lòng kiểm tra lại.";
            return RedirectToPage(new { tab, step = failureStep ?? step, qcDate, qcShift });
        }
        try { await action(); SuccessMessage = success; }
        catch (ProductionFlowException ex) {
            ErrorMessage = ex.Message;
            return RedirectToPage(new { tab, step = failureStep ?? step, qcDate, qcShift });
        }
        return RedirectToPage(new { tab, step, qcDate, qcShift });
    }
    public async Task<IActionResult> OnPostRequestQcAsync(int assignmentId, int? bags, string? note, bool hasShiftIncident, string? exceptionReason, bool returnToList = false) {
        var check = RequireRole(RoleConstants.Staff); if (check != null) return check;
        if (returnToList) {
            if (!ModelState.IsValid) ErrorMessage = "Dữ liệu nhập không hợp lệ. Vui lòng kiểm tra lại.";
            else try {
                await new ProductionFlow(db).RequestQc(CurrentUserId, assignmentId, bags, note, hasShiftIncident, exceptionReason);
                SuccessMessage = "Đã gửi yêu cầu kiểm tra chất lượng cho nhân viên QC.";
            } catch (ProductionFlowException ex) { ErrorMessage = ex.Message; }
            return RedirectToPage(new { tab = "receipts", step = 4, ReceiptDate = ReceiptDateInput, PageNumber });
        }
        var assignment = await db.PersonnelAssignments.AsNoTracking().FirstOrDefaultAsync(x => x.AssignmentId == assignmentId);
        var targetDate = assignment?.AssignmentDate ?? Today;
        return await Act(() => new ProductionFlow(db).RequestQc(CurrentUserId, assignmentId, bags, note, hasShiftIncident, exceptionReason),
            "Đã gửi yêu cầu kiểm tra chất lượng cho nhân viên QC.", "receipts", 2, targetDate, assignment?.Shift, failureStep: 1);
    }
    public Task<IActionResult> OnPostRequestReceiptAsync(int requestId, string? note) {
        var check = RequireRole(RoleConstants.Staff); if (check != null) return Task.FromResult(check);
        return Act(() => new ProductionFlow(db).RequestReceipt(CurrentUserId, requestId, note), "Đã gửi yêu cầu nhập thành phẩm cho Thủ kho.", "receipts", 4);
    }
    public async Task<IActionResult> OnPostRecheckQcAsync(int requestId) {
        var check = RequireRole(RoleConstants.Staff); if (check != null) return check;
        var request = await db.ProductionQualityRequests.AsNoTracking()
            .Where(q => q.RequestId == requestId && q.Inspection.RequestedBy == CurrentUserId)
            .Select(q => new { q.AssignmentId }).SingleOrDefaultAsync();
        if (request == null) { ErrorMessage = "Không tìm thấy yêu cầu QC của bạn."; return RedirectToPage(new { tab = "receipts", step = 4 }); }
        return await Act(() => new ProductionFlow(db).RequestQc(CurrentUserId, request.AssignmentId, null, null, recheckRequestId: requestId),
            "Đã gửi lại lô cho QC kiểm tra.", "receipts", 4);
    }
    public Task<IActionResult> OnPostEditQcAsync(int requestId, int bags, string? note) {
        var check = RequireRole(RoleConstants.Staff); if (check != null) return Task.FromResult(check);
        return Act(() => new ProductionFlow(db).EditPendingQc(CurrentUserId, requestId, bags, note), "Đã cập nhật yêu cầu QC.", "receipts", 4);
    }
    public Task<IActionResult> OnPostDeleteQcAsync(int requestId) {
        var check = RequireRole(RoleConstants.Staff); if (check != null) return Task.FromResult(check);
        return Act(() => new ProductionFlow(db).DeletePendingQc(CurrentUserId, requestId), "Đã xóa yêu cầu QC.", "receipts", 4);
    }
    public Task<IActionResult> OnPostReceiveAsync(int receiptId, decimal actualQuantity, string? storageGrade, string? note) {
        var check = RequireRole(RoleConstants.WarehouseStaff); if (check != null) return Task.FromResult(check);
        return Act(() => new ProductionFlow(db).ReceiveGoods(CurrentUserId, receiptId, actualQuantity, storageGrade, note),
            "Đã nhập kho thành phẩm và gửi thông báo cho Manager.", "receipts");
    }
    public Task<IActionResult> OnPostRejectAsync(int receiptId, string? reason) {
        var check = RequireRole(RoleConstants.WarehouseStaff); if (check != null) return Task.FromResult(check);
        return Act(() => new ProductionFlow(db).RejectReceipt(CurrentUserId, receiptId, reason), "Đã trả yêu cầu nhập kho kèm lý do cho Staff.", "receipts");
    }
}
