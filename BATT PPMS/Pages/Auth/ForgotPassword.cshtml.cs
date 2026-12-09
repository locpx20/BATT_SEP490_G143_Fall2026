using System.ComponentModel.DataAnnotations;
using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Auth;

public class ForgotPasswordModel(AppDbContext context, TwilioVerifyService verify) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Vui lòng nhập số điện thoại")]
    public string AccountIdentifier { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }

    public IActionResult OnGet()
    {
        ClearResetSession();
        return HttpContext.Session.GetInt32(SessionKeys.UserId) != null
            ? RedirectToPage("/Dashboard/Index") : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        HttpContext.Session.Remove("PasswordResetUserId");
        HttpContext.Session.Remove("PasswordResetStarted");
        HttpContext.Session.Remove("PasswordResetOtpVerifiedAt");
        var phone = PhoneHelper.Normalize(AccountIdentifier);
        if (PhoneHelper.Validate(phone) != null) { ErrorMessage = "Vui lòng nhập số điện thoại hợp lệ."; return Page(); }
        var user = await context.Users.FirstOrDefaultAsync(u => u.Phone == phone && u.Status == "Active");
        if (user == null) { ErrorMessage = "Không tìm thấy tài khoản đang hoạt động với số điện thoại này."; return Page(); }
        var result = await verify.SendAsync(TwilioVerifyService.Phone(phone), HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", HttpContext.RequestAborted);
        if (result != TwilioVerifyService.Result.Success) {
            ErrorMessage = result == TwilioVerifyService.Result.RateLimited ? "Vui lòng chờ trước khi yêu cầu gửi lại mã." : "Không thể gửi mã xác thực. Vui lòng kiểm tra cấu hình dịch vụ hoặc thử lại sau.";
            return Page();
        }
        HttpContext.Session.SetInt32("PasswordResetUserId", user.UserId);
        HttpContext.Session.SetString("PasswordResetStarted", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
        return RedirectToPage("/Auth/ResetPassword");
    }

    private void ClearResetSession()
    {
        HttpContext.Session.Remove("PasswordResetUserId");
        HttpContext.Session.Remove("PasswordResetStarted");
        HttpContext.Session.Remove("PasswordResetOtpVerifiedAt");
    }
}
