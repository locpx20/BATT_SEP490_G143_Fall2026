using System.Globalization;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Inventory
{
    /// <summary>
    /// BƯỚC 5 & BƯỚC 6 TRONG LUỒNG THU MUA & NHẬP KHO NGUYÊN LIỆU THÔ:
    /// - Bước 5: Thủ kho (Warehouse Staff) đối chiếu Yêu cầu nhập kho (IR-26xxx) và lập Phiếu nhập kho nguyên liệu (PNK-26xxx).
    /// - Bước 6: Quản lý (Manager) phê duyệt (ApproveImport) hoặc từ chối (RejectImport) Phiếu nhập kho nguyên liệu.
    /// </summary>
    public partial class IndexModel
    {
        private static bool TryParsePositiveDecimal(string? raw, out decimal value)
        {
            value = 0m;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var cleaned = raw.Trim().Replace(" ", "");
            if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out value) && value > 0)
                return true;
            if (decimal.TryParse(cleaned, NumberStyles.Any, new CultureInfo("vi-VN"), out value) && value > 0)
                return true;
            return false;
        }

        private string? ValidateImage(IFormFile? file, bool required, string label)
        {
            if (file == null || file.Length == 0)
                return required ? $"Vui lòng chọn {label.ToLowerInvariant()}." : null;
            if (file.Length > MaxImageBytes)
                return $"{label} không được vượt quá 20 MB.";
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedImageExtensions.Contains(ext) && !(file.ContentType?.StartsWith("image/") ?? false))
                return $"{label} phải là tệp hình ảnh hợp lệ.";
            return null;
        }

        private async Task<string> SavePhotoAsync(IFormFile file)
        {
            var dir = Path.Combine(_env.WebRootPath, "uploads", "purchase");
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
            var name = $"{Guid.NewGuid():N}{ext}";
            await using (var stream = System.IO.File.Create(Path.Combine(dir, name)))
                await file.CopyToAsync(stream);
            return $"/uploads/purchase/{name}";
        }

        // BƯỚC 5: Chỉ Warehouse Staff -> Check and compare with IR (IR-26xxx) -> Create Goods Receipt Raw Material note (PNK-26xxx)
        public async Task<IActionResult> OnPostConfirmReceiptAsync(
            int? inboundRequestId,
            int? receiptId,
            int? materialId,
            int? supplierId,
            string? importedQuantity,
            string? unitPrice,
            string? warehouseNote,
            IFormFile? warehouseScalePhoto,
            IFormFile? invoicePhoto)
        {
            var check = RequireRole(RoleConstants.WarehouseStaff);
            if (check != null) return check;

            IActionResult Back(string? targetView = null) => RedirectToPage(new
            {
                Tab = "raw",
                ViewMode = targetView ?? ViewMode,
                SearchTerm,
                StatusFilter,
                SupplierFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            InboundRequest? inboundReq = null;
            if (inboundRequestId.HasValue && inboundRequestId.Value > 0)
            {
                inboundReq = await _context.InboundRequests
                    .Include(ir => ir.Receipt)
                    .Include(ir => ir.Invoice)
                        .ThenInclude(i => i.PurchaseInvoiceDetails)
                    .FirstOrDefaultAsync(ir => ir.InboundRequestId == inboundRequestId.Value);
            }
            else if (receiptId.HasValue && receiptId.Value > 0)
            {
                inboundReq = await _context.InboundRequests
                    .Include(ir => ir.Receipt)
                    .Include(ir => ir.Invoice)
                        .ThenInclude(i => i.PurchaseInvoiceDetails)
                    .OrderByDescending(ir => ir.InboundRequestId)
                    .FirstOrDefaultAsync(ir => ir.ReceiptId == receiptId.Value);
            }

            if (inboundReq == null)
            {
                ErrorMessage = "Không tìm thấy phiếu yêu cầu nhập kho (IR).";
                return Back();
            }

            if (inboundReq.Status == "Received")
            {
                ErrorMessage = $"Yêu cầu nhập kho {inboundReq.RequestCode} đã được nhập kho hoàn tất.";
                return Back();
            }

            if (inboundReq.Status == "WaitManagerApproval")
            {
                ErrorMessage = $"Yêu cầu nhập kho {inboundReq.RequestCode} đã lập phiếu nhập kho và đang chờ Manager phê duyệt.";
                return Back();
            }

            // Khóa cố định Nguyên liệu và Nhà cung cấp theo đúng IR & Yêu cầu thu mua gốc (không cho phép chỉnh sửa từ client)
            var targetMaterialId = inboundReq.Invoice?.PurchaseInvoiceDetails.FirstOrDefault()?.MaterialId;
            RawMaterial? material = null;
            if (targetMaterialId.HasValue)
            {
                material = await _context.RawMaterials.FirstOrDefaultAsync(m => m.MaterialId == targetMaterialId.Value);
            }
            material ??= await _context.RawMaterials.FirstOrDefaultAsync();
            if (material == null)
            {
                ErrorMessage = "Hệ thống chưa có danh mục nguyên liệu thô.";
                return Back();
            }

            var targetSupplierId = inboundReq.SupplierId;

            decimal finalQuantity = inboundReq.DeliveryQuantity;
            if (!string.IsNullOrWhiteSpace(importedQuantity))
            {
                if (!TryParsePositiveDecimal(importedQuantity, out finalQuantity) ||
                    finalQuantity > PurchasePricing.MaxOrderQuantity)
                {
                    ErrorMessage = $"Khối lượng nhập kho phải lớn hơn 0 và không vượt quá {PurchasePricing.FormatDot(PurchasePricing.MaxOrderQuantity)} kg.";
                    return Back();
                }
            }

            decimal finalUnitPrice = Math.Round(inboundReq.UnitPrice, 0);
            if (!string.IsNullOrWhiteSpace(unitPrice))
            {
                if (!PurchasePricing.TryParseIntegerPrice(unitPrice, out var parsedPriceLong) ||
                    parsedPriceLong > PurchasePricing.MaxUnitPrice)
                {
                    ErrorMessage = $"Đơn giá nhập kho phải là số nguyên từ 1 đến {PurchasePricing.FormatDot(PurchasePricing.MaxUnitPrice)} VNĐ/kg (ví dụ: 25.000), không nhập số thập phân.";
                    return Back();
                }
                finalUnitPrice = parsedPriceLong;
            }
            else if (finalUnitPrice <= 0 || finalUnitPrice > PurchasePricing.MaxUnitPrice)
            {
                ErrorMessage = $"Đơn giá nhập kho phải là số nguyên từ 1 đến {PurchasePricing.FormatDot(PurchasePricing.MaxUnitPrice)} VNĐ/kg.";
                return Back();
            }

            var invoiceCeiling = inboundReq.Invoice?.PurchaseInvoiceDetails
                .Select(d => d.UnitPrice)
                .DefaultIfEmpty(0m)
                .Max() ?? 0m;
            var ceilingPrice = invoiceCeiling > 0
                ? Math.Round(invoiceCeiling, 0)
                : (material.PurchasePrice is > 0 ? Math.Round(material.PurchasePrice.Value, 0) : 0m);

            if (ceilingPrice > 0 && finalUnitPrice > ceilingPrice)
            {
                ErrorMessage = $"Đơn giá nhập kho ({PurchasePricing.FormatDot(finalUnitPrice)} VNĐ/kg) không được cao hơn giá trần ({PurchasePricing.FormatDot(ceilingPrice)} VNĐ/kg). Chỉ được nhập nhỏ hơn hoặc bằng mức giá trần.";
                return Back();
            }

            if (Math.Round(finalQuantity * finalUnitPrice, 2) > PurchasePricing.MaxAmount)
            {
                ErrorMessage = $"Tổng thành tiền phiếu nhập kho vượt quá giới hạn tối đa cho phép ({PurchasePricing.MaxAmount:N0} VNĐ).";
                return Back();
            }

            var isReCreate = inboundReq.Status == "ImportRejected";
            var scaleErr = ValidateImage(warehouseScalePhoto, required: !isReCreate, "Hình ảnh cân thực tế tại kho");
            if (scaleErr != null)
            {
                ErrorMessage = scaleErr;
                return Back();
            }
            var invErr = ValidateImage(invoicePhoto, required: false, "Hóa đơn");
            if (invErr != null)
            {
                ErrorMessage = invErr;
                return Back();
            }

            if (warehouseScalePhoto is { Length: > 0 })
            {
                inboundReq.ScalePhotoPath = await SavePhotoAsync(warehouseScalePhoto);
            }
            if (invoicePhoto is { Length: > 0 })
            {
                inboundReq.InvoicePhotoPath = await SavePhotoAsync(invoicePhoto);
            }

            // Sinh mã Phiếu nhập kho nguyên liệu: PNK-26xxx
            var prefix = $"PNK-{DateTime.Now.Year % 100:D2}";
            var existingCodes = await _context.RawMaterialImports
                .AsNoTracking()
                .Where(i => i.ImportCode != null && i.ImportCode.StartsWith(prefix))
                .Select(i => i.ImportCode!)
                .ToListAsync();
            var nextSeq = existingCodes
                .Select(c => int.TryParse(c.Substring(prefix.Length), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            var importCode = $"{prefix}{nextSeq:D3}";

            var poCode = inboundReq.Receipt?.ReceiptCode ?? $"PM-26{inboundReq.ReceiptId:D3}";
            var noteText = string.IsNullOrWhiteSpace(warehouseNote)
                ? $"Phiếu nhập kho nguyên liệu {importCode} tạo từ {inboundReq.RequestCode} (PO: {poCode}) — Chờ Manager phê duyệt"
                : $"Phiếu nhập kho {importCode} (từ {inboundReq.RequestCode} · PO: {poCode}): {warehouseNote.Trim()}";

            var estimatedQuantity = inboundReq.DeliveryQuantity;
            if (finalQuantity != estimatedQuantity)
            {
                noteText += $" (KL giao trên IR: {estimatedQuantity:N0} kg → KL cân thực tế: {finalQuantity:N0} kg)";
            }

            var importTicket = new RawMaterialImport
            {
                ImportCode = importCode,
                InboundRequestId = inboundReq.InboundRequestId,
                ReceiptId = inboundReq.ReceiptId,
                MaterialId = material.MaterialId,
                SupplierId = targetSupplierId,
                Quantity = finalQuantity,
                UnitPrice = finalUnitPrice,
                ImportDate = DateTime.Now,
                ImportedBy = CurrentUserId,
                Status = "Pending",
                Note = noteText
            };

            _context.RawMaterialImports.Add(importTicket);
            inboundReq.UnitPrice = finalUnitPrice;
            inboundReq.Status = "WaitManagerApproval";
            inboundReq.RejectionReason = null;

            var managerIds = await _context.Users
                .Include(u => u.Role)
                .Where(u => u.Status == StatusConstants.Active &&
                            u.Role.RoleName == RoleConstants.Manager)
                .Select(u => u.UserId)
                .ToListAsync();

            foreach (var mgrId in managerIds)
            {
                Notifier.Add(
                    _context,
                    mgrId,
                    $"Phiếu nhập kho nguyên liệu {importCode} chờ duyệt",
                    $"Thủ kho ({CurrentFullName}) đã đối chiếu {inboundReq.RequestCode} (PO: {poCode}) và lập Phiếu nhập kho nguyên liệu {importCode} (KL cân thực tế {finalQuantity:N0} kg × {finalUnitPrice:N0} VNĐ/kg). Chờ Manager phê duyệt.",
                    $"/Inventory/Index?Tab=raw&ViewMode=imports&SearchTerm={importCode}");
            }

            await _context.SaveChangesAsync();
            await BATT_PPMS.Pages.PurchaseInvoices.IndexModel.ExpirePastDayInvoicesAsync(_context);

            SuccessMessage = $"Đã lập Phiếu nhập kho nguyên liệu {importCode} (KL cân thực tế: {finalQuantity:N0} kg × {finalUnitPrice:N0} VNĐ/kg) từ {inboundReq.RequestCode} (PO: {poCode}) và gửi cho Manager phê duyệt.";
            return Back("imports");
        }

        // BƯỚC 6A: Chỉ Manager -> Approved (Yes) -> Cộng tồn kho & gửi thông tin về cho Purchasing Staff
        public async Task<IActionResult> OnPostApproveImportAsync(int? importId, int? receiptId)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            IActionResult Back(string? targetView = null) => RedirectToPage(new
            {
                Tab = "raw",
                ViewMode = targetView ?? ViewMode,
                SearchTerm,
                StatusFilter,
                SupplierFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            RawMaterialImport? importTicket = null;
            if (importId.HasValue && importId.Value > 0)
            {
                importTicket = await _context.RawMaterialImports
                    .Include(i => i.InboundRequest)
                    .Include(i => i.Receipt)
                        .ThenInclude(r => r!.Invoice)
                    .Include(i => i.Receipt)
                        .ThenInclude(r => r!.InboundRequests)
                    .FirstOrDefaultAsync(i => i.ImportId == importId.Value);
            }
            else if (receiptId.HasValue && receiptId.Value > 0)
            {
                importTicket = await _context.RawMaterialImports
                    .Include(i => i.InboundRequest)
                    .Include(i => i.Receipt)
                        .ThenInclude(r => r!.Invoice)
                    .Include(i => i.Receipt)
                        .ThenInclude(r => r!.InboundRequests)
                    .OrderByDescending(i => i.ImportId)
                    .FirstOrDefaultAsync(i => i.ReceiptId == receiptId.Value);
            }

            if (importTicket == null)
            {
                ErrorMessage = "Không tìm thấy phiếu nhập kho nguyên liệu cần phê duyệt.";
                return Back();
            }

            if (importTicket.Status == "Approved")
            {
                ErrorMessage = $"Phiếu nhập kho {importTicket.ImportCode} đã được phê duyệt trước đó.";
                return Back();
            }

            var codeDisplay = string.IsNullOrWhiteSpace(importTicket.ImportCode) ? $"PNK-26{importTicket.ImportId:D3}" : importTicket.ImportCode;

            importTicket.Status = "Approved";
            importTicket.ApprovedBy = CurrentUserId;
            importTicket.ApprovedAt = DateTime.Now;
            importTicket.Note = $"Đã được phê duyệt nhập kho bởi {CurrentFullName} lúc {DateTime.Now:HH:mm dd/MM/yyyy}";

            if (importTicket.InboundRequest != null)
            {
                importTicket.InboundRequest.Status = "Received";
                importTicket.InboundRequest.RejectionReason = null;
            }

            PurchaseReceipt? linkedReceipt = importTicket.Receipt;
            if (linkedReceipt == null && importTicket.ReceiptId.HasValue)
            {
                linkedReceipt = await _context.PurchaseReceipts
                    .Include(r => r.Invoice)
                    .Include(r => r.InboundRequests)
                    .FirstOrDefaultAsync(r => r.ReceiptId == importTicket.ReceiptId.Value);
            }

            if (linkedReceipt != null)
            {
                var receivedIrQty = linkedReceipt.InboundRequests
                    .Where(ir => ir.Status == "Received" || ir.InboundRequestId == importTicket.InboundRequestId)
                    .Sum(ir => ir.DeliveryQuantity);

                if (linkedReceipt.WeighedQuantity > 0 && receivedIrQty >= linkedReceipt.WeighedQuantity)
                {
                    linkedReceipt.Status = "Received";
                }
                linkedReceipt.RejectionReason = null;

                var irCodeText = importTicket.InboundRequest != null
                    ? $"{importTicket.InboundRequest.RequestCode} (PO: {linkedReceipt.ReceiptCode})"
                    : linkedReceipt.ReceiptCode;

                var notifyStaffIds = new HashSet<int>();
                if (linkedReceipt.CreatedBy.HasValue) notifyStaffIds.Add(linkedReceipt.CreatedBy.Value);
                if (importTicket.InboundRequest?.CreatedBy != null) notifyStaffIds.Add(importTicket.InboundRequest.CreatedBy.Value);
                if (linkedReceipt.Invoice?.AssignedTo != null) notifyStaffIds.Add(linkedReceipt.Invoice.AssignedTo.Value);

                foreach (var staffId in notifyStaffIds)
                {
                    Notifier.Add(
                        _context,
                        staffId,
                        $"Hoàn tất nhập kho nguyên liệu ({codeDisplay})",
                        $"Manager ({CurrentFullName}) đã duyệt Phiếu nhập kho {codeDisplay} (từ {irCodeText}, khối lượng +{importTicket.Quantity:N0} kg). Thông tin phiếu nhập kho đã được cập nhật.",
                        $"/PurchaseInvoices/Detail?id={linkedReceipt.InvoiceId}");
                }
            }

            var material = await _context.RawMaterials.FirstOrDefaultAsync(m => m.MaterialId == importTicket.MaterialId)
                           ?? await _context.RawMaterials.FirstOrDefaultAsync();
            if (material != null)
            {
                material.CurrentQuantity += importTicket.Quantity;
            }

            await _context.SaveChangesAsync();
            await BATT_PPMS.Pages.PurchaseInvoices.IndexModel.ExpirePastDayInvoicesAsync(_context);

            SuccessMessage = $"Đã phê duyệt Phiếu nhập kho nguyên liệu {codeDisplay}: Đã cộng +{importTicket.Quantity:N0} kg vào tồn kho và gửi thông tin phiếu nhập kho về cho Nhân viên thu mua.";
            return Back("imports");
        }

        // BƯỚC 6B: Chỉ Manager -> Approved (No) -> Rejection Reason -> trả về cho Thủ kho lập lại PNK
        public async Task<IActionResult> OnPostRejectImportAsync(int? importId, int? receiptId, string? rejectionReason)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            IActionResult Back(string? targetView = null) => RedirectToPage(new
            {
                Tab = "raw",
                ViewMode = targetView ?? ViewMode,
                SearchTerm,
                StatusFilter,
                SupplierFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            if (string.IsNullOrWhiteSpace(rejectionReason))
            {
                ErrorMessage = "Vui lòng nhập lý do từ chối (Rejection Reason) cho phiếu nhập kho nguyên liệu.";
                return Back();
            }

            RawMaterialImport? importTicket = null;
            if (importId.HasValue && importId.Value > 0)
            {
                importTicket = await _context.RawMaterialImports
                    .Include(i => i.InboundRequest)
                    .Include(i => i.Receipt)
                    .FirstOrDefaultAsync(i => i.ImportId == importId.Value);
            }
            else if (receiptId.HasValue && receiptId.Value > 0)
            {
                importTicket = await _context.RawMaterialImports
                    .Include(i => i.InboundRequest)
                    .Include(i => i.Receipt)
                    .OrderByDescending(i => i.ImportId)
                    .FirstOrDefaultAsync(i => i.ReceiptId == receiptId.Value);
            }

            if (importTicket == null)
            {
                ErrorMessage = "Không tìm thấy phiếu nhập kho nguyên liệu.";
                return Back();
            }

            if (importTicket.Status == "Approved")
            {
                ErrorMessage = "Không thể từ chối phiếu nhập kho đã được duyệt.";
                return Back();
            }

            var reason = rejectionReason.Trim();
            var codeDisplay = string.IsNullOrWhiteSpace(importTicket.ImportCode) ? $"PNK-26{importTicket.ImportId:D3}" : importTicket.ImportCode;

            importTicket.Status = "Rejected";
            importTicket.ApprovedBy = CurrentUserId;
            importTicket.ApprovedAt = DateTime.Now;
            importTicket.Note = $"[Lý do từ chối]: {reason}";

            if (importTicket.InboundRequest != null)
            {
                importTicket.InboundRequest.Status = "ImportRejected";
                importTicket.InboundRequest.RejectionReason = reason;
            }

            if (importTicket.ImportedBy.HasValue)
            {
                Notifier.Add(
                    _context,
                    importTicket.ImportedBy.Value,
                    $"Phiếu nhập kho {codeDisplay} bị từ chối",
                    $"Manager ({CurrentFullName}) đã từ chối phiếu nhập kho {codeDisplay}. Lý do: {reason}. Vui lòng kiểm tra và lập lại phiếu nhập kho nguyên liệu.",
                    "/Inventory/Index?tab=raw");
            }

            await _context.SaveChangesAsync();

            SuccessMessage = $"Đã từ chối Phiếu nhập kho nguyên liệu {codeDisplay} kèm lý do và gửi trả về cho Thủ kho lập lại phiếu nhập kho.";
            return Back("imports");
        }
    }
}

