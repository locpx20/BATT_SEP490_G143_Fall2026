using System.Globalization;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    /// <summary>
    /// BƯỚC 1 TRONG LUỒNG THU MUA:
    /// Manager tạo mới, chỉnh sửa hoặc xóa Yêu cầu thu mua (TM-26xxx) và phân công cho Nhân viên thu mua.
    /// </summary>
    public partial class IndexModel
    {
        private static bool TryParsePositiveWeight(string? raw, out decimal value)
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

        public async Task<IActionResult> OnPostCreatePurchasePlanAsync(
            string? plannedWeight,
            string? ceilingPrice,
            List<int>? assignedStaffIds,
            int? assignedStaffId,
            int? materialId)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            IActionResult Back() => RedirectToPage(new
            {
                SearchTerm,
                StatusFilter,
                StaffFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            if (!TryParsePositiveWeight(plannedWeight, out var parsedPlannedWeight) ||
                parsedPlannedWeight > PurchasePricing.MaxOrderQuantity)
            {
                ErrorMessage = $"Khối lượng cần mua phải lớn hơn 0 và không vượt quá {PurchasePricing.FormatDot(PurchasePricing.MaxOrderQuantity)} kg.";
                return Back();
            }

            var targetMatId = materialId ?? DefaultMaterialId;
            var material = await _context.RawMaterials.FirstOrDefaultAsync(m => m.MaterialId == targetMatId)
                           ?? await _context.RawMaterials.FirstOrDefaultAsync();
            if (material == null)
            {
                ErrorMessage = "Hệ thống chưa có danh mục nguyên liệu. Vui lòng kiểm tra lại.";
                return Back();
            }

            // Giá trần chỉ đọc: luôn lấy từ "Giá Thu mua Nguyên liệu" hiện hành ở server
            if (material.PurchasePrice is not decimal currentPrice || currentPrice <= 0 || currentPrice > PurchasePricing.MaxUnitPrice)
            {
                ErrorMessage = $"Nguyên liệu '{material.MaterialName}' chưa được thiết lập giá thu mua. Vui lòng liên hệ Chủ nhà máy (Owner) thiết lập giá tại mục Giá thu mua Nguyên liệu.";
                return Back();
            }
            var ceilingPriceVal = Math.Round(currentPrice, 0);

            var totalAmountErr = ValidateTotalAmountLimit(parsedPlannedWeight, ceilingPriceVal);
            if (totalAmountErr != null)
            {
                ErrorMessage = totalAmountErr;
                return Back();
            }

            var selectedIds = (assignedStaffIds ?? new List<int>())
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            if (selectedIds.Count == 0 && assignedStaffId.HasValue && assignedStaffId.Value > 0)
            {
                selectedIds.Add(assignedStaffId.Value);
            }
            if (selectedIds.Count == 0)
            {
                ErrorMessage = "Vui lòng chọn ít nhất 1 nhân viên thu mua được phân công.";
                return Back();
            }

            var assignedUsers = await _context.Users
                .Include(u => u.Role)
                .Where(u => selectedIds.Contains(u.UserId) &&
                            u.Status == StatusConstants.Active &&
                            u.Role.RoleName == RoleConstants.PurchasingStaff)
                .ToListAsync();

            if (assignedUsers.Count == 0)
            {
                ErrorMessage = "Nhân viên được phân công phải là nhân viên thu mua (Purchasing Staff) đang hoạt động.";
                return Back();
            }

            var assignmentNotes = assignedUsers
                .Select(u =>
                {
                    var staffNote = Request.Form[$"staffNote_{u.UserId}"].ToString().Trim();
                    return new StaffAssignmentNote
                    {
                        UserId = u.UserId,
                        FullName = u.FullName,
                        Note = string.IsNullOrWhiteSpace(staffNote) ? null : staffNote
                    };
                })
                .ToList();

            var supplier = await _context.Suppliers.FirstOrDefaultAsync(s => s.Status == StatusConstants.Active)
                           ?? await _context.Suppliers.FirstOrDefaultAsync();
            if (supplier == null)
            {
                supplier = new Supplier
                {
                    SupplierName = "Nhà cung cấp tổng hợp",
                    ContactPerson = "Phòng Mua hàng",
                    Phone = "0900000000",
                    Address = "Nhà máy BATT",
                    Status = StatusConstants.Active,
                    CreatedBy = CurrentUserId
                };
                _context.Suppliers.Add(supplier);
                await _context.SaveChangesAsync();
            }

            // Sinh mã phiếu dạng TM-26xxx
            var yearSuffix = (DateTime.Now.Year % 100).ToString("D2");
            var prefix = $"TM-{yearSuffix}";
            var existingCodes = await _context.PurchaseInvoices
                .Where(p => p.InvoiceCode.StartsWith(prefix) || p.InvoiceCode.StartsWith($"INV-20{yearSuffix}-"))
                .Select(p => p.InvoiceCode)
                .ToListAsync();

            int nextSeq = 1;
            foreach (var c in existingCodes)
            {
                if (c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(c.Substring(prefix.Length), out var n1))
                {
                    if (n1 >= nextSeq) nextSeq = n1 + 1;
                }
                else if (c.StartsWith($"INV-20{yearSuffix}-", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(c.Substring($"INV-20{yearSuffix}-".Length), out var n2))
                {
                    if (n2 >= nextSeq) nextSeq = n2 + 1;
                }
            }

            var invoiceCode = $"{prefix}{nextSeq:D3}";
            var totalAmount = Math.Round(parsedPlannedWeight * ceilingPriceVal, 2);

            const string initialStatus = "Approved";
            var baseNote = $"Yêu cầu thu mua - Khối lượng dự kiến: {parsedPlannedWeight:N0} kg, Giá trần: {ceilingPriceVal:N0} VNĐ/kg";
            var fullNote = NoteTags.SetAssignments(baseNote, assignmentNotes);

            var invoice = new PurchaseInvoice
            {
                InvoiceCode = invoiceCode,
                SupplierId = supplier.SupplierId,
                PurchaseDate = DateTime.Now,
                TotalAmount = totalAmount,
                Status = initialStatus,
                CreatedBy = CurrentUserId,
                AssignedTo = assignmentNotes[0].UserId,
                Note = fullNote
            };

            invoice.PurchaseInvoiceDetails.Add(new PurchaseInvoiceDetail
            {
                MaterialId = material.MaterialId,
                Quantity = parsedPlannedWeight,
                UnitPrice = ceilingPriceVal
            });

            _context.PurchaseInvoices.Add(invoice);

            try
            {
                await _context.SaveChangesAsync();
                foreach (var a in assignmentNotes)
                {
                    var personalNoteText = string.IsNullOrWhiteSpace(a.Note) ? "" : $" Ghi chú phân công cho bạn: \"{a.Note}\".";
                    Notifier.Add(
                        _context,
                        a.UserId,
                        $"Yêu cầu thu mua {invoiceCode} mới",
                        $"Bạn được giao yêu cầu thu mua {invoiceCode} ({parsedPlannedWeight:N0} kg - giá trần {ceilingPriceVal:N0} VNĐ/kg).{personalNoteText} Vui lòng liên hệ NCC và tạo phiếu mua hàng.",
                        $"/PurchaseInvoices/Detail?id={invoice.InvoiceId}");
                }
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                ErrorMessage = "Không thể tạo yêu cầu thu mua (có thể trùng mã phiếu). Vui lòng thử lại.";
                return Back();
            }

            var (statusLabel, _) = MapStatus(initialStatus);
            var staffNamesStr = string.Join(", ", assignmentNotes.Select(a => a.FullName));
            SuccessMessage = $"Đã tạo thành công yêu cầu thu mua {invoiceCode} ({parsedPlannedWeight:N0} kg - {ceilingPriceVal:N0} VNĐ/kg) phân công cho: {staffNamesStr}. Trạng thái: {statusLabel}.";
            return Back();
        }

        public async Task<IActionResult> OnPostUpdatePurchasePlanAsync(
            int invoiceId,
            string? plannedWeight,
            List<int>? assignedStaffIds,
            int? assignedStaffId)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            IActionResult Back() => RedirectToPage(new
            {
                SearchTerm,
                StatusFilter,
                StaffFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            var invoice = await _context.PurchaseInvoices
                .Include(p => p.PurchaseReceipts)
                .Include(p => p.PurchaseInvoiceDetails)
                .FirstOrDefaultAsync(p => p.InvoiceId == invoiceId);

            if (invoice == null)
            {
                ErrorMessage = "Không tìm thấy yêu cầu thu mua.";
                return Back();
            }

            var badgeCode = FormatInvoiceBadgeCode(invoice.InvoiceCode, invoice.InvoiceId);
            if (IsInvoiceExpiredByDate(invoice.PurchaseDate) ||
                string.Equals(invoice.Status, "Expired", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage = $"Không thể chỉnh sửa yêu cầu thu mua {badgeCode} vì đã hết hạn.";
                return Back();
            }
            if (invoice.PurchaseReceipts.Any())
            {
                ErrorMessage = $"Không thể chỉnh sửa yêu cầu thu mua {badgeCode} vì nhân viên thu mua đã tạo {invoice.PurchaseReceipts.Count} phiếu mua hàng.";
                return Back();
            }

            if (!TryParsePositiveWeight(plannedWeight, out var parsedPlannedWeight) ||
                parsedPlannedWeight > PurchasePricing.MaxOrderQuantity)
            {
                ErrorMessage = $"Khối lượng cần mua phải lớn hơn 0 và không vượt quá {PurchasePricing.FormatDot(PurchasePricing.MaxOrderQuantity)} kg.";
                return Back();
            }

            var selectedIds = (assignedStaffIds ?? new List<int>())
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            if (selectedIds.Count == 0 && assignedStaffId.HasValue && assignedStaffId.Value > 0)
            {
                selectedIds.Add(assignedStaffId.Value);
            }
            if (selectedIds.Count == 0)
            {
                ErrorMessage = "Vui lòng chọn ít nhất 1 nhân viên thu mua được phân công.";
                return Back();
            }

            var assignedUsers = await _context.Users
                .Include(u => u.Role)
                .Where(u => selectedIds.Contains(u.UserId) &&
                            u.Status == StatusConstants.Active &&
                            u.Role.RoleName == RoleConstants.PurchasingStaff)
                .ToListAsync();

            if (assignedUsers.Count == 0)
            {
                ErrorMessage = "Nhân viên được phân công phải là nhân viên thu mua (Purchasing Staff) đang hoạt động.";
                return Back();
            }

            var assignmentNotes = assignedUsers
                .Select(u =>
                {
                    var staffNote = Request.Form[$"editStaffNote_{u.UserId}"].ToString().Trim();
                    return new StaffAssignmentNote
                    {
                        UserId = u.UserId,
                        FullName = u.FullName,
                        Note = string.IsNullOrWhiteSpace(staffNote) ? null : staffNote
                    };
                })
                .ToList();

            var detail = invoice.PurchaseInvoiceDetails.FirstOrDefault();
            var unitPrice = detail?.UnitPrice ?? CurrentCeilingPrice;
            var totalAmountErr = ValidateTotalAmountLimit(parsedPlannedWeight, unitPrice);
            if (totalAmountErr != null)
            {
                ErrorMessage = totalAmountErr;
                return Back();
            }

            if (detail != null)
            {
                detail.Quantity = parsedPlannedWeight;
            }

            invoice.AssignedTo = assignmentNotes[0].UserId;
            invoice.TotalAmount = Math.Round(parsedPlannedWeight * unitPrice, 2);
            var baseNote = $"Yêu cầu thu mua - Khối lượng dự kiến: {parsedPlannedWeight:N0} kg, Giá trần: {unitPrice:N0} VNĐ/kg";
            invoice.Note = NoteTags.SetAssignments(baseNote, assignmentNotes);

            await _context.SaveChangesAsync();
            var staffNamesStr = string.Join(", ", assignmentNotes.Select(a => a.FullName));
            SuccessMessage = $"Đã cập nhật yêu cầu thu mua {badgeCode} ({parsedPlannedWeight:N0} kg — phân công cho: {staffNamesStr}).";
            return Back();
        }

        public async Task<IActionResult> OnPostDeletePurchasePlanAsync(int invoiceId)
        {
            var check = RequireRole(RoleConstants.Manager);
            if (check != null) return check;

            IActionResult Back() => RedirectToPage(new
            {
                SearchTerm,
                StatusFilter,
                StaffFilter,
                DateFilter,
                PageSize,
                CurrentPage
            });

            var invoice = await _context.PurchaseInvoices
                .Include(p => p.PurchaseReceipts)
                .Include(p => p.PurchaseInvoiceDetails)
                .FirstOrDefaultAsync(p => p.InvoiceId == invoiceId);

            if (invoice == null)
            {
                ErrorMessage = "Không tìm thấy yêu cầu thu mua.";
                return Back();
            }

            var badgeCode = FormatInvoiceBadgeCode(invoice.InvoiceCode, invoice.InvoiceId);
            if (IsInvoiceExpiredByDate(invoice.PurchaseDate) ||
                string.Equals(invoice.Status, "Expired", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage = $"Không thể xóa yêu cầu thu mua {badgeCode} vì đã hết hạn.";
                return Back();
            }
            if (invoice.PurchaseReceipts.Any())
            {
                ErrorMessage = $"Không thể xóa yêu cầu thu mua {badgeCode} vì nhân viên thu mua đã tạo {invoice.PurchaseReceipts.Count} phiếu mua hàng.";
                return Back();
            }

            if (invoice.PurchaseInvoiceDetails.Any())
            {
                _context.PurchaseInvoiceDetails.RemoveRange(invoice.PurchaseInvoiceDetails);
            }
            _context.PurchaseInvoices.Remove(invoice);
            await _context.SaveChangesAsync();

            SuccessMessage = $"Đã xóa yêu cầu thu mua {badgeCode}.";
            return Back();
        }

        private static string? ValidateTotalAmountLimit(decimal weight, decimal unitPrice)
        {
            var totalAmount = Math.Round(weight * unitPrice, 2);
            if (totalAmount <= PurchasePricing.MaxAmount) return null;

            var maxAllowedWeight = unitPrice > 0
                ? Math.Floor(PurchasePricing.MaxAmount / unitPrice)
                : PurchasePricing.MaxOrderQuantity;
            return $"Tổng giá trị dự kiến ({totalAmount:N0} VNĐ = {weight:N0} kg × {unitPrice:N0} VNĐ/kg) vượt quá giới hạn tối đa của hệ thống ({PurchasePricing.MaxAmount:N0} VNĐ). Với đơn giá {unitPrice:N0} VNĐ/kg, khối lượng tối đa cho 1 yêu cầu là {maxAllowedWeight:N0} kg (vui lòng giảm khối lượng hoặc chia nhỏ thành nhiều yêu cầu).";
        }
    }
}

