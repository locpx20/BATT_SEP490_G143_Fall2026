using System.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Services;

public sealed class ProductionFlowException(string message) : Exception(message);
public sealed record QcShiftOption(int AssignmentId, DateOnly AssignmentDate, string? Shift, string LotPrefix, string? RecheckLot, int NextSequence,
    decimal ConsumedMaterialKg = 0, decimal ProducedFinishedKg = 0);

/// <summary>Enforces production handoffs and posts stock exactly once, in one transaction.</summary>
public sealed class ProductionFlow(ProductionManagementDbContext db)
{
    public const string ShiftIncidentNotePrefix = "Lý do phát sinh trong ca:";
    public static DateTime Now => DateTime.UtcNow.AddHours(7);
    public static DateTime? ShiftStart(DateOnly date, string? shift) => LotCode.ShiftNumber(shift) switch {
        1 => date.ToDateTime(new TimeOnly(6, 0)),
        2 => date.ToDateTime(new TimeOnly(14, 0)),
        3 => date.ToDateTime(new TimeOnly(22, 0)),
        _ => null
    };
    public static DateTime? ShiftEnd(DateOnly date, string? shift) => LotCode.ShiftNumber(shift) switch {
        1 => date.ToDateTime(new TimeOnly(14, 0)),
        2 => date.ToDateTime(new TimeOnly(22, 0)),
        3 => date.AddDays(1).ToDateTime(new TimeOnly(6, 0)),
        _ => null
    };
    public static string Label(string? status) => status switch {
        "Pending" => "Chờ tiếp nhận", "In Progress" => "Đang kiểm tra", "Completed" => "Đã trả kết quả",
        "Pass" => "Đạt", "Fail" => "Không đạt", "Rejected" => "Bị từ chối", "Issued" => "Đã cấp nguyên liệu",
        "Received" or "AwaitingStaffConfirmation" => "Đã nhập kho",
        "Submitted" => "Chờ Manager duyệt", "Approved" => "Đã duyệt", _ => status ?? "Chưa có" };
    public static string QcStatusLabel(string? status) => status == "Pending" ? "Chờ kiểm tra" : Label(status);

    public IQueryable<ProductionQualityRequest> QualityQuery => db.ProductionQualityRequests
        .Include(x => x.Assignment).ThenInclude(x => x.AssignedByNavigation)
        .Include(x => x.Inspection).ThenInclude(x => x.Batch)
        .Include(x => x.Inspection).ThenInclude(x => x.RequestedByNavigation)
        .Include(x => x.Inspection).ThenInclude(x => x.InspectedByNavigation)
        .Include(x => x.Report).Include(x => x.Receipt);

    private static void Need(bool condition, string message) { if (!condition) throw new ProductionFlowException(message); }
    private static string? Text(string? text, int max, string label, bool required = false) {
        var value = InputValidator.Clean(text);
        Need(!required || !string.IsNullOrWhiteSpace(value), $"Vui lòng nhập {label}.");
        Need(value == null || value.Length <= max, $"{label} tối đa {max} ký tự.");
        return value;
    }
    private async Task Actor(int userId, string role) => Need(await db.Users.AnyAsync(x => x.UserId == userId && x.Status == "Active" && x.Role.RoleName == role), "Tài khoản không có quyền thực hiện thao tác này.");
    private async Task NotifyManagersOfReceipt(DateOnly productionDate, string message) {
        var ids = await db.Users.Where(x => x.Status == "Active" && x.Role.RoleName == RoleConstants.Manager)
            .Select(x => x.UserId).ToListAsync();
        var date = productionDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var id in ids)
            Notifier.Add(db, id, "Đã nhập kho thành phẩm", message, $"/ShiftReports/Index?tab=receipts&ReportDate={date}&StatusFilter=Received");
    }
    private async Task<T> Change<T>(Func<Task<T>> action) {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var result = await action(); await db.SaveChangesAsync(); await tx.CommitAsync(); return result;
    }
    private async Task<PersonnelAssignment> OwnAssignment(int id, int staff) {
        var a = await db.PersonnelAssignments.SingleOrDefaultAsync(x => x.AssignmentId == id && x.StaffId == staff);
        Need(a != null && a.Status != "Cancelled", "Không tìm thấy phân công hợp lệ của bạn.");
        return a!;
    }
    private async Task<HashSet<(DateOnly, string)>> StoppedShifts(int staff, DateOnly[] dates) {
        if (dates.Length == 0) return [];
        try {
            var rows = await db.ShiftWorkerAbsences.AsNoTracking().Where(a => a.WorkerId == staff
                    && dates.Contains(a.ShiftDate)
                    && (a.Status == "Pending" || a.Status == "Approved"))
                .Select(a => new { a.ShiftDate, a.Shift }).ToListAsync();
            return rows.Select(a => (a.ShiftDate, a.Shift)).ToHashSet();
        } catch (SqlException ex) when (ex.Number == 207) {
            var rows = await db.ShiftWorkerAbsences.AsNoTracking().Where(a => a.WorkerId == staff && dates.Contains(a.ShiftDate))
                .Select(a => new { a.ShiftDate, a.Shift }).ToListAsync();
            return rows.Select(a => (a.ShiftDate, a.Shift)).ToHashSet();
        } catch (SqlException ex) when (ex.Number == 208) { return []; }
    }
    public async Task<List<PersonnelAssignment>> AssignedShiftOptions(int staff, int preferredAssignmentId = 0, bool includePast = false)
    {
        var today = DateOnly.FromDateTime(Now);
        var assignments = await db.PersonnelAssignments.AsNoTracking()
            .Where(a => a.StaffId == staff && a.Status != "Cancelled" && (includePast || a.AssignmentDate >= today))
            .OrderBy(a => a.AssignmentDate).ThenBy(a => a.Shift).ThenBy(a => a.AssignmentId)
            .ToListAsync();
        return assignments.GroupBy(a => new { a.AssignmentDate, a.Shift })
            .Select(shift => shift.FirstOrDefault(a => a.AssignmentId == preferredAssignmentId) ?? shift.First())
            .ToList();
    }

    public async Task<List<QcShiftOption>> QcShiftOptions(int staff, bool includePast = false)
    {
        var assignments = (await AssignedShiftOptions(staff, includePast: includePast)).Where(a => LotCode.ShiftNumber(a.Shift).HasValue).ToList();
        var stopped = await StoppedShifts(staff, assignments.Select(a => a.AssignmentDate).Distinct().ToArray());
        assignments = assignments.Where(a => !stopped.Contains((a.AssignmentDate, a.Shift ?? ""))).ToList();
        if (assignments.Count == 0)
            return [];

        var dates = assignments.Select(a => a.AssignmentDate).Distinct().ToArray();
        var materialByShift = await ConsumedMaterialByShiftAsync(dates);
        var batches = await db.FinishedGoodBatches.AsNoTracking().Where(b => dates.Contains(b.ProductionDate))
            .Select(b => new { b.BagNumber, b.Quantity }).ToListAsync();
        var options = new List<QcShiftOption>();
        foreach (var shift in assignments.GroupBy(a => (a.AssignmentDate, LotCode.ShiftNumber(a.Shift))))
        {
            var assignment = shift.First();
            var prefix = LotCode.ShiftPrefix(assignment.AssignmentDate, shift.Key.Item2!.Value);
            var shiftBatches = batches.Where(batch => batch.BagNumber.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var next = shiftBatches.Select(batch => LotCode.Sequence(batch.BagNumber) ?? 0).DefaultIfEmpty(0).Max() + 1;
            options.Add(new QcShiftOption(assignment.AssignmentId, assignment.AssignmentDate, assignment.Shift,
                prefix, null, next, materialByShift.GetValueOrDefault((assignment.AssignmentDate, assignment.Shift)),
                shiftBatches.Sum(batch => batch.Quantity)));
        }
        return options;
    }

    private async Task<Dictionary<(DateOnly Date, string? Shift), decimal>> ConsumedMaterialByShiftAsync(DateOnly[] dates)
    {
        if (dates.Length == 0) return [];
        var reports = await db.EndOfShiftReports.AsNoTracking()
            .Where(report => dates.Contains(report.ShiftDate) && report.Assignment.Shift != null)
            .Select(report => new { report.ReportId, report.ShiftDate, report.Assignment.Shift, report.Assignment.TaskDescription })
            .ToListAsync();
        var chippingReports = reports.Where(report => ProductionAssignmentTasks.IsChipping(report.TaskDescription)).ToList();
        var reportIds = chippingReports.Select(report => report.ReportId).ToArray();
        if (reportIds.Length == 0) return [];
        var quantities = await db.ShiftMaterialUsages.AsNoTracking().Where(usage => reportIds.Contains(usage.ReportId))
            .GroupBy(usage => usage.ReportId)
            .Select(group => new { ReportId = group.Key, QuantityKg = group.Sum(usage => usage.Quantity) })
            .ToListAsync();
        var quantityByReport = quantities.ToDictionary(item => item.ReportId, item => item.QuantityKg);
        return chippingReports.GroupBy(report => (report.ShiftDate, report.Shift))
            .ToDictionary(group => group.Key,
                group => group.Sum(report => quantityByReport.GetValueOrDefault(report.ReportId)));
    }

    public async Task<(bool HasChipperAssignment, bool HasNotStartedChipperShift, List<PersonnelAssignment> AvailableShifts)> ConsumptionShiftOptions(
        int staff, DateOnly date, string? shift = null)
    {
        var assignments = await db.PersonnelAssignments.AsNoTracking()
            .Where(a => a.StaffId == staff && a.Status != "Cancelled" && a.AssignmentDate == date
                && (shift == null || a.Shift == shift))
            .OrderBy(a => a.AssignmentDate).ThenBy(a => a.Shift).ThenBy(a => a.AssignmentId)
            .Select(a => new
            {
                Assignment = a,
                HasReport = db.MaterialUsageReviews.Any(review => review.Report.ShiftDate == a.AssignmentDate
                    && review.Report.Assignment.Shift == a.Shift)
            })
            .ToListAsync();
        var stopped = await StoppedShifts(staff, [date]);
        var chipperAssignments = assignments.Where(a => ProductionAssignmentTasks.IsChipping(a.Assignment.TaskDescription)
            && !stopped.Contains((a.Assignment.AssignmentDate, a.Assignment.Shift ?? ""))).ToList();
        var notStartedShifts = chipperAssignments.Where(a => !a.HasReport
            && ShiftStart(a.Assignment.AssignmentDate, a.Assignment.Shift) is DateTime start && Now < start).ToList();
        var availableShifts = chipperAssignments.Where(a => !a.HasReport
                && ShiftStart(a.Assignment.AssignmentDate, a.Assignment.Shift) is DateTime start && Now >= start)
            .Select(a => a.Assignment)
            .GroupBy(a => new { a.AssignmentDate, a.Shift }).Select(shift => shift.First()).ToList();
        return (chipperAssignments.Count > 0, notStartedShifts.Count > 0, availableShifts);
    }

    public async Task<HashSet<(DateOnly Date, string? Shift)>> ChippingShiftsAsync(int staff, DateOnly[] dates)
    {
        if (dates.Length == 0) return [];

        var assignments = await db.PersonnelAssignments.AsNoTracking()
            .Where(a => a.StaffId == staff && a.Status != "Cancelled" && dates.Contains(a.AssignmentDate))
            .Select(a => new { a.AssignmentDate, a.Shift, a.TaskDescription }).ToListAsync();
        return assignments.Where(a => ProductionAssignmentTasks.IsChipping(a.TaskDescription))
            .Select(a => (a.AssignmentDate, a.Shift)).ToHashSet();
    }

    public Task<int> RequestQc(int staff, int assignmentId, int? bags, string? note,
        bool hasShiftIncident = false, string? exceptionReason = null, int? recheckRequestId = null) => Change(async () => {
        await Actor(staff, RoleConstants.Staff); var a = await OwnAssignment(assignmentId, staff);
        Need(ShiftStart(a.AssignmentDate, a.Shift) is DateTime shiftStart && Now >= shiftStart,
            "Chưa đến giờ bắt đầu ca. Bạn chỉ có thể gửi yêu cầu QC khi ca đã bắt đầu.");
        Need(!(await StoppedShifts(staff, [a.AssignmentDate])).Contains((a.AssignmentDate, a.Shift ?? "")),
            "Bạn đã được ghi nhận không thể tiếp tục làm việc trong ca này.");
        var shift = LotCode.ShiftNumber(a.Shift);
        Need(shift.HasValue, "Phân công chưa có ca hợp lệ để cấp mã lô.");
        var prefix = LotCode.ShiftPrefix(a.AssignmentDate, shift!.Value);
        var lockName = FormattableString.Invariant($"FinishedGoodsLot:{a.AssignmentDate:yyyy-MM-dd}");
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @lockResult int;
                EXEC @lockResult = sp_getapplock
                    @Resource = {lockName}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
                IF @lockResult < 0 THROW 51021, 'Unable to allocate a finished goods lot number.', 1;
                """);
        }
        catch (SqlException ex) when (ex.Number is 51021 or 1205)
        {
            throw new ProductionFlowException("Ca này đang được cấp mã lô. Vui lòng thử gửi lại.");
        }

        var consumedMaterialKg = (await ConsumedMaterialByShiftAsync([a.AssignmentDate]))
            .GetValueOrDefault((a.AssignmentDate, a.Shift));
        Need(consumedMaterialKg > 0,
            "Ca này chưa có phiếu nguyên liệu tiêu thụ từ Máy băm. Hãy gửi phiếu tiêu thụ trước khi gửi QC.");
        var producedFinishedKg = await db.FinishedGoodBatches.AsNoTracking()
            .Where(batch => batch.BagNumber.StartsWith(prefix))
            .SumAsync(batch => (decimal?)batch.Quantity) ?? 0m;

        var text = Text(note, 5000, "ghi chú");
        FinishedGoodBatch batch;
        string? incidentNote;
        if (recheckRequestId.HasValue)
        {
            var old = await db.ProductionQualityRequests.Include(q => q.Inspection).ThenInclude(i => i.Batch)
                .Include(q => q.Assignment).SingleOrDefaultAsync(q => q.RequestId == recheckRequestId.Value);
            Need(old != null && old.Inspection.RequestedBy == staff && old.Assignment.AssignmentDate == a.AssignmentDate
                && LotCode.ShiftNumber(old.Assignment.Shift) == shift && old.Inspection.Status == "Completed"
                && old.Inspection.Result == "Fail", "Không thể yêu cầu kiểm tra lại lô này.");
            batch = old!.Inspection.Batch;
            Need(producedFinishedKg <= consumedMaterialKg,
                $"Tổng thành phẩm trong ca ({producedFinishedKg:N2} kg) đang vượt nguyên liệu tiêu thụ ({consumedMaterialKg:N2} kg).");
            Need(batch.Status == "QC Failed", "Lô thành phẩm không còn ở trạng thái cần kiểm tra lại.");
            batch.Status = "Pending QC";
            var firstLine = old.Inspection.Note?.Split('\n', 2)[0];
            incidentNote = IsShiftIncidentNote(firstLine) ? firstLine : null;
        }
        else
        {
            Need(bags is >= 1 and <= FinishedGoodsQuantity.MaxBags, "Số bao thành phẩm phải là số nguyên dương trong giới hạn cho phép.");
            var finishedKg = (decimal)bags!.Value * FinishedGoodsQuantity.KilogramsPerBag;
            Need(producedFinishedKg + finishedKg <= consumedMaterialKg,
                $"Tổng thành phẩm sau khi thêm lô sẽ là {(producedFinishedKg + finishedKg):N2} kg, vượt nguyên liệu tiêu thụ trong ca ({consumedMaterialKg:N2} kg).");
            var codes = await db.FinishedGoodBatches.Where(b => b.BagNumber.StartsWith(prefix))
                .Select(b => b.BagNumber).ToListAsync();
            var hasRequest = codes.Count == 0 && await db.ProductionQualityRequests.AnyAsync(q =>
                q.Assignment.AssignmentDate == a.AssignmentDate && q.Assignment.Shift == a.Shift);
            if (codes.Count > 0 || hasRequest)
                Need(ShiftEnd(a.AssignmentDate, a.Shift) is DateTime end && Now < end,
                    "Ca làm việc đã kết thúc, không thể tạo thêm lô.");
            var sequence = codes.Select(code => LotCode.Sequence(code) ?? 0).DefaultIfEmpty(0).Max() + 1;
            var reason = Text(hasShiftIncident ? exceptionReason : null, 1000, "lý do phát sinh trong ca", hasShiftIncident);
            incidentNote = reason == null ? null : $"{ShiftIncidentNotePrefix} {reason.ReplaceLineEndings(" ")}";
            batch = new FinishedGoodBatch
            {
                BagNumber = LotCode.Create(prefix, sequence, bags!.Value),
                ProductionDate = a.AssignmentDate,
                Quantity = (decimal)bags.Value * FinishedGoodsQuantity.KilogramsPerBag,
                CreatedBy = staff,
                Status = "Pending QC"
            };
        }
        if (incidentNote != null)
            text = text == null ? incidentNote : $"{incidentNote}\n{text}";
        var inspection = new Qcinspection { InspectionCode = $"QC-{Guid.NewGuid():N}", Batch = batch, RequestedBy = staff, RequestDate = Now, Status = "Pending", Note = text };
        var request = new ProductionQualityRequest { Assignment = a, Inspection = inspection, CreatedAt = Now };
        db.ProductionQualityRequests.Add(request); await db.SaveChangesAsync();
        return request.RequestId;
    });
    public static bool IsShiftIncidentNote(string? note) =>
        note?.StartsWith(ShiftIncidentNotePrefix, StringComparison.Ordinal) == true
        || note?.StartsWith("Lý do tách lô:", StringComparison.Ordinal) == true;
    private async Task<ProductionQualityRequest> PendingQcForChange(int staff, int requestId)
    {
        await Actor(staff, RoleConstants.Staff);
        var lockName = FormattableString.Invariant($"ProductionQcResult:{requestId}");
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @lockResult int;
                EXEC @lockResult = sp_getapplock @Resource = {lockName}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
                IF @lockResult < 0 THROW 51022, 'Unable to lock the QC request.', 1;
                """);
        }
        catch (SqlException ex) when (ex.Number is 51022 or 1205)
        {
            throw new ProductionFlowException("Yêu cầu đang được xử lý. Kiểm tra trạng thái trước khi thử lại.");
        }
        var request = await db.ProductionQualityRequests.Include(q => q.Inspection).ThenInclude(i => i.Batch)
            .Include(q => q.Receipt).SingleOrDefaultAsync(q => q.RequestId == requestId);
        Need(request != null && request.Inspection.RequestedBy == staff && request.Inspection.Status == "Pending" && request.Inspection.InspectedBy == null && request.Receipt == null,
            "Chỉ được sửa hoặc xóa yêu cầu của bạn đang chờ QC kiểm tra.");
        return request!;
    }
    public Task<int> EditPendingQc(int staff, int requestId, int bags, string? note) => Change(async () => {
        var request = await PendingQcForChange(staff, requestId);
        Need(bags >= 1 && bags <= FinishedGoodsQuantity.MaxBags, "Vui lòng nhập số bao hợp lệ.");
        var batch = request.Inspection.Batch;
        var parts = batch.BagNumber.Split('-');
        Need(LotCode.BagCount(batch.BagNumber).HasValue && parts.Length == 5, "Lô cũ không hỗ trợ thay đổi số bao.");
        Need(!await db.Qcinspections.AnyAsync(i => i.BatchId == batch.BatchId && i.InspectionId != request.InspectionId),
            "Lô đã có kết quả kiểm tra trước đó nên không thể thay đổi yêu cầu QC.");
        var updatedLot = string.Join('-', parts.Take(4)) + "-" + bags.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Need(!await db.FinishedGoodBatches.AnyAsync(b => b.BatchId != batch.BatchId && b.BagNumber == updatedLot), "Mã lô đã tồn tại.");
        var oldFirstLine = request.Inspection.Note?.Split('\n', 2)[0];
        var incident = IsShiftIncidentNote(oldFirstLine) ? oldFirstLine : null;
        var text = Text(note, 2000, "ghi chú");
        if (incident != null && text?.StartsWith(incident, StringComparison.Ordinal) == true)
            text = text[incident.Length..].TrimStart('\r', '\n');
        request.Inspection.Note = string.Join("\n", new[] { incident, text }.Where(s => !string.IsNullOrWhiteSpace(s)));
        batch.BagNumber = updatedLot;
        batch.Quantity = (decimal)bags * FinishedGoodsQuantity.KilogramsPerBag;
        return requestId;
    });
    public Task<int> DeletePendingQc(int staff, int requestId) => Change(async () => {
        var request = await PendingQcForChange(staff, requestId);
        var inspection = request.Inspection;
        var batch = inspection.Batch;
        Need(!await db.OrderDetails.AnyAsync(detail => detail.BatchId == batch.BatchId), "Lô đã liên kết đơn hàng và không thể xóa.");
        var hasOtherInspections = await db.Qcinspections.AnyAsync(i => i.BatchId == batch.BatchId && i.InspectionId != inspection.InspectionId);
        db.ProductionQualityRequests.Remove(request);
        db.Qcinspections.Remove(inspection);
        if (!hasOtherInspections) db.FinishedGoodBatches.Remove(batch);
        else batch.Status = "QC Failed";
        return requestId;
    });
    public Task<int> FinishQc(int qc, QcResultInput input, IReadOnlyList<byte[]> images) => Change(async () => {
        await Actor(qc, RoleConstants.QCStaff);
        Need(input.Grade is "A" or "B", "Vui lòng chọn hàng loại A hoặc hàng loại B.");
        Need(input.HasImpurities.HasValue, "Vui lòng chọn có hoặc không có tạp chất.");
        Need(input.PelletLengthCm is > 0 and <= 5000m && decimal.Round(input.PelletLengthCm.Value, 2) == input.PelletLengthCm,
            "Độ dài viên phải lớn hơn 0, không quá 5.000 cm và có tối đa 2 chữ số thập phân.");
        Need(input.Compaction is "Cao" or "Thấp", "Vui lòng chọn độ nén cao hoặc thấp.");
        Need(input.AshPercent is >= 0 and <= 100 && decimal.Round(input.AshPercent.Value, 2) == input.AshPercent,
            "Độ tro phải từ 0 đến 100% và có tối đa 2 chữ số thập phân.");
        var text = Text(input.Note, 5000, "kết luận kiểm tra", true);
        var pelletColor = Text(input.PelletColor, 100, "màu sắc viên", true)!;
        Need(System.Text.RegularExpressions.Regex.IsMatch(pelletColor, @"^[\p{L}\p{M}\s]+$"), "Màu sắc viên chỉ được nhập chữ và khoảng trắng.");
        var details = new ProductionQcResult
        {
            RequestId = input.RequestId,
            PelletColor = pelletColor,
            PelletDescription = Text(input.PelletDescription, 1000, "mô tả viên", true)!,
            PelletLengthMm = input.PelletLengthCm!.Value * 10m,
            Compaction = Text(input.Compaction, 100, "độ nén", true)!,
            AshPercent = input.AshPercent!.Value,
            HasImpurities = input.HasImpurities!.Value,
            Grade = input.Grade!
        };

        var evidence = QcEvidence.Pack(images);
        var lockName = FormattableString.Invariant($"ProductionQcResult:{input.RequestId}");
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @lockResult int;
                EXEC @lockResult = sp_getapplock
                    @Resource = {lockName}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
                IF @lockResult < 0 THROW 51022, 'Unable to lock the QC request.', 1;
                """);
        }
        catch (SqlException ex) when (ex.Number is 51022 or 1205)
        {
            throw new ProductionFlowException("Yêu cầu đang được xử lý. Kiểm tra trạng thái trước khi gửi lại.");
        }

        var request = await db.ProductionQualityRequests.Include(q => q.Inspection).ThenInclude(i => i.Batch)
            .SingleOrDefaultAsync(q => q.RequestId == input.RequestId);
        Need(request != null, "Không tìm thấy yêu cầu kiểm tra.");
        var inspection = request!.Inspection;
        Need(inspection.Status == "Pending" || (inspection.Status == "In Progress" && inspection.InspectedBy == qc),
            "Yêu cầu đã có kết quả hoặc đang do nhân viên QC khác phụ trách.");
        request.ResultImageType = evidence.Type;
        request.ResultImage = evidence.Data;
        db.ProductionQcResults.Add(details);
        // Phiếu QC dùng phân loại A/B làm kết luận duy nhất; cả hai loại đều được chuyển tiếp nhập kho.
        inspection.Result = "Pass";
        inspection.Note = string.Join("\n", new[] { inspection.Note, $"Kết luận QC: {text}" }.Where(x => !string.IsNullOrWhiteSpace(x)));
        inspection.InspectDate = Now;
        inspection.InspectedBy = qc;
        inspection.Status = "Completed";
        inspection.Batch.Status = "Pending Receipt";
        return input.RequestId;
    });
    private async Task SetUsage(EndOfShiftReport report, List<MaterialUsageInput>? input) {
        var rows = (input ?? new()).Where(x => x.Quantity.HasValue && x.Quantity != 0).ToList();
        Need(rows.Count > 0, "Vui lòng nhập nguyên liệu thực tế đã sử dụng trong ca.");
        Need(rows.All(x => x.Quantity > 0 && x.Quantity <= 9999999999.99m && decimal.Round(x.Quantity!.Value, 2) == x.Quantity), "Lượng nguyên liệu phải lớn hơn 0, tối đa 2 chữ số thập phân.");
        Need(rows.Select(x => x.MaterialId).Distinct().Count() == rows.Count, "Không được khai báo trùng nguyên liệu.");
        var ids = rows.Select(x => x.MaterialId).ToList();
        Need(await db.RawMaterials.CountAsync(x => ids.Contains(x.MaterialId)) == rows.Count, "Nguyên liệu không tồn tại.");
        var previous = report.ReportId == 0 ? new List<ShiftMaterialUsage>() : await db.ShiftMaterialUsages.Where(x => x.ReportId == report.ReportId).ToListAsync();
        if (previous.Any(x => x.ExportId != null)) {
            Need(previous.Count == rows.Count && previous.All(x => rows.Any(r => r.MaterialId == x.MaterialId && r.Quantity == x.Quantity)), "Thủ kho đã duyệt và trừ tồn. Chỉ được sửa ghi chú, không được thay đổi tiêu hao.");
            return;
        }
        db.ShiftMaterialUsages.RemoveRange(previous.Where(x => !ids.Contains(x.MaterialId)));
        foreach(var row in rows) {
            var usage = previous.SingleOrDefault(x => x.MaterialId == row.MaterialId);
            if (usage == null) { usage = new() { Report = report, MaterialId = row.MaterialId }; db.ShiftMaterialUsages.Add(usage); }
            usage.Quantity = row.Quantity!.Value;
        }
    }
    public async Task<int> SaveConsumptionKg(int staff, int assignmentId, decimal quantityKg, string? note, int reportId = 0,
        DateOnly? selectedDate = null, string? selectedShift = null) {
        Need(quantityKg > 0 && quantityKg <= 9999999999.99m && decimal.Round(quantityKg,2) == quantityKg, "Khối lượng phải lớn hơn 0 kg và tối đa 2 chữ số thập phân.");
        var materials=await db.RawMaterials.AsNoTracking().Where(x=>x.Unit.Trim().ToLower()=="kg").OrderBy(x=>x.MaterialId).ToListAsync();
        Need(materials.Count>0, "Kho chưa có nguyên liệu theo đơn vị kg.");
        Need(materials.Select(x=>x.MaterialName.Trim().ToUpperInvariant()).Distinct().Count()==1, "Kho có nhiều loại nguyên liệu khác nhau. Cần xác định loại nguyên liệu sản xuất trước khi khai báo.");
        return await SaveConsumption(staff,assignmentId,new(){new(){MaterialId=materials[0].MaterialId,Quantity=quantityKg}},note,reportId,
            selectedDate, selectedShift);
    }
    public Task<int> SaveConsumption(int staff, int assignmentId, List<MaterialUsageInput> materials, string? note, int reportId = 0,
        DateOnly? selectedDate = null, string? selectedShift = null) => Change(async () => {
        await Actor(staff, RoleConstants.Staff); var assignment = await OwnAssignment(assignmentId, staff);
        Need(ShiftStart(assignment.AssignmentDate, assignment.Shift) is DateTime shiftStart && Now >= shiftStart,
            "Chưa đến giờ bắt đầu ca. Bạn chỉ có thể gửi phiếu tiêu thụ khi ca đã bắt đầu.");
        if (reportId == 0) Need(!(await StoppedShifts(staff, [assignment.AssignmentDate])).Contains((assignment.AssignmentDate, assignment.Shift ?? "")),
            "Bạn đã được ghi nhận không thể tiếp tục làm việc trong ca này.");
        var availableKg = await db.RawMaterials.Where(x => x.Unit.Trim().ToLower() == "kg")
            .SumAsync(x => (decimal?)x.CurrentQuantity) ?? 0;
        Need(materials.Sum(x => x.Quantity ?? 0) <= availableKg,
            $"Khối lượng tiêu thụ không được vượt quá tồn kho hiện tại ({availableKg:N2} kg).");
        var canReport = ProductionAssignmentTasks.IsChipping(assignment.TaskDescription);
        if (!canReport && reportId > 0)
        {
            // Older reports may link to another task of the same shift.
            var chippingShifts = await ChippingShiftsAsync(staff, [assignment.AssignmentDate]);
            canReport = chippingShifts.Contains((assignment.AssignmentDate, assignment.Shift));
        }
        Need(canReport, "Bạn cần được phân công Máy băm trong ca này để nhập nguyên liệu tiêu thụ.");
        if (reportId == 0) {
            Need((selectedDate == null || assignment.AssignmentDate == selectedDate)
                && (string.IsNullOrWhiteSpace(selectedShift) || string.Equals(assignment.Shift, selectedShift, StringComparison.OrdinalIgnoreCase)),
                "Bạn không có quyền nhập cho ngày hoặc ca đang chọn.");
        }
        Need(!await db.MaterialUsageReviews.AnyAsync(x => x.ReportId != reportId
            && x.Report.ShiftDate == assignment.AssignmentDate && x.Report.Assignment.Shift == assignment.Shift),
            "Ca này đã có phiếu tiêu hao. Người gửi có thể sửa và gửi lại phiếu hiện có nếu cần.");
        MaterialUsageReview review;
        EndOfShiftReport report;
        if(reportId > 0) {
            review = (await db.MaterialUsageReviews.Include(x => x.Report).SingleOrDefaultAsync(x => x.ReportId == reportId && x.Report.StaffId == staff))!;
            Need(review?.Status is "Pending" or "Rejected", "Chỉ được sửa khai báo của bạn chưa được Thủ kho duyệt.");
            report = review!.Report;
            Need(report.AssignmentId == assignmentId, "Vui lòng giữ nguyên ngày và ca làm việc của phiếu.");
        } else {
            report = new() { StaffId = staff, CreatedAt = Now, ProductionQuantity = 0 };
            review = new() { Report = report }; db.MaterialUsageReviews.Add(review);
        }
        report.Assignment = assignment; report.ShiftDate = assignment.AssignmentDate; report.Note = Text(note, 5000, "ghi chú tiêu hao"); report.Status = "Submitted";
        await SetUsage(report, materials); review.Status = "Pending"; review.ReviewedAt = null; review.ReviewedBy = null;
        await db.SaveChangesAsync();
        var keepers=await db.Users.Where(x=>x.Status=="Active"&&x.Role.RoleName==RoleConstants.WarehouseStaff).Select(x=>x.UserId).ToListAsync();
        foreach(var keeper in keepers)Notifier.Add(db,keeper,reportId>0?"Phiếu tiêu hao đã gửi lại":"Phiếu tiêu hao chờ duyệt",$"TH-{report.ReportId:D4}, ngày {report.ShiftDate:dd/MM/yyyy}, {assignment.Shift}. Staff đã gửi khối lượng thực dùng.","/Warehouse/Consumption?StatusFilter=Pending");
        return report.ReportId;
    });
    public Task<int> ReviewMaterialUsage(int keeper, int reportId, bool approve, string? reason) => Change(async () => {
        await Actor(keeper, RoleConstants.WarehouseStaff);
        var review = await db.MaterialUsageReviews.Include(x => x.Report).ThenInclude(x => x.Assignment).SingleOrDefaultAsync(x => x.ReportId == reportId);
        Need(review?.Status == "Pending", "Khai báo không còn ở trạng thái chờ Thủ kho duyệt.");
        var report = review!.Report;
        var usage = await db.ShiftMaterialUsages.Include(x => x.Material).Where(x => x.ReportId == reportId).OrderBy(x => x.MaterialId).ToListAsync();
        Need(usage.Count > 0, "Báo cáo chưa khai báo nguyên liệu thực dùng. Vui lòng trả lại để nhân viên bổ sung.");
        Need(usage.All(x => x.ExportId == null), "Báo cáo đã được trừ tồn kho.");
        if (!approve) {
            review.RejectionReason = Text(reason, 1000, "lý do từ chối", true);
            review.Status = "Rejected"; review.ReviewedBy = keeper; review.ReviewedAt = Now;
            if(report.StaffId.HasValue) Notifier.Add(db,report.StaffId.Value,"Khai báo tiêu hao cần chỉnh sửa",$"TH-{reportId:D4}: {review.RejectionReason}", $"/Warehouse/Consumption?EditId={reportId}");
            return reportId;
        }
        Need(!await db.MaterialUsageReviews.AnyAsync(x => x.ReportId != reportId && x.Status == "Approved"
            && x.Report.ShiftDate == report.ShiftDate && x.Report.Assignment.Shift == report.Assignment.Shift),
            "Ca này đã có phiếu tiêu hao được duyệt. Không thể trừ tồn lần nữa cho cùng ca.");
        var hasShiftPlan = await db.ShiftProductionPlans.AnyAsync(plan => plan.PlanDate == report.ShiftDate
            && plan.Shift == report.Assignment.Shift && plan.ExpectedMaterialKg > 0);
        Need(hasShiftPlan || await db.DailyMaterialPlans.AnyAsync(plan => plan.PlanDate == report.ShiftDate && plan.ExpectedKg > 0),
            $"Manager chưa nhập nguyên liệu dự kiến cho {report.Assignment.Shift ?? "ca này"} ngày {report.ShiftDate:dd/MM/yyyy}.");
        var singleKindKg=usage.All(x=>x.Material.Unit.Trim().Equals("kg",StringComparison.OrdinalIgnoreCase))
            && usage.Select(x=>x.Material.MaterialName.Trim().ToUpperInvariant()).Distinct().Count()==1;
        if(singleKindKg) {
            var name=usage[0].Material.MaterialName.Trim();
            var kgStock=await db.RawMaterials.Where(x=>x.Unit.Trim().ToLower()=="kg").OrderBy(x=>x.MaterialId).ToListAsync();
            var stock=kgStock.Where(x=>x.MaterialName.Trim().Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
            var remaining=usage.Sum(x=>x.Quantity);
            Need(stock.Sum(x=>x.CurrentQuantity)>=remaining, "Tổng tồn nguyên liệu không đủ để ghi nhận tiêu hao.");
            var usedIds=new HashSet<int>();
            foreach(var material in stock) {
                if(remaining==0) break;
                var amount=Math.Min(remaining,material.CurrentQuantity);
                if(amount<=0) continue;
                var row=usage.SingleOrDefault(x=>x.MaterialId==material.MaterialId);
                if(row==null){row=new(){Report=report,MaterialId=material.MaterialId};db.ShiftMaterialUsages.Add(row);}
                row.Quantity=amount; material.CurrentQuantity-=amount; remaining-=amount; usedIds.Add(material.MaterialId);
                row.Export=new RawMaterialExport{MaterialId=material.MaterialId,Quantity=amount,ExportedBy=keeper,ExportDate=Now,Note=$"Tiêu hao TH-{reportId:D4}, ngày {report.ShiftDate:dd/MM/yyyy}, {report.Assignment.Shift}"};
            }
            db.ShiftMaterialUsages.RemoveRange(usage.Where(x=>!usedIds.Contains(x.MaterialId)));
        } else {
            foreach(var row in usage) {
                Need(row.Material.CurrentQuantity >= row.Quantity, $"Tồn kho {row.Material.MaterialName} không đủ để ghi nhận tiêu hao.");
                row.Material.CurrentQuantity -= row.Quantity;
                row.Export = new RawMaterialExport { MaterialId = row.MaterialId, Quantity = row.Quantity, ExportedBy = keeper, ExportDate = Now, Note = $"Thủ kho duyệt tiêu hao RP-{reportId:D4}, ngày {report.ShiftDate:dd/MM/yyyy}, {report.Assignment.Shift}" };
            }
        }
        review.Status = "Approved"; review.ReviewedBy = keeper; review.ReviewedAt = Now;
        report.Status = "Approved";
        return reportId;
    });
    public Task<int> RequestReceipt(int staff, int requestId, string? note = null) => Change(async () => {
        await Actor(staff, RoleConstants.Staff);
        var q = await QualityQuery.SingleOrDefaultAsync(x => x.RequestId == requestId);
        Need(q?.Inspection.RequestedBy == staff && q.Assignment.StaffId == staff, "Không tìm thấy yêu cầu QC của bạn.");
        Need(ShiftStart(q!.Assignment.AssignmentDate, q.Assignment.Shift) is DateTime shiftStart && Now >= shiftStart,
            "Chưa đến giờ bắt đầu ca. Bạn chỉ có thể gửi yêu cầu nhập kho khi ca đã bắt đầu.");
        Need(q.Inspection.Status == "Completed" && q.Inspection.Result == "Pass", "Chỉ được yêu cầu nhập kho sau khi QC trả kết quả đạt.");
        Need(q.Assignment.Status != "Cancelled", "Phân công đã bị hủy.");
        Need(!await db.FinishedGoodsReceipts.AnyAsync(x => x.QualityRequestId != requestId
            && x.QualityRequest.Inspection.BatchId == q.Inspection.BatchId),
            "Lô thành phẩm này đã có yêu cầu nhập kho.");
        if (q.Receipt != null) {
            Need(q.Receipt.Status == "Rejected", "Yêu cầu nhập kho đã được gửi hoặc xử lý.");
            q.Receipt.RequestNote = Text(note, 2000, "nội dung điều chỉnh", true);
            q.Receipt.Status = "Pending"; q.Receipt.RequestedAt = Now;
        } else db.FinishedGoodsReceipts.Add(new() { QualityRequest = q, RequestedBy = staff, RequestedAt = Now, ExpectedQuantity = q.Inspection.Batch.Quantity, RequestNote = Text(note, 2000, "ghi chú yêu cầu") });
        var grade = await db.ProductionQcResults.Where(result => result.RequestId == requestId)
            .Select(result => result.Grade).SingleOrDefaultAsync();
        var qcSummary = grade is "A" or "B" ? $"QC đạt, loại {grade} · Kho {grade}." : "QC đạt, chưa phân loại A/B.";
        var keepers=await db.Users.Where(x=>x.Status=="Active"&&x.Role.RoleName==RoleConstants.WarehouseStaff).Select(x=>x.UserId).ToListAsync();
        foreach(var keeper in keepers)Notifier.Add(db,keeper,"Yêu cầu nhập thành phẩm chờ duyệt",$"Lô {q.Inspection.Batch.BagNumber}, {q.Inspection.Batch.Quantity:N2} kg. {qcSummary}","/Warehouse/Index?tab=receipts&StatusFilter=Pending");
        return requestId;
    });
    public Task<int> RejectReceipt(int keeper, int receiptId, string? reason) => Change(async () => {
        await Actor(keeper, RoleConstants.WarehouseStaff);
        var text = Text(reason, 1000, "lý do từ chối", true);
        var r = await db.FinishedGoodsReceipts.Include(x => x.QualityRequest).ThenInclude(x => x.Assignment)
            .SingleOrDefaultAsync(x => x.ReceiptId == receiptId);
        Need(r?.Status == "Pending", "Yêu cầu đã được xử lý.");
        r!.Status = "Rejected";
        r.RejectionReason = text;
        r.ReceivedBy = keeper;
        if (r.RequestedBy.HasValue) {
            var date = r.QualityRequest.Assignment.AssignmentDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            Notifier.Add(db, r.RequestedBy.Value, "Yêu cầu nhập kho bị từ chối", $"NK-{receiptId:D4}: {text}",
                $"/Warehouse/Index?tab=receipts&Step=4&StatusFilter=Rejected&ReceiptDate={date}");
        }
        return receiptId;
    });
    public Task<int> ReceiveGoods(int keeper, int receiptId, decimal actual, string? storageGrade, string? note) => Change(async () => {
        await Actor(keeper, RoleConstants.WarehouseStaff);
        Need(actual > 0 && actual <= 9999999999.99m && decimal.Round(actual, 2) == actual, "Khối lượng thực nhập phải lớn hơn 0, tối đa 2 chữ số thập phân.");
        Need(storageGrade is "A" or "B", "Vui lòng chọn Kho A hoặc Kho B.");
        var r = await db.FinishedGoodsReceipts.Include(x => x.QualityRequest).ThenInclude(x => x.Inspection).ThenInclude(x => x.Batch)
            .Include(x => x.QualityRequest).ThenInclude(x => x.Report)
            .Include(x => x.QualityRequest).ThenInclude(x => x.Assignment)
            .SingleOrDefaultAsync(x => x.ReceiptId == receiptId);
        Need(r?.Status == "Pending", "Yêu cầu đã được xử lý; không thể nhập kho lần nữa.");
        Need(r!.QualityRequest.Inspection.Status == "Completed" && r.QualityRequest.Inspection.Result == "Pass", "Lô hàng chưa có kết quả QC đạt.");
        var grade = await db.ProductionQcResults.Where(result => result.RequestId == r.QualityRequestId)
            .Select(result => result.Grade).SingleOrDefaultAsync();
        var destination = $" vào Kho {storageGrade}";
        var stockUrl = $"/Inventory/Index?tab=finished&StockGrade={storageGrade}";
        var assignment = r.QualityRequest.Assignment;
        Need(!await db.FinishedGoodsReceipts.AnyAsync(x => x.ReceiptId != receiptId && x.ReceivedAt != null && x.ActualQuantity > 0
            && x.QualityRequest.Inspection.BatchId == r.QualityRequest.Inspection.BatchId),
            "Lô thành phẩm này đã được nhập kho.");
        var text = Text(note, 2000, "ghi chú đối chiếu", actual != r.ExpectedQuantity);
        r.ActualQuantity = actual; r.StorageGrade = storageGrade; r.DiscrepancyNote = text; r.ReceivedBy = keeper; r.ReceivedAt = Now;
        r.Status = "Received";
        r.QualityRequest.Inspection.Batch.Quantity = actual;
        r.QualityRequest.Inspection.Batch.Status = "In Stock";
        var keepers = await db.Users.Where(u => u.Status == "Active" && u.Role.RoleName == RoleConstants.WarehouseStaff)
            .Select(u => u.UserId).ToListAsync();
        foreach (var id in keepers) Notifier.Add(db,id,"Kho thành phẩm đã cập nhật",
            $"Lô {r.QualityRequest.Inspection.Batch.BagNumber} đã nhập {actual:N2} kg{destination} theo phiếu NK-{receiptId:D4}.",
            stockUrl);
        var summary = $"Phiếu NK-{receiptId:D4} đã nhập kho {actual:N2} kg{destination}.";
        if (actual != r.ExpectedQuantity)
            summary += $" Chênh lệch {actual - r.ExpectedQuantity:N2} kg. {text}";
        await NotifyManagersOfReceipt(assignment.AssignmentDate, summary);
        return receiptId;
    });
}
