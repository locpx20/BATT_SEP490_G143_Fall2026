using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.ViewComponents;

public sealed record NotificationBellModel(int UnreadCount, List<AppNotification> Items);

public sealed class NotificationBellViewComponent(ProductionManagementDbContext db) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var userId = HttpContext.Session.GetInt32(SessionKeys.UserId) ?? 0;
        if (userId <= 0)
            return Content(string.Empty);

        var ct = HttpContext.RequestAborted;
        var unreadCount = await db.AppNotifications.AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, ct);

        var items = await db.AppNotifications.AsNoTracking()
            .Where(n => n.UserId == userId && !n.IsRead)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.NotificationId)
            .Take(20)
            .ToListAsync(ct);

        return View("~/Pages/Shared/_NotificationBell.cshtml", new NotificationBellModel(unreadCount, items));
    }
}

