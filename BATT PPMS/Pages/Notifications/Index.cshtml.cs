using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Notifications;

public class IndexModel(ProductionManagementDbContext db) : BasePageModel
{
    public IActionResult OnGet() => RedirectToPage("/Dashboard/Index");

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        if (CurrentUserId <= 0)
            return new UnauthorizedResult();

        var unreadCount = await db.AppNotifications.AsNoTracking()
            .CountAsync(n => n.UserId == CurrentUserId && !n.IsRead, ct);

        var items = await db.AppNotifications.AsNoTracking()
            .Where(n => n.UserId == CurrentUserId && !n.IsRead)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.NotificationId)
            .Take(25)
            .Select(n => new
            {
                id = n.NotificationId,
                title = n.Title,
                message = n.Message,
                url = n.Url != null && n.Url.StartsWith("/") ? n.Url : "",
                isRead = n.IsRead,
                time = n.CreatedAt.ToString("HH:mm dd/MM/yyyy")
            })
            .ToListAsync(ct);

        return new JsonResult(new { unreadCount, items });
    }

    public async Task<IActionResult> OnPostMarkReadAsync(int id, CancellationToken ct)
    {
        if (CurrentUserId <= 0)
            return new UnauthorizedResult();

        var item = await db.AppNotifications
            .FirstOrDefaultAsync(n => n.NotificationId == id && n.UserId == CurrentUserId, ct);

        if (item != null && !item.IsRead)
        {
            item.IsRead = true;
            await db.SaveChangesAsync(ct);
        }

        var unreadCount = await db.AppNotifications.AsNoTracking()
            .CountAsync(n => n.UserId == CurrentUserId && !n.IsRead, ct);

        return new JsonResult(new { ok = true, unreadCount });
    }

    public async Task<IActionResult> OnPostMarkAllReadAsync(CancellationToken ct)
    {
        if (CurrentUserId <= 0)
            return new UnauthorizedResult();

        await db.AppNotifications
            .Where(n => n.UserId == CurrentUserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true), ct);

        return new JsonResult(new { ok = true, unreadCount = 0 });
    }
}

