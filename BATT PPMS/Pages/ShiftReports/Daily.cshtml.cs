using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace BATT_PPMS.Pages.ShiftReports;

public class DailyModel(ProductionManagementDbContext db) : BasePageModel
{
    [BindProperty(SupportsGet = true)] public DateOnly? ReportDate { get; set; }
    [BindProperty(SupportsGet = true)] public string? ShiftFilter { get; set; }
    public string? DateInput => ReportDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public List<string> Shifts { get; private set; } = [];
    public List<DailyRow> Rows { get; private set; } = [];
    public PageWindow Pagination { get; private set; } = new(0, 1);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var check = RequireRole(RoleConstants.Manager, RoleConstants.Owner);
        if (check != null) return check;

        var materials = db.MaterialUsageReviews.AsNoTracking();
        var quality = db.ProductionQualityRequests.AsNoTracking();
        var shifts = materials.Select(x => new { Date = x.Report.ShiftDate, Shift = x.Report.Assignment.Shift })
            .Union(quality.Select(x => new { Date = x.Assignment.AssignmentDate, Shift = x.Assignment.Shift }));
        if (ReportDate is { } date) shifts = shifts.Where(x => x.Date == date);
        Shifts = await shifts.Where(x => x.Shift != null && x.Shift != "")
            .Select(x => x.Shift!).Distinct().OrderBy(x => x).ToListAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(ShiftFilter) && Shifts.Contains(ShiftFilter))
            shifts = shifts.Where(x => x.Shift == ShiftFilter);
        else ShiftFilter = null;

        Pagination = new PageWindow(await shifts.CountAsync(cancellationToken), PageWindow.ReadRequestedPage(Request.Query));
        var keys = await shifts.OrderByDescending(x => x.Date).ThenBy(x => x.Shift)
            .Skip(Pagination.Offset).Take(Pagination.PageSize).ToListAsync(cancellationToken);
        if (keys.Count == 0) return Page();
        var dates = keys.Select(x => x.Date).Distinct().ToArray();
        var plans = await db.ShiftProductionPlans.AsNoTracking()
            .Where(p => dates.Contains(p.PlanDate) && !p.IsDayOff)
            .ToDictionaryAsync(p => (p.PlanDate, p.Shift), cancellationToken);
        var reports = await materials.Where(r => dates.Contains(r.Report.ShiftDate))
            .Select(r => new MaterialDetail {
                Id = r.ReportId, Date = r.Report.ShiftDate, Shift = r.Report.Assignment.Shift,
                Sender = r.Report.Staff == null ? null : r.Report.Staff.FullName,
                Status = r.Status, Note = r.Report.Note, RejectionReason = r.RejectionReason,
                HasUsage = db.ShiftMaterialUsages.Any(u => u.ReportId == r.ReportId),
                Invalid = db.ShiftMaterialUsages.Any(u => u.ReportId == r.ReportId && (u.ExportId == null || u.Material.Unit.Trim().ToLower() != "kg")),
                Kg = db.ShiftMaterialUsages.Where(u => u.ReportId == r.ReportId).Sum(u => (decimal?)u.Quantity)
            }).ToListAsync(cancellationToken);
        var lots = await quality.Where(q => dates.Contains(q.Assignment.AssignmentDate))
            .Select(q => new LotDetail {
                RequestId = q.RequestId, BatchId = q.Inspection.BatchId,
                Date = q.Assignment.AssignmentDate, Shift = q.Assignment.Shift,
                Lot = q.Inspection.Batch.BagNumber,
                Sender = q.Inspection.RequestedByNavigation == null ? null : q.Inspection.RequestedByNavigation.FullName,
                QcStatus = q.Inspection.Status, QcResult = q.Inspection.Result,
                ReceiptId = q.Receipt == null ? null : (int?)q.Receipt.ReceiptId,
                ReceiptStatus = q.Receipt == null ? null : q.Receipt.Status,
                ReceivedKg = q.Receipt == null ? null : q.Receipt.ActualQuantity,
                RejectionReason = q.Receipt == null ? null : q.Receipt.RejectionReason,
                Note = q.Receipt == null ? null : q.Receipt.RequestNote
            }).ToListAsync(cancellationToken);

        foreach (var key in keys)
        {
            var reportsForShift = reports.Where(r => r.Date == key.Date && r.Shift == key.Shift).OrderBy(r => r.Id).ToList();
            var lotsForShift = lots.Where(l => l.Date == key.Date && l.Shift == key.Shift).OrderBy(l => l.RequestId).ToList();
            ShiftProductionPlan? plan = null;
            if (key.Shift != null) plans.TryGetValue((key.Date, key.Shift), out plan);
            var approved = reportsForShift.Where(r => r.Status == "Approved").ToList();
            var received = lotsForShift.Where(l => l.ReceiptId.HasValue && l.ReceivedKg.HasValue
                && l.ReceiptStatus is "Received" or "AwaitingStaffConfirmation").GroupBy(l => l.ReceiptId).Select(g => g.First()).ToList();
            Rows.Add(new DailyRow {
                Date = key.Date, Shift = key.Shift,
                Senders = reportsForShift.Select(r => r.Sender).Concat(lotsForShift.Select(l => l.Sender))
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).Distinct().ToList(),
                Lots = lotsForShift, Materials = reportsForShift,
                ExpectedMaterialKg = plan?.ExpectedMaterialKg, ExpectedFinishedKg = plan?.ExpectedFinishedKg,
                ActualMaterialKg = approved.Count > 0 && approved.All(r => r.HasUsage && !r.Invalid) ? approved.Sum(r => r.Kg ?? 0) : null,
                ActualFinishedKg = received.Count > 0 ? received.Sum(r => r.ReceivedKg!.Value) : null
            });
        }
        return Page();
    }

    public sealed class DailyRow {
        public DateOnly Date { get; init; }
        public string? Shift { get; init; }
        public List<string> Senders { get; init; } = [];
        public List<MaterialDetail> Materials { get; init; } = [];
        public List<LotDetail> Lots { get; init; } = [];
        public decimal? ExpectedMaterialKg { get; init; }
        public decimal? ActualMaterialKg { get; init; }
        public decimal? ExpectedFinishedKg { get; init; }
        public decimal? ActualFinishedKg { get; init; }
    }
    public sealed class MaterialDetail {
        public int Id { get; init; } public DateOnly Date { get; init; } public string? Shift { get; init; }
        public string? Sender { get; init; } public string Status { get; init; } = "";
        public string? Note { get; init; } public string? RejectionReason { get; init; }
        public bool HasUsage { get; init; } public bool Invalid { get; init; } public decimal? Kg { get; init; }
    }
    public sealed class LotDetail {
        public int RequestId { get; init; } public int BatchId { get; init; } public DateOnly Date { get; init; }
        public string? Shift { get; init; } public string Lot { get; init; } = ""; public string? Sender { get; init; }
        public string? QcStatus { get; init; } public string? QcResult { get; init; }
        public int? ReceiptId { get; init; } public string? ReceiptStatus { get; init; } public decimal? ReceivedKg { get; init; }
        public string? RejectionReason { get; init; } public string? Note { get; init; }
    }
}
