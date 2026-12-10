using BATT_PPMS.Data;
using BATT_PPMS.Models;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Helpers;

/// <summary>Thông tin tóm tắt một yêu cầu sửa chữa đang hoạt động của máy.</summary>
public sealed record ActiveRepairInfo(int RequestId, int MachineId, string Status)
{
    public string Code => $"REQ-{RequestId:D4}";
    public string StatusLabel => RepairStatus.Label(Status);
}

/// <summary>
/// Đồng bộ trạng thái máy với yêu cầu sửa chữa:
/// - Yêu cầu có đánh dấu "Máy đã dừng hoạt động" thì máy chuyển sang Down và bị khóa (không ai đổi tay được)
///   cho tới khi yêu cầu kết thúc (hoàn thành / hủy / bị từ chối).
/// - Không có yêu cầu đang mở thì Manager / Owner đổi trạng thái bình thường.
/// - Chặn tạo thêm yêu cầu sửa chữa mới khi máy đã có yêu cầu đang trong quá trình sửa.
/// </summary>
public static class MachineStatusGuard
{
    public const string Active = "Active";
    public const string Warning = "Warning";
    public const string Down = "Down";

    // Các trạng thái yêu cầu còn "mở": máy vẫn bị coi là đang hỏng
    // (PendingVerification không nằm trong danh sách này vì khi thợ báo sửa xong, máy trở lại hoạt động để nghiệm thu)
    private static readonly string[] OpenStatuses =
    {
        RepairStatus.Pending, "Reported",
        RepairStatus.Assigned,
        RepairStatus.InProgress, "In Progress",
        RepairStatus.WaitingMaterial
    };

    // Các trạng thái yêu cầu đang trong quy trình sửa chữa (chưa Hoàn thành / Hủy / Từ chối).
    // Gồm cả PendingVerification vì máy chưa nghiệm thu xong và có thể bị trả lại sửa tiếp.
    private static readonly string[] ActiveRepairStatuses =
    {
        RepairStatus.Pending, "Reported",
        RepairStatus.Assigned,
        RepairStatus.InProgress, "In Progress",
        RepairStatus.WaitingMaterial,
        RepairStatus.PendingVerification
    };

    private static IQueryable<MaintenanceRequest> OpenStoppedRequests(AppDbContext db) =>
        db.MaintenanceRequests.Where(r => r.MachineStopped
                                          && r.Status != null
                                          && OpenStatuses.Contains(r.Status));

    private static IQueryable<MaintenanceRequest> ActiveRepairRequests(AppDbContext db) =>
        db.MaintenanceRequests.Where(r => r.Status == null
                                          || r.Status == ""
                                          || ActiveRepairStatuses.Contains(r.Status));

    /// <summary>
    /// Tìm yêu cầu sửa chữa đang trong quá trình xử lý của một máy (nếu có).
    /// Dùng để chặn tạo trùng hoặc gửi lại yêu cầu khi máy đang sửa.
    /// </summary>
    public static async Task<ActiveRepairInfo?> FindActiveRepairAsync(
        AppDbContext db, int machineId, int? excludeRequestId = null)
    {
        var query = ActiveRepairRequests(db)
            .AsNoTracking()
            .Where(r => r.BrokenReport.MachineId == machineId);

        if (excludeRequestId.HasValue)
            query = query.Where(r => r.RequestId != excludeRequestId.Value);

        var active = await query
            .OrderByDescending(r => r.RequestDate)
            .ThenByDescending(r => r.RequestId)
            .Select(r => new { r.RequestId, r.BrokenReport.MachineId, r.Status })
            .FirstOrDefaultAsync();

        return active == null
            ? null
            : new ActiveRepairInfo(active.RequestId, active.MachineId, RepairStatus.Normalize(active.Status));
    }

    /// <summary>Danh sách yêu cầu sửa chữa đang hoạt động theo từng MachineId (dùng hiển thị cảnh báo ở form chọn máy).</summary>
    public static async Task<Dictionary<int, ActiveRepairInfo>> ActiveRepairsByMachineAsync(
        AppDbContext db, int? excludeRequestId = null)
    {
        var query = ActiveRepairRequests(db).AsNoTracking();
        if (excludeRequestId.HasValue)
            query = query.Where(r => r.RequestId != excludeRequestId.Value);

        var rows = await query
            .OrderByDescending(r => r.RequestDate)
            .ThenByDescending(r => r.RequestId)
            .Select(r => new { r.RequestId, r.BrokenReport.MachineId, r.Status })
            .ToListAsync();

        var result = new Dictionary<int, ActiveRepairInfo>();
        foreach (var row in rows)
        {
            if (!result.ContainsKey(row.MachineId))
                result[row.MachineId] = new ActiveRepairInfo(row.RequestId, row.MachineId, RepairStatus.Normalize(row.Status));
        }

        return result;
    }

    /// <summary>Máy đang bị khóa trạng thái vì có báo cáo ngừng hoạt động chưa sửa xong.</summary>
    public static Task<bool> IsLockedAsync(AppDbContext db, int machineId) =>
        OpenStoppedRequests(db).AnyAsync(r => r.BrokenReport.MachineId == machineId);

    /// <summary>Tập id máy đang bị khóa (dùng cho danh sách).</summary>
    public static async Task<HashSet<int>> LockedMachineIdsAsync(AppDbContext db) =>
        (await OpenStoppedRequests(db).Select(r => r.BrokenReport.MachineId).Distinct().ToListAsync()).ToHashSet();

    /// <summary>Đặt máy sang Ngừng hoạt động (gọi khi báo cáo có tick "máy đã dừng").</summary>
    public static void MarkDown(Machine machine) => machine.Status = Down;

    /// <summary>
    /// Mở khóa máy khi một yêu cầu kết thúc: nếu không còn yêu cầu dừng máy nào khác đang mở
    /// và máy đang Down thì trả về Hoạt động. Gọi TRƯỚC SaveChanges.
    /// </summary>
    public static async Task ReleaseAsync(AppDbContext db, int machineId, int excludeRequestId)
    {
        var stillLocked = await OpenStoppedRequests(db)
            .AnyAsync(r => r.BrokenReport.MachineId == machineId && r.RequestId != excludeRequestId);
        if (stillLocked) return;

        var machine = await db.Machines.FindAsync(machineId);
        if (machine != null && machine.Status == Down)
            machine.Status = Active;
    }
}
