using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    /// <summary>
    /// BƯỚC 4 TRONG LUỒNG THU MUA:
    /// Nhân viên thu mua (Purchasing Staff) tạo 1 hoặc nhiều Yêu cầu nhập kho (Inbound Request: IR-26xxx)
    /// từ một Phiếu mua hàng (Purchase Order: PM-26xxx) đã được Manager phê duyệt.
    /// </summary>
    public partial class DetailModel
    {
        public async Task<IActionResult> OnPostCreateInboundRequestAsync(
            int receiptId,
            string? deliveryQuantity,
            string? licensePlate,
            string? driverName,
            DateTime? deliveryTime,
            string? deliveryNote)
        {
            var check = RequireRole(RoleConstants.PurchasingStaff);
            if (check != null) return check;

            var receipt = await _context.PurchaseReceipts
                .Include(r => r.Supplier)
                .Include(r => r.Invoice)
                .Include(r => r.InboundRequests)
                .FirstOrDefaultAsync(r => r.ReceiptId == receiptId);
            if (receipt == null) return NotFound();

            if (receipt.Status != "OrderApproved" && receipt.Status != "WaitWarehouse")
            {
                ErrorMessage = $"Phiếu mua hàng {receipt.ReceiptCode} cần được Manager phê duyệt trước khi tạo yêu cầu nhập kho.";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            var existingRequestedQty = receipt.InboundRequests.Sum(ir => ir.DeliveryQuantity);
            var remainingOrderQty = Math.Max(0m, receipt.WeighedQuantity - existingRequestedQty);
            if (remainingOrderQty <= 0)
            {
                ErrorMessage = $"Phiếu mua hàng {receipt.ReceiptCode} đã tạo đủ 100% khối lượng sang Yêu cầu nhập kho ({receipt.WeighedQuantity:N0} kg).";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            decimal parsedDeliveryQty = remainingOrderQty;
            if (!string.IsNullOrWhiteSpace(deliveryQuantity))
            {
                if (!TryParsePositiveDecimal(deliveryQuantity, out parsedDeliveryQty) ||
                    parsedDeliveryQty > PurchasePricing.MaxOrderQuantity)
                {
                    ErrorMessage = $"Khối lượng giao hàng của đợt này phải lớn hơn 0 và không vượt quá {PurchasePricing.FormatDot(PurchasePricing.MaxOrderQuantity)} kg.";
                    return RedirectToPage(new { id = receipt.InvoiceId });
                }
            }

            if (parsedDeliveryQty > remainingOrderQty)
            {
                ErrorMessage = $"Khối lượng yêu cầu nhập kho đợt này ({parsedDeliveryQty:N0} kg) vượt quá khối lượng còn lại của phiếu mua hàng {receipt.ReceiptCode} ({remainingOrderQty:N0} / {receipt.WeighedQuantity:N0} kg).";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            if (string.IsNullOrWhiteSpace(licensePlate) ||
                string.IsNullOrWhiteSpace(driverName) ||
                !deliveryTime.HasValue)
            {
                ErrorMessage = "Vui lòng điền đầy đủ Biển số xe, Tên lái xe và Thời gian giao hàng khi tạo yêu cầu nhập kho.";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            var now = DateTime.Now;
            var currentMinute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            if (deliveryTime.Value.Date < DateTime.Today || deliveryTime.Value < currentMinute)
            {
                ErrorMessage = $"Thời gian giao hàng / nhập kho ({deliveryTime.Value:HH:mm dd/MM/yyyy}) không được ở trong quá khứ (phải từ {currentMinute:HH:mm dd/MM/yyyy} trở đi).";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }
            if (deliveryTime.Value > now.AddYears(1))
            {
                ErrorMessage = "Thời gian giao hàng / nhập kho không được vượt quá 1 năm kể từ hiện tại.";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            var cleanPlate = licensePlate.Trim().ToUpperInvariant();
            var cleanDriver = driverName.Trim();
            var deliveryTimeText = deliveryTime.Value.ToString("HH:mm dd/MM/yyyy");

            // Sinh mã Yêu cầu nhập kho riêng biệt: IR-26xxx
            var prefix = $"IR-{DateTime.Now.Year % 100:D2}";
            var existingCodes = await _context.InboundRequests
                .AsNoTracking()
                .Where(ir => ir.RequestCode.StartsWith(prefix))
                .Select(ir => ir.RequestCode)
                .ToListAsync();
            var nextSeq = existingCodes
                .Select(c => int.TryParse(c.Substring(prefix.Length), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            var requestCode = $"{prefix}{nextSeq:D3}";

            var inboundReq = new InboundRequest
            {
                RequestCode = requestCode,
                ReceiptId = receipt.ReceiptId,
                InvoiceId = receipt.InvoiceId,
                SupplierId = receipt.SupplierId,
                DeliveryQuantity = parsedDeliveryQty,
                UnitPrice = receipt.ActualPrice,
                LicensePlate = cleanPlate,
                DriverName = cleanDriver,
                DeliveryTime = deliveryTime.Value,
                ScalePhotoPath = receipt.ScalePhotoPath,
                InvoicePhotoPath = receipt.InvoicePhotoPath,
                Status = "WaitWarehouse",
                Note = string.IsNullOrWhiteSpace(deliveryNote) ? null : deliveryNote.Trim(),
                CreatedBy = CurrentUserId,
                CreatedAt = DateTime.Now
            };

            _context.InboundRequests.Add(inboundReq);

            // Gửi Inbound Request Notification cho toàn bộ Thủ kho (Warehouse Staff)
            var warehouseUserIds = await _context.Users
                .Include(u => u.Role)
                .Where(u => u.Status == StatusConstants.Active && u.Role.RoleName == RoleConstants.WarehouseStaff)
                .Select(u => u.UserId)
                .ToListAsync();

            foreach (var whUserId in warehouseUserIds)
            {
                Notifier.Add(
                    _context,
                    whUserId,
                    $"Yêu cầu nhập kho mới {requestCode} (từ {receipt.ReceiptCode})",
                    $"Nhân viên thu mua ({CurrentFullName}) đã tạo Yêu cầu nhập kho {requestCode} thuộc phiếu mua hàng {receipt.ReceiptCode} — {parsedDeliveryQty:N0} kg từ {receipt.Supplier?.SupplierName} (Biển số xe: {cleanPlate} · Lái xe: {cleanDriver} · Giao lúc: {deliveryTimeText}). Vui lòng kiểm tra đối chiếu và lập Phiếu nhập kho nguyên liệu.",
                    "/Inventory/Index?tab=raw");
            }

            await _context.SaveChangesAsync();
            var afterRemaining = Math.Max(0m, remainingOrderQty - parsedDeliveryQty);
            var remainHint = afterRemaining > 0
                ? $" Khối lượng còn lại của {receipt.ReceiptCode} có thể tạo thêm IR tiếp theo: {afterRemaining:N0} kg."
                : $" Đã tạo đủ 100% khối lượng của phiếu mua hàng {receipt.ReceiptCode}.";
            SuccessMessage = $"Đã tạo Yêu cầu nhập kho {requestCode} ({parsedDeliveryQty:N0} kg — Xe: {cleanPlate} · Lái xe: {cleanDriver} · Giao lúc: {deliveryTimeText}) từ phiếu mua hàng {receipt.ReceiptCode} và gửi tới Thủ kho.{remainHint}";
            return RedirectToPage(new { id = receipt.InvoiceId });
        }
    }
}

