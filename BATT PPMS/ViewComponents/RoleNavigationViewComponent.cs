using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;

namespace BATT_PPMS.ViewComponents;

public sealed class RoleNavigationViewComponent(ProductionManagementDbContext db) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string roleName, string activePage)
    {
        var roleFolder = RoleViews.Folder(roleName);
        if (string.IsNullOrEmpty(roleFolder))
            return Content(string.Empty);

        var userId = HttpContext.Session.GetInt32(SessionKeys.UserId) ?? 0;
        var counts = await RoleNavigationSummary.ReadAsync(db, roleName, userId, HttpContext.RequestAborted);
        return View($"~/Pages/Shared/Roles/{roleFolder}/_Navigation.cshtml",
            new RoleNavigationModel(activePage, counts));
    }
}
