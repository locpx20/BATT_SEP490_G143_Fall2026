using BATT_PPMS.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Helpers;

public sealed record RoleNavigationCounts(
    int Maintenance = 0,
    int MaterialPurchases = 0,
    int Orders = 0,
    int Deliveries = 0,
    int ExportSlips = 0,
    int PendingAbsences = 0)
{
    public int MaintenanceTotal => Maintenance + MaterialPurchases;
    public int SalesExportTotal => Orders + Deliveries + ExportSlips;
}

public sealed record RoleNavigationModel(string ActivePage, RoleNavigationCounts Counts);

public static class RoleNavigationSummary
{
    public static async Task<RoleNavigationCounts> ReadAsync(
        ProductionManagementDbContext db,
        string roleName,
        int userId,
        CancellationToken ct = default)
    {
        if (roleName == RoleConstants.Manager)
        {
            var maintenance = await db.MaintenanceRequests.CountAsync(
                r => r.Status == null || r.Status == "Pending" || r.Status == "PendingVerification", ct);
            var materialPurchases = await db.MaterialPurchaseRequests.CountAsync(
                p => p.Status == null || p.Status == "Pending", ct);
            var readyOrders = await db.Orders.CountAsync(
                o => o.Status == StatusConstants.Approved
                     && !o.Deliveries.Any(d => d.DeliveryStatus != StatusConstants.Cancelled), ct);
            var returnedDeliveries = await db.Deliveries.CountAsync(
                d => d.DeliveryStatus == "Returned", ct);
            var exportSlips = await db.ExportSlips.CountAsync(
                s => s.Status == ExportSlipStatus.Processing, ct);

            return new RoleNavigationCounts(
                Maintenance: maintenance,
                MaterialPurchases: materialPurchases,
                Deliveries: readyOrders + returnedDeliveries,
                ExportSlips: exportSlips);
        }

        if (roleName == RoleConstants.MaintenanceStaff)
        {
            var maintenance = await db.MaintenanceRequests.CountAsync(
                r => r.AssignedTo == userId && (r.Status == "Assigned" || r.Status == "InProgress"), ct);
            var materialPurchases = await db.MaterialPurchaseRequests.CountAsync(
                p => p.RequestedBy == userId && (p.Status == null || p.Status == "Pending"), ct);

            return new RoleNavigationCounts(
                Maintenance: maintenance,
                MaterialPurchases: materialPurchases);
        }

        if (roleName == RoleConstants.Owner)
        {
            var orders = await db.Orders.CountAsync(
                o => o.Status == StatusConstants.Pending, ct);
            var pendingAbsences = 0;
            try
            {
                pendingAbsences = await db.ShiftWorkerAbsences.CountAsync(
                    absence => absence.Status == "Pending", ct);
            }
            catch (SqlException ex) when (ex.Number is 207 or 208) { }

            return new RoleNavigationCounts(Orders: orders, PendingAbsences: pendingAbsences);
        }

        return new RoleNavigationCounts();
    }
}
