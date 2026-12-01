using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    /// <summary>
    /// BƯỚC 2 & BƯỚC 3 TRONG LUỒNG THU MUA:
    /// - Bước 2: Nhân viên thu mua (Purchasing Staff) tạo hoặc sửa Phiếu mua hàng (Purchase Order: PM-26xxx).
    /// - Bước 3: Quản lý (Manager) phê duyệt (ApproveOrder) hoặc từ chối (RejectOrder) Phiếu mua hàng.
    /// </summary>
    public partial class DetailModel
    {
        // BƯỚC 2: Chỉ Purchasing Staff -> Create Purchase Order (PM-26xxx) (hoặc sửa lại sau khi bị từ chối)
        public async Task<IActionResult> OnPostCreateReceiptAsync(
            int invoiceId,
            int? editReceiptId,
            int supplierId,
            string? weighedQuantity,
            string? actualPrice,
            IFormFile? scalePhoto,
            IFormFile? invoicePhoto,
            bool returnToIndex = false)
        {
            var check = RequireRole(RoleConstants.PurchasingStaff);
            if (check != null) return check;

            var targetId = invoiceId > 0 ? invoiceId : Id;
            IActionResult Back() => returnToIndex
                ? RedirectToPage("/PurchaseInvoices/Index")
                : RedirectToPage(new { id = targetId });

            await IndexModel.ExpirePastDayInvoicesAsync(_context);

            var invoice = await _context.PurchaseInvoices
                .AsNoTracking()
                .Include(p => p.PurchaseInvoiceDetails)
                .FirstOrDefaultAsync(p => p.InvoiceId == targetId);
            if (invoice == null) return NotFound();

            if (IndexModel.IsInvoiceExpiredByDate(invoice.PurchaseDate) ||
                string.Equals(invoice.Status, "Expired", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage = $"Yêu cầu thu mua {IndexModel.FormatInvoiceBadgeCode(invoice.InvoiceCode, invoice.InvoiceId)} đã hết hạn (chỉ có hiệu lực đến 23:59 ngày {invoice.PurchaseDate:dd/MM/yyyy}). Không thể tạo thêm phiếu mua hàng.";
                return Back();
            }

            if (IsPurchasingStaff && !NoteTags.IsStaffAssigned(invoice.Note, invoice.AssignedTo, invoice.CreatedBy, CurrentUserId))
            {
                ErrorMessage = "Yêu cầu thu mua này không được giao cho bạn.";
                return Back();
            }

            if (!TryParsePositiveDecimal(weighedQuantity, out var parsedWeight) ||
                parsedWeight > PurchasePricing.MaxOrderQuantity)
            {
                ErrorMessage = $"Khối lượng đặt mua phải lớn hơn 0 và không vượt quá {PurchasePricing.MaxOrderQuantity:N0} kg.";
                return Back();
            }

            var plannedQty = invoice.PurchaseInvoiceDetails.Sum(d => d.Quantity);
            var existingTotalWeight = await _context.PurchaseReceipts
                .AsNoTracking()
                .Where(r => r.InvoiceId == invoice.InvoiceId
                            && r.Status != "Rejected"
                            && r.Status != "OrderRejected"
                            && (!editReceiptId.HasValue || r.ReceiptId != editReceiptId.Value))
                .SumAsync(r => r.WeighedQuantity);

            if (plannedQty > 0 && existingTotalWeight + parsedWeight > plannedQty)
            {
                var remainingQty = Math.Max(0m, plannedQty - existingTotalWeight);
                ErrorMessage = $"Tổng khối lượng các phiếu mua hàng ({existingTotalWeight + parsedWeight:N0} kg) vượt quá khối lượng cần mua của yêu cầu thu mua ({plannedQty:N0} kg). Khối lượng còn lại có thể nhập tối đa là {remainingQty:N0} kg.";
                return Back();
            }

            var ceiling = invoice.PurchaseInvoiceDetails.Select(d => d.UnitPrice).DefaultIfEmpty(0).Max();
            if (!PurchasePricing.TryParseIntegerPrice(actualPrice, out var parsedPriceLong) ||
                parsedPriceLong > PurchasePricing.MaxUnitPrice)
            {
                ErrorMessage = "Giá mua thực tế phải là số nguyên dương (ví dụ: 25.000), không nhập số thập phân.";
                return Back();
            }
            decimal parsedPrice = parsedPriceLong;
            if (ceiling > 0 && parsedPrice > ceiling)
            {
                ErrorMessage = $"Giá mua thực tế ({PurchasePricing.FormatDot(parsedPrice)}) không được vượt giá trần của yêu cầu thu mua ({PurchasePricing.FormatDot(ceiling)} VNĐ/kg).";
                return Back();
            }

            var supplier = await _context.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.SupplierId == supplierId);
            if (supplier == null || supplier.Status != StatusConstants.Active)
            {
                ErrorMessage = "Nhà cung cấp không tồn tại hoặc đã ngừng hoạt động.";
                return Back();
            }

            // Nếu là sửa lại đơn mua bị từ chối (Rejection Reason -> Create Purchase Order)
            if (editReceiptId.HasValue && editReceiptId.Value > 0)
            {
                var existingReceipt = await _context.PurchaseReceipts
                    .FirstOrDefaultAsync(r => r.ReceiptId == editReceiptId.Value && r.InvoiceId == invoice.InvoiceId);
                if (existingReceipt == null)
                {
                    ErrorMessage = "Không tìm thấy phiếu mua hàng cần chỉnh sửa.";
                    return Back();
                }

                var scaleErr = ValidateImage(scalePhoto, required: false, "Ảnh minh chứng / hàng hóa");
                if (scaleErr != null) { ErrorMessage = scaleErr; return Back(); }
                var invErr = ValidateImage(invoicePhoto, required: false, "Hóa đơn");
                if (invErr != null) { ErrorMessage = invErr; return Back(); }

                existingReceipt.SupplierId = supplier.SupplierId;
                existingReceipt.WeighedQuantity = parsedWeight;
                existingReceipt.ActualPrice = parsedPrice;
                if (scalePhoto is { Length: > 0 })
                    existingReceipt.ScalePhotoPath = await SavePhotoAsync(scalePhoto);
                if (invoicePhoto is { Length: > 0 })
                    existingReceipt.InvoicePhotoPath = await SavePhotoAsync(invoicePhoto);

                existingReceipt.Status = "PendingOrderApproval";
                existingReceipt.RejectionReason = null;

                await NotifyManagersAsync(
                    $"Đơn mua {existingReceipt.ReceiptCode} đã chỉnh sửa & gửi lại",
                    $"{CurrentFullName} đã chỉnh sửa và gửi lại đơn mua {existingReceipt.ReceiptCode} ({parsedWeight:N0} kg × {parsedPrice:N0} VNĐ/kg), chờ Manager phê duyệt.",
                    $"/PurchaseInvoices/Detail?id={invoice.InvoiceId}");

                await _context.SaveChangesAsync();
                await IndexModel.ExpirePastDayInvoicesAsync(_context);
                SuccessMessage = $"Đã cập nhật và gửi lại đơn mua {existingReceipt.ReceiptCode} cho Manager phê duyệt.";
                return Back();
            }

            var scaleError = ValidateImage(scalePhoto, required: true, "Ảnh minh chứng / hàng hóa");
            if (scaleError != null) { ErrorMessage = scaleError; return Back(); }
            var invoiceImgError = ValidateImage(invoicePhoto, required: false, "Hóa đơn");
            if (invoiceImgError != null) { ErrorMessage = invoiceImgError; return Back(); }

            var prefix = $"PM-{DateTime.Now.Year % 100:D2}";
            var existing = await _context.PurchaseReceipts
                .AsNoTracking()
                .Where(r => r.ReceiptCode.StartsWith(prefix))
                .Select(r => r.ReceiptCode)
                .ToListAsync();
            var nextSeq = existing
                .Select(c => int.TryParse(c.Substring(prefix.Length), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            var code = $"{prefix}{nextSeq:D3}";

            var scalePath = await SavePhotoAsync(scalePhoto!);
            var invoicePath = invoicePhoto is { Length: > 0 } ? await SavePhotoAsync(invoicePhoto) : null;

            _context.PurchaseReceipts.Add(new PurchaseReceipt
            {
                ReceiptCode = code,
                InvoiceId = invoice.InvoiceId,
                SupplierId = supplier.SupplierId,
                WeighedQuantity = parsedWeight,
                ActualPrice = parsedPrice,
                ScalePhotoPath = scalePath,
                InvoicePhotoPath = invoicePath,
                Status = "PendingOrderApproval",
                CreatedBy = CurrentUserId,
                CreatedAt = DateTime.Now
            });

            try
            {
                await NotifyManagersAsync(
                    $"Phiếu mua hàng {code} chờ duyệt",
                    $"{CurrentFullName} vừa tạo phiếu mua hàng {code} ({parsedWeight:N0} kg × {parsedPrice:N0} VNĐ/kg) trên yêu cầu thu mua {IndexModel.FormatInvoiceBadgeCode(invoice.InvoiceCode, invoice.InvoiceId)}, chờ Manager phê duyệt.",
                    $"/PurchaseInvoices/Detail?id={invoice.InvoiceId}");

                await _context.SaveChangesAsync();
                await IndexModel.ExpirePastDayInvoicesAsync(_context);
            }
            catch (DataValidationException ex)
            {
                ErrorMessage = ex.Message;
                return Back();
            }
            catch (DbUpdateException ex)
            {
                ErrorMessage = $"Không thể tạo phiếu mua hàng: {ex.InnerException?.Message ?? ex.Message}";
                return Back();
            }

            SuccessMessage = $"Đã tạo phiếu mua hàng {code} ({parsedWeight:N0} kg × {parsedPrice:N0} VNĐ/kg) và gửi cho Manager phê duyệt.";
            return Back();
        }

        // BƯỚC 3A: Chỉ Manager -> Approved? -> Yes
        public async Task<IActionResult> OnPostApproveOrderAsync(int receiptId)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            var receipt = await _context.PurchaseReceipts.FirstOrDefaultAsync(r => r.ReceiptId == receiptId);
            if (receipt == null) return NotFound();

            receipt.Status = "OrderApproved";
            receipt.RejectionReason = null;

            if (receipt.CreatedBy.HasValue)
            {
                Notifier.Add(
                    _context,
                    receipt.CreatedBy.Value,
                    $"Phiếu mua hàng {receipt.ReceiptCode} đã được duyệt",
                    $"Manager ({CurrentFullName}) đã phê duyệt phiếu mua hàng {receipt.ReceiptCode}. Vui lòng bấm '+ Tạo yêu cầu nhập kho' để lập các đợt giao hàng (IR-26xxx) gửi sang Kho.",
                    $"/PurchaseInvoices/Detail?id={receipt.InvoiceId}");
            }

            await _context.SaveChangesAsync();
            SuccessMessage = $"Đã phê duyệt phiếu mua hàng {receipt.ReceiptCode}. Nhân viên thu mua có thể tạo một hoặc nhiều Yêu cầu nhập kho (IR-26xxx) từ phiếu mua hàng này.";
            return RedirectToPage(new { id = receipt.InvoiceId });
        }

        // BƯỚC 3B: Chỉ Manager -> Approved? -> No -> Rejection Reason
        public async Task<IActionResult> OnPostRejectOrderAsync(int receiptId, string? rejectionReason)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            var receipt = await _context.PurchaseReceipts.FirstOrDefaultAsync(r => r.ReceiptId == receiptId);
            if (receipt == null) return NotFound();

            if (string.IsNullOrWhiteSpace(rejectionReason))
            {
                ErrorMessage = "Vui lòng nhập lý do từ chối (Rejection Reason) cho phiếu mua hàng.";
                return RedirectToPage(new { id = receipt.InvoiceId });
            }

            var reason = rejectionReason.Trim();
            receipt.Status = "OrderRejected";
            receipt.RejectionReason = reason;

            if (receipt.CreatedBy.HasValue)
            {
                Notifier.Add(
                    _context,
                    receipt.CreatedBy.Value,
                    $"Phiếu mua hàng {receipt.ReceiptCode} bị từ chối",
                    $"Manager ({CurrentFullName}) đã từ chối phiếu mua hàng {receipt.ReceiptCode}. Lý do: {reason}. Vui lòng bấm 'Sửa & gửi lại'.",
                    $"/PurchaseInvoices/Detail?id={receipt.InvoiceId}");
            }

            await _context.SaveChangesAsync();
            SuccessMessage = $"Đã từ chối phiếu mua hàng {receipt.ReceiptCode} kèm lý do và gửi trả về cho Nhân viên thu mua chỉnh sửa.";
            return RedirectToPage(new { id = receipt.InvoiceId });
        }
    }
}

