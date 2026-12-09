using System.ComponentModel.DataAnnotations;
using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Auth;

public class SetNewPasswordModel(AppDbContext context) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Vui lòng nhập mật khẩu mới"), StringLength(100, MinimumLength = 6)]
    public string NewPassword { get; set; } = string.Empty;

    [BindProperty, Required(ErrorMessage = "Vui lòng xác nhận mật khẩu"), Compare(nameof(NewPassword), ErrorMessage = "Xác nhận mật khẩu không khớp")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public string? MaskedPhone { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string? SuccessMessage { get; private set; }

    private async Task<User?> VerifiedResetUserAsync()
    {
        var id = HttpContext.Session.GetInt32("PasswordResetUserId");
        var verifiedAt = HttpContext.Session.GetString("PasswordResetOtpVerifiedAt");
        if (id == null || !long.TryParse(verifiedAt, out var timestamp)
            || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp is < 0 or > 600)
            return null;

        var user = await context.Users.FirstOrDefaultAsync(item => item.UserId == id && item.Status == "Active");
        if (user == null || PhoneHelper.Validate(user.Phone) != null) return null;

        var phone = PhoneHelper.Normalize(user.Phone);
        MaskedPhone = phone[..3] + new string('*', phone.Length - 6) + phone[^3..];
        return user;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await VerifiedResetUserAsync() == null) return RedirectToPage("/Auth/ForgotPassword");
        SuccessMessage = "Mã OTP đã được xác thực. Hãy nhập mật khẩu mới.";
        return Page();
    }

    public async Task<IActionResult> OnPostCompleteAsync()
    {
        var user = await VerifiedResetUserAsync();
        if (user == null) return RedirectToPage("/Auth/ForgotPassword");
        if (!ModelState.IsValid) return Page();

        var error = InputValidator.Password(NewPassword, "Mật khẩu mới");
        if (error != null)
        {
            ErrorMessage = error;
            return Page();
        }

        user.Password = PasswordHasher.Hash(NewPassword);
        await context.SaveChangesAsync();
        HttpContext.Session.Remove("PasswordResetUserId");
        HttpContext.Session.Remove("PasswordResetStarted");
        HttpContext.Session.Remove("PasswordResetOtpVerifiedAt");
        return RedirectToPage("/Auth/Login", new { reset = "1" });
    }
}
