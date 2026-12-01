using System.Globalization;
using System.Text.RegularExpressions;

namespace BATT_PPMS.Helpers;

/// <summary>Quy tắc và tiện ích dùng chung cho giá thu mua nguyên liệu.</summary>
public static class PurchasePricing
{
    private static readonly CultureInfo ViCulture = new("vi-VN");

    /// <summary>Đơn giá tối đa (đ/đơn vị).</summary>
    public const long MaxUnitPrice = 100_000_000;

    /// <summary>Số lượng tối đa cho một đơn mua.</summary>
    public const int MaxOrderQuantity = 10_000_000;

    /// <summary>Giới hạn cột total_amount DECIMAL(18,2).</summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    /// <summary>Định dạng giá không phụ thuộc culture (dùng cho hidden field / data-attribute).</summary>
    public static string FormatInvariant(decimal? price) =>
        price.HasValue ? Math.Round(price.Value, 0).ToString("0", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>Định dạng số nguyên có dấu chấm phân cách hàng nghìn (ví dụ: 25000 -> 25.000).</summary>
    public static string FormatDot(decimal? price) =>
        price.HasValue ? Math.Round(price.Value, 0).ToString("N0", ViCulture) : string.Empty;

    public static string FormatDot(long price) =>
        price.ToString("N0", ViCulture);

    /// <summary>
    /// Parse giá thu mua kiểu số nguyên dương, cho phép có dấu chấm phân cách hàng nghìn (ví dụ "25.000" hoặc "25000"),
    /// không chấp nhận số thập phân.
    /// </summary>
    public static bool TryParseIntegerPrice(string? raw, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim().Replace(" ", "");
        // Không cho phép dấu phẩy hoặc ký tự lạ; chỉ cho phép chữ số và dấu chấm phân cách hàng nghìn
        if (!Regex.IsMatch(trimmed, @"^\d+(\.\d{3})*$") && !Regex.IsMatch(trimmed, @"^\d+$"))
            return false;

        var digitsOnly = trimmed.Replace(".", "");
        return long.TryParse(digitsOnly, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    /// <summary>
    /// So giá người dùng đang nhìn thấy (chuỗi gửi lên từ form) với giá hiện hành trong DB,
    /// để phát hiện giá vừa bị người khác đổi. Chuỗi rỗng nghĩa là "chưa có giá".
    /// </summary>
    public static bool MatchesCurrent(string? shown, decimal? current)
    {
        if (string.IsNullOrWhiteSpace(shown)) return current == null;
        return decimal.TryParse(shown, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
               && current == value;
    }
}
