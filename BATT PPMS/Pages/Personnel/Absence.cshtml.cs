using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using BATT_PPMS.Services;
using BATT_PPMS.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Globalization;

namespace BATT_PPMS.Pages.Personnel;

public class AbsenceModel(AppDbContext context) : BasePageModel
{
    private readonly AppDbContext _context = context;
    private static readonly string[] ReportRoles =
    [
        RoleConstants.Staff,
        RoleConstants.WarehouseStaff,
        RoleConstants.QCStaff,
        RoleConstants.MaintenanceStaff,
        RoleConstants.PurchasingStaff,
        RoleConstants.Manager
    ];
    private static readonly string[] SingleSubmissionRoles =
    [
        RoleConstants.WarehouseStaff,
        RoleConstants.QCStaff,
        RoleConstants.MaintenanceStaff,
        RoleConstants.PurchasingStaff
    ];

    [TempData] public string? SuccessMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }
    [BindProperty] public DateOnly ShiftDate { get; set; }
    [BindProperty] public string Shift { get; set; } = "Ca 1";
    [BindProperty] public DateTime? StoppedAt { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string WorkerName => CurrentFullName;
    public bool CanSubmitForSelectedShift => IndexModel.ProductionShifts.Contains(Shift)
        && ProductionFlow.ShiftEnd(ShiftDate, Shift) is DateTime end
        && ProductionFlow.Now < end;
    private string ReviewerTitle => IsManager ? "giám đốc" : "quản lý";
    private string PendingReviewInstruction => $"Yêu cầu sẽ được gửi đến {ReviewerTitle} để duyệt.";
    public string? CurrentRequestStatusText { get; private set; }
    public string? CurrentRequestStatus { get; private set; }
    public string? CurrentRequestRejectionReason { get; private set; }
    public bool HasSubmittedCurrentRequest { get; private set; }
    public bool HasCancellableCurrentRequest => CurrentRequestStatus is "Pending" or "Approved";
    public string RoleLabel => CurrentRoleName switch
    {
        RoleConstants.Staff => "Nhân viên sản xuất",
        RoleConstants.WarehouseStaff => "Thủ kho",
        RoleConstants.QCStaff => "Nhân viên QC",
        RoleConstants.MaintenanceStaff => "Nhân viên bảo trì",
        RoleConstants.PurchasingStaff => "Nhân viên thu mua",
        RoleConstants.Manager => "Quản lý vận hành",
        _ => CurrentRoleName
    };

    public string ShiftStartValue => ShiftDate.ToDateTime(StartTime(Shift)).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
    public string ShiftEndValue => ProductionFlow.ShiftEnd(ShiftDate, Shift)?.AddMinutes(-1)
        .ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) ?? "";

    public Task<IActionResult> OnGetAsync(DateOnly? day, string? shift)
    {
        var check = RequireRole(ReportRoles);
        if (check != null) return Task.FromResult(check);
        var today = DateOnly.FromDateTime(ProductionFlow.Now);
        ShiftDate = day is { Year: >= 2000 and <= 2100 } requested ? requested : today;
        Shift = shift is not null && IndexModel.ProductionShifts.Contains(shift) ? shift : "Ca 1";
        StoppedAt = ShiftDate.ToDateTime(StartTime(Shift));
        return LoadCurrentRequestAsync();
    }

    public async Task<IActionResult> OnGetStatusAsync(DateOnly? day, string? shift)
    {
        var check = RequireRole(ReportRoles);
        if (check != null) return check;
        if (day is not { Year: >= 2000 and <= 2100 } requested || shift == null
            || !IndexModel.ProductionShifts.Contains(shift)) return BadRequest();
        try
        {
            var request = await _context.ShiftWorkerAbsences.AsNoTracking().SingleOrDefaultAsync(item =>
                item.WorkerId == CurrentUserId && item.ShiftDate == requested && item.Shift == shift);
            var shiftEnd = ProductionFlow.ShiftEnd(requested, shift);
            var shiftOpen = shiftEnd.HasValue && ProductionFlow.Now < shiftEnd.Value;
            return new JsonResult(new
            {
                found = request != null,
                locked = request != null && (request.Status is "Pending" or "Approved"
                    || IsSingleSubmissionRole() && request.Status == "Rejected"),
                canSubmit = shiftOpen,
                canCancel = request is { Status: "Pending" or "Approved" },
                statusText = request == null
                    ? shiftOpen ? PendingReviewInstruction : "Ca làm việc đã kết thúc, không thể gửi báo nghỉ."
                    : StatusText(request.Status),
                status = request?.Status,
                rejectionReason = request?.RejectionReason
            });
        }
        catch (SqlException ex) when (ex.Number is 207 or 208)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<IActionResult> LoadCurrentRequestAsync()
    {
        try
        {
            var request = await _context.ShiftWorkerAbsences.AsNoTracking().SingleOrDefaultAsync(item =>
                item.WorkerId == CurrentUserId && item.ShiftDate == ShiftDate && item.Shift == Shift);
            CurrentRequestStatusText = request == null
                ? CanSubmitForSelectedShift ? PendingReviewInstruction
                    : "Ca làm việc đã kết thúc, không thể gửi báo nghỉ."
                : StatusText(request.Status);
            if (request != null)
            {
                CurrentRequestStatus = request.Status;
                CurrentRequestRejectionReason = request.RejectionReason;
                HasSubmittedCurrentRequest = request.Status is "Pending" or "Approved"
                    || IsSingleSubmissionRole() && request.Status == "Rejected";
            }
        }
        catch (SqlException ex) when (ex.Number is 207 or 208)
        {
            ErrorMessage = "Cần cập nhật cơ sở dữ liệu bằng Add_StaffAbsenceApproval.sql trước khi báo nghỉ.";
        }
        return Page();
    }

    private bool IsSingleSubmissionRole() => SingleSubmissionRoles.Contains(CurrentRoleName, StringComparer.OrdinalIgnoreCase);

    private string StatusText(string status) => status switch
    {
        "Pending" => $"Yêu cầu báo nghỉ của ca này đang chờ {ReviewerTitle} duyệt.",
        "Approved" => "Yêu cầu báo nghỉ của ca này đã được duyệt.",
        "Rejected" => "Yêu cầu báo nghỉ của ca này đã bị từ chối.",
        "Cancelled" => "Yêu cầu báo nghỉ của ca này đã được hủy.",
        _ => "Đã gửi yêu cầu báo nghỉ"
    };

    public async Task<IActionResult> OnPostSubmitAsync()
    {
        var check = RequireRole(ReportRoles);
        if (check != null) return check;

        var today = DateOnly.FromDateTime(ProductionFlow.Now);
        var error = "Không thể gửi yêu cầu báo nghỉ.";
        try
        {
            if (!ModelState.IsValid || ShiftDate.Year is < 2000 or > 2100
                || !IndexModel.ProductionShifts.Contains(Shift))
                throw new ProductionFlowException("Vui lòng chọn ngày và ca làm việc hợp lệ.");
            if (ShiftDate < today && !(Shift == "Ca 3" && ShiftDate == today.AddDays(-1)
                && ProductionFlow.Now < ProductionFlow.ShiftEnd(ShiftDate, Shift)))
                throw new ProductionFlowException("Chỉ gửi báo nghỉ cho ca hôm nay hoặc ca 3 đang diễn ra.");

            var start = ShiftDate.ToDateTime(StartTime(Shift));
            var end = ProductionFlow.ShiftEnd(ShiftDate, Shift);
            if (end is null || ProductionFlow.Now >= end.Value)
                throw new ProductionFlowException("Ca làm việc đã kết thúc, không thể gửi báo nghỉ.");
            var note = InputValidator.Clean(Reason);
            if (string.IsNullOrWhiteSpace(note) || note.Length > 1000)
                throw new ProductionFlowException("Nhập lý do báo nghỉ, tối đa 1.000 ký tự.");
            if (StoppedAt is not { } stoppedAt || end is null || stoppedAt < start || stoppedAt >= end)
                throw new ProductionFlowException("Thời điểm dừng phải nằm trong giờ làm của ca đã chọn.");
            if (!await _context.Users.AnyAsync(user => user.UserId == CurrentUserId
                && user.Status == StatusConstants.Active && ReportRoles.Contains(user.Role.RoleName)))
                return RedirectToPage("/Auth/AccessDenied");

            await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var existing = await _context.ShiftWorkerAbsences.SingleOrDefaultAsync(request =>
                request.WorkerId == CurrentUserId && request.ShiftDate == ShiftDate && request.Shift == Shift);
            if (existing != null && existing.Status != "Cancelled" && IsSingleSubmissionRole())
                throw new ProductionFlowException("Bạn đã gửi báo nghỉ cho ca này, không thể gửi thêm lần nữa.");
            if (existing is { Status: not ("Rejected" or "Cancelled") })
                    throw new ProductionFlowException(existing.Status == "Pending"
                    ? $"Yêu cầu báo nghỉ này đang chờ {ReviewerTitle} duyệt."
                    : "Yêu cầu báo nghỉ của ca này đã được duyệt.");
            if (existing is null)
            {
                existing = new ShiftWorkerAbsence
                {
                    WorkerId = CurrentUserId,
                    ShiftDate = ShiftDate,
                    Shift = Shift,
                    RecordedBy = CurrentUserId
                };
                _context.ShiftWorkerAbsences.Add(existing);
            }
            existing.StoppedAt = stoppedAt;
            existing.Reason = note;
            existing.ReplacementId = null;
            existing.RecordedBy = CurrentUserId;
            existing.RecordedAt = ProductionFlow.Now;
            existing.Status = "Pending";
            existing.ReviewedBy = null;
            existing.ReviewedAt = null;
            existing.RejectionReason = null;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            SuccessMessage = $"Đã gửi báo nghỉ, đang chờ {ReviewerTitle} duyệt.";
            return RedirectAfterPost();
        }
        catch (ProductionFlowException ex) { error = ex.Message; }
        catch (SqlException ex) when (ex.Number is 207 or 208)
        { error = "Cần cập nhật cơ sở dữ liệu bằng Add_StaffAbsenceApproval.sql trước khi báo nghỉ."; }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        { error = "Yêu cầu báo nghỉ này đã được gửi."; }

        ErrorMessage = error;
        return RedirectToPage(new { day = ShiftDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), shift = Shift, returnUrl = ReturnUrl });
    }

    public async Task<IActionResult> OnPostCancelAsync(DateOnly shiftDate, string? shift, string? returnUrl)
    {
        var check = RequireRole(ReportRoles);
        if (check != null) return check;

        var error = "Không thể hủy yêu cầu báo nghỉ.";
        try
        {
            if (shiftDate.Year is < 2000 or > 2100 || shift == null || !IndexModel.ProductionShifts.Contains(shift))
                throw new ProductionFlowException("Ngày hoặc ca báo nghỉ không hợp lệ.");
            if (!await _context.Users.AnyAsync(user => user.UserId == CurrentUserId
                && user.Status == StatusConstants.Active && ReportRoles.Contains(user.Role.RoleName)))
                return RedirectToPage("/Auth/AccessDenied");

            await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var request = await _context.ShiftWorkerAbsences.SingleOrDefaultAsync(item =>
                item.WorkerId == CurrentUserId && item.ShiftDate == shiftDate && item.Shift == shift
                && (item.Status == "Pending" || item.Status == "Approved"));
            if (request == null)
                throw new ProductionFlowException("Chỉ có thể hủy yêu cầu báo nghỉ đang chờ duyệt hoặc đã được duyệt.");

            request.Status = "Cancelled";
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            SuccessMessage = "Đã hủy yêu cầu báo nghỉ.";
            ReturnUrl = returnUrl;
            return RedirectAfterPost(shiftDate, shift);
        }
        catch (ProductionFlowException ex) { error = ex.Message; }
        catch (SqlException ex) when (ex.Number is 207 or 208)
        { error = "Cần cập nhật cơ sở dữ liệu bằng Add_StaffAbsenceApproval.sql trước khi hủy báo nghỉ."; }

        ErrorMessage = error;
        ReturnUrl = returnUrl;
        ShiftDate = shiftDate;
        Shift = shift ?? "Ca 1";
        return RedirectAfterPost(shiftDate, Shift);
    }

    private IActionResult RedirectAfterPost() => RedirectAfterPost(ShiftDate, Shift);

    private IActionResult RedirectAfterPost(DateOnly day, string shift) => !string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
        ? LocalRedirect(ReturnUrl)
        : RedirectToPage(new { day = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), shift });

    private static TimeOnly StartTime(string shift) => shift switch
    {
        "Ca 1" => new TimeOnly(6, 0),
        "Ca 2" => new TimeOnly(14, 0),
        _ => new TimeOnly(22, 0)
    };
}
