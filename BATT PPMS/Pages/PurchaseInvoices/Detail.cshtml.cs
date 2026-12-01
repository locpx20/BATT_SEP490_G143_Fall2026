using System.Globalization;
using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    public partial class DetailModel : BasePageModel
    {
        private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".jfif", ".heic" };
        private const long MaxImageBytes = 20 * 1024 * 1024;

        private readonly AppDbContext _context;
        private readonly IWebHostEnvironment _env;

        public DetailModel(AppDbContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        public int InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = string.Empty;
        public string StatusText { get; set; } = string.Empty;
        public string StatusType { get; set; } = "procuring";
        public decimal PlannedQuantity { get; set; }
        public decimal CeilingPrice { get; set; }
        public decimal WeighedTotal { get; set; }
        public decimal InboundRequestedTotal { get; set; }
        public decimal InboundReceivedTotal { get; set; }
        public decimal RemainingQuantity => Math.Max(0m, PlannedQuantity - WeighedTotal);
        public string AssignedName { get; set; } = string.Empty;
        public List<StaffAssignmentNote> StaffAssignments { get; set; } = new();
        public string CreatorName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public bool IsExpired { get; set; }

        public List<PurchaseReceiptViewModel> Receipts { get; set; } = new();
        public List<InboundRequestItemViewModel> InboundRequests { get; set; } = new();
        public List<TimelineEntry> Timeline { get; set; } = new();
        public List<PurchaseSupplierOption> Suppliers { get; set; } = new();
        public List<AssignedInvoiceOption> InvoiceOptions { get; set; } = new();

        public bool CanCreateReceipt { get; set; }
        public bool CanManagerReviewOrder => IsManager;
        public bool IsOwnerView => IsOwner;
        public bool CanCreateInboundRequest => IsPurchasingStaff;

        [TempData]
        public string? SuccessMessage { get; set; }

        [TempData]
        public string? ErrorMessage { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(RoleConstants.Owner, RoleConstants.Manager, RoleConstants.PurchasingStaff);
            if (check != null) return check;

            await IndexModel.ExpirePastDayInvoicesAsync(_context);
            return await LoadAsync(Id) ? Page() : NotFound();
        }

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

        private async Task NotifyManagersAsync(string title, string message, string url)
        {
            var managerIds = await _context.Users
                .Include(u => u.Role)
                .Where(u => u.Status == StatusConstants.Active &&
                            u.Role.RoleName == RoleConstants.Manager)
                .Select(u => u.UserId)
                .ToListAsync();

            foreach (var mgrId in managerIds)
            {
                Notifier.Add(_context, mgrId, title, message, url);
            }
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

        private async Task<bool> LoadAsync(int id)
        {
            var invoice = await _context.PurchaseInvoices
                .AsNoTracking()
                .Include(p => p.CreatedByNavigation)
                .Include(p => p.AssignedToNavigation)
                .Include(p => p.PurchaseInvoiceDetails)
                .Include(p => p.PurchaseReceipts).ThenInclude(r => r.Supplier)
                .Include(p => p.PurchaseReceipts).ThenInclude(r => r.CreatedByNavigation)
                .Include(p => p.PurchaseReceipts).ThenInclude(r => r.InboundRequests)
                .Include(p => p.InboundRequests).ThenInclude(ir => ir.Supplier)
                .Include(p => p.InboundRequests).ThenInclude(ir => ir.CreatedByNavigation)
                .Include(p => p.InboundRequests).ThenInclude(ir => ir.Receipt)
                .FirstOrDefaultAsync(p => p.InvoiceId == id);
            if (invoice == null) return false;

            var isAssignedToMe = NoteTags.IsStaffAssigned(invoice.Note, invoice.AssignedTo, invoice.CreatedBy, CurrentUserId);
            if (IsPurchasingStaff && !isAssignedToMe) return false;

            var receiptIds = invoice.PurchaseReceipts.Select(r => r.ReceiptId).ToList();
            var irIds = invoice.InboundRequests.Select(ir => ir.InboundRequestId).ToList();

            var imports = await _context.RawMaterialImports
                .AsNoTracking()
                .Include(i => i.ImportedByNavigation)
                .Include(i => i.ApprovedByNavigation)
                .Where(i => (i.InboundRequestId.HasValue && irIds.Contains(i.InboundRequestId.Value)) ||
                            (i.ReceiptId.HasValue && receiptIds.Contains(i.ReceiptId.Value)))
                .OrderByDescending(i => i.ImportId)
                .ToListAsync();

            var importByIrId = imports
                .Where(i => i.InboundRequestId.HasValue)
                .GroupBy(i => i.InboundRequestId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var importByReceiptId = imports
                .Where(i => !i.InboundRequestId.HasValue && i.ReceiptId.HasValue)
                .GroupBy(i => i.ReceiptId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            InvoiceId = invoice.InvoiceId;
            InvoiceCode = IndexModel.FormatInvoiceBadgeCode(invoice.InvoiceCode, invoice.InvoiceId);
            PlannedQuantity = invoice.PurchaseInvoiceDetails.Sum(d => d.Quantity);
            CeilingPrice = invoice.PurchaseInvoiceDetails.Select(d => d.UnitPrice).DefaultIfEmpty(0).Max();

            var activeReceipts = invoice.PurchaseReceipts
                .Where(r => r.Status != "Rejected" && r.Status != "OrderRejected")
                .ToList();
            var weighedQty = activeReceipts.Sum(r => r.WeighedQuantity);
            var receivedQty = invoice.InboundRequests.Any()
                ? invoice.InboundRequests.Where(ir => ir.Status == "Received").Sum(ir => ir.DeliveryQuantity)
                : activeReceipts.Where(r => r.Status == "Received").Sum(r => r.WeighedQuantity);

            var (statusText, statusType) = IndexModel.MapStatus(invoice.Status, invoice.PurchaseDate, weighedQty, PlannedQuantity, receivedQty);
            StatusText = statusText;
            StatusType = statusType;

            var fallbackName = invoice.AssignedToNavigation?.FullName ?? invoice.CreatedByNavigation?.FullName;
            StaffAssignments = NoteTags.GetAssignments(invoice.Note, invoice.AssignedTo ?? invoice.CreatedBy, fallbackName);
            AssignedName = StaffAssignments.Count > 0
                ? string.Join(", ", StaffAssignments.Select(a => a.FullName))
                : (fallbackName ?? "—");
            CreatorName = invoice.CreatedByNavigation?.FullName ?? "—";
            CreatedAt = invoice.PurchaseDate;
            ExpiresAt = invoice.PurchaseDate.Date.AddDays(1).AddSeconds(-1);
            IsExpired = IndexModel.IsInvoiceExpiredByDate(invoice.PurchaseDate) ||
                        string.Equals(invoice.Status, "Expired", StringComparison.OrdinalIgnoreCase);

            // BẢNG 1: Danh sách Phiếu mua hàng (Purchase Order - PM-26xxx)
            Receipts = invoice.PurchaseReceipts
                .OrderByDescending(r => r.CreatedAt)
                .ThenByDescending(r => r.ReceiptId)
                .Select(r =>
                {
                    var childIrs = r.InboundRequests
                        .OrderBy(ir => ir.InboundRequestId)
                        .ToList();
                    var reqIrQty = childIrs.Sum(ir => ir.DeliveryQuantity);
                    var recIrQty = childIrs.Where(ir => ir.Status == "Received").Sum(ir => ir.DeliveryQuantity);
                    var (poText, poType) = PurchaseOrderStatus(r.Status, r.WeighedQuantity, reqIrQty, recIrQty, childIrs.Count);

                    return new PurchaseReceiptViewModel
                    {
                        ReceiptId = r.ReceiptId,
                        Code = r.ReceiptCode,
                        SupplierId = r.SupplierId,
                        SupplierName = r.Supplier?.SupplierName ?? "—",
                        Quantity = r.WeighedQuantity,
                        Price = r.ActualPrice,
                        RequestedInboundQuantity = reqIrQty,
                        ReceivedInboundQuantity = recIrQty,
                        InboundRequestCount = childIrs.Count,
                        InboundCodesSummary = childIrs.Count > 0
                            ? string.Join(", ", childIrs.Select(ir => ir.RequestCode))
                            : "Chưa tạo IR",
                        RawStatus = r.Status ?? "PendingOrderApproval",
                        StatusText = poText,
                        StatusType = poType,
                        RejectionReason = r.RejectionReason,
                        ScalePhoto = r.ScalePhotoPath,
                        InvoicePhoto = r.InvoicePhotoPath,
                        CreatedByName = r.CreatedByNavigation?.FullName ?? "—",
                        CreatedAt = r.CreatedAt
                    };
                })
                .ToList();

            WeighedTotal = activeReceipts.Sum(r => r.WeighedQuantity);

            // BẢNG 2: Danh sách Yêu cầu nhập kho (Inbound Request - IR-26xxx)
            InboundRequests = invoice.InboundRequests
                .OrderByDescending(ir => ir.CreatedAt)
                .ThenByDescending(ir => ir.InboundRequestId)
                .Select(ir =>
                {
                    var (irText, irType) = InboundRequestStatus(ir.Status);
                    if (!importByIrId.TryGetValue(ir.InboundRequestId, out var imp))
                    {
                        importByReceiptId.TryGetValue(ir.ReceiptId, out imp);
                    }
                    var impCode = imp != null
                        ? (string.IsNullOrWhiteSpace(imp.ImportCode) ? $"PNK-26{imp.ImportId:D3}" : imp.ImportCode)
                        : null;

                    return new InboundRequestItemViewModel
                    {
                        InboundRequestId = ir.InboundRequestId,
                        RequestCode = ir.RequestCode,
                        ReceiptId = ir.ReceiptId,
                        ReceiptCode = ir.Receipt?.ReceiptCode ?? $"PM-26{ir.ReceiptId:D3}",
                        SupplierId = ir.SupplierId,
                        SupplierName = ir.Supplier?.SupplierName ?? "—",
                        DeliveryQuantity = ir.DeliveryQuantity,
                        ImportedQuantity = imp?.Quantity,
                        UnitPrice = ir.UnitPrice,
                        LicensePlate = ir.LicensePlate,
                        DriverName = ir.DriverName,
                        DeliveryTime = ir.DeliveryTime.ToString("HH:mm dd/MM/yyyy"),
                        Note = ir.Note,
                        RawStatus = ir.Status ?? "WaitWarehouse",
                        StatusText = irText,
                        StatusType = irType,
                        RejectionReason = ir.RejectionReason,
                        ScalePhoto = !string.IsNullOrWhiteSpace(ir.ScalePhotoPath)
                            ? ir.ScalePhotoPath!
                            : (ir.Receipt?.ScalePhotoPath ?? string.Empty),
                        InvoicePhoto = !string.IsNullOrWhiteSpace(ir.InvoicePhotoPath)
                            ? ir.InvoicePhotoPath
                            : ir.Receipt?.InvoicePhotoPath,
                        CreatedByName = ir.CreatedByNavigation?.FullName ?? "—",
                        CreatedAt = ir.CreatedAt,
                        ImportId = imp?.ImportId,
                        ImportCode = impCode,
                        ImportStatus = imp?.Status,
                        ImportedByName = imp?.ImportedByNavigation?.FullName,
                        ImportDate = imp?.ImportDate,
                        ApprovedByName = imp?.ApprovedByNavigation?.FullName,
                        ApprovedAt = imp?.ApprovedAt
                    };
                })
                .ToList();

            InboundRequestedTotal = InboundRequests.Sum(ir => ir.DeliveryQuantity);
            InboundReceivedTotal = InboundRequests
                .Where(ir => ir.RawStatus == "Received")
                .Sum(ir => ir.ImportedQuantity ?? ir.DeliveryQuantity);

            Timeline = Receipts
                .Select(r => new TimelineEntry { At = r.CreatedAt, Text = $"{r.CreatedByName} tạo phiếu mua hàng {r.Code} ({r.Quantity:N0} kg — {r.StatusText})" })
                .Concat(InboundRequests.Select(ir => new TimelineEntry
                {
                    At = ir.CreatedAt,
                    Text = $"{ir.CreatedByName} tạo yêu cầu nhập kho {ir.RequestCode} từ {ir.ReceiptCode} ({ir.DeliveryQuantity:N0} kg · Xe {ir.LicensePlate} — {ir.StatusText})"
                }))
                .Append(new TimelineEntry { At = invoice.PurchaseDate, Text = $"{CreatorName} tạo yêu cầu thu mua {InvoiceCode}" })
                .OrderByDescending(t => t.At)
                .ToList();

            CanCreateReceipt = !IsExpired &&
                               invoice.Status != "Rejected" &&
                               IsPurchasingStaff &&
                               isAssignedToMe;

            Suppliers = await _context.Suppliers.AsNoTracking()
                .Where(s => s.Status == StatusConstants.Active)
                .OrderBy(s => s.SupplierName)
                .Select(s => new PurchaseSupplierOption { SupplierId = s.SupplierId, Name = s.SupplierName })
                .ToListAsync();

            var today = DateTime.Today;
            var allTodayInvoices = await _context.PurchaseInvoices.AsNoTracking()
                .Where(p => p.Status != "Rejected" && p.Status != "Expired" && p.PurchaseDate >= today)
                .OrderByDescending(p => p.InvoiceId)
                .ToListAsync();
            if (IsPurchasingStaff)
            {
                allTodayInvoices = allTodayInvoices
                    .Where(p => NoteTags.IsStaffAssigned(p.Note, p.AssignedTo, p.CreatedBy, CurrentUserId))
                    .ToList();
            }

            InvoiceOptions = allTodayInvoices
                .Select(p => new AssignedInvoiceOption
                {
                    InvoiceId = p.InvoiceId,
                    Code = IndexModel.FormatInvoiceBadgeCode(p.InvoiceCode, p.InvoiceId)
                })
                .ToList();

            if (!IsExpired && InvoiceOptions.All(o => o.InvoiceId != InvoiceId))
            {
                InvoiceOptions.Insert(0, new AssignedInvoiceOption
                {
                    InvoiceId = InvoiceId,
                    Code = InvoiceCode
                });
            }

            return true;
        }

        public static (string Text, string Type) PurchaseOrderStatus(
            string? status,
            decimal orderQty,
            decimal requestedIrQty,
            decimal receivedIrQty,
            int irCount)
        {
            var s = status ?? "PendingOrderApproval";
            if (s == "PendingOrderApproval")
                return ("Chờ duyệt đơn", "pending");
            if (s == "OrderRejected" || s == "Rejected")
                return ("Từ chối đơn", "rejected");
            if (s == "Received" || (orderQty > 0 && receivedIrQty >= orderQty))
                return ("Đã nhập kho đủ", "received");

            if (irCount == 0)
                return ("Đã duyệt — Chờ tạo IR", "warehouse");
            if (orderQty > 0 && requestedIrQty < orderQty)
                return ($"Đang giao ({irCount} IR · {requestedIrQty:N0}/{orderQty:N0} kg)", "warehouse");
            return ($"Đã tạo đủ IR ({irCount} đợt)", "completed");
        }

        public static (string Text, string Type) InboundRequestStatus(string? status) => (status ?? "WaitWarehouse") switch
        {
            "WaitWarehouse" or "Pending" => ("Chờ nhập kho", "warehouse"),
            "WaitManagerApproval" => ("Chờ duyệt PNK", "pending"),
            "ImportRejected" => ("Từ chối PNK", "rejected"),
            "Received" => ("Đã nhập kho", "received"),
            _ => ("Chờ nhập kho", "warehouse")
        };

        public static (string Text, string Type) ReceiptStatus(string? status) => (status ?? "PendingOrderApproval") switch
        {
            "PendingOrderApproval" => ("Chờ duyệt đơn", "pending"),
            "OrderApproved" => ("Chờ gửi kho", "warehouse"),
            "OrderRejected" => ("Từ chối đơn", "rejected"),
            "WaitWarehouse" or "Pending" => ("Chờ nhập kho", "warehouse"),
            "WaitManagerApproval" => ("Chờ duyệt PNK", "pending"),
            "ImportRejected" => ("Từ chối PNK", "rejected"),
            "Received" => ("Đã nhập kho", "received"),
            "Rejected" => ("Đã từ chối", "rejected"),
            _ => ("Chờ duyệt", "pending")
        };
    }
}
