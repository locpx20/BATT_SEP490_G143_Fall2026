using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    public partial class IndexModel : BasePageModel
    {
        private readonly AppDbContext _context;

        public IndexModel(AppDbContext context)
        {
            _context = context;
        }

        [BindProperty(SupportsGet = true)]
        public string? SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? StatusFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? StaffFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? DateFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public int PageSize { get; set; } = 10;

        [BindProperty(SupportsGet = true)]
        public int CurrentPage { get; set; } = 1;

        public int TotalItems { get; set; }
        public int TotalPages => PageSize > 0 ? Math.Max(1, (int)Math.Ceiling((double)TotalItems / PageSize)) : 1;
        public int DisplayFrom => TotalItems == 0 ? 0 : ((CurrentPage - 1) * PageSize + 1);
        public int DisplayTo => Math.Min(CurrentPage * PageSize, TotalItems);

        public List<PurchaseOrderItemViewModel> Orders { get; set; } = new();
        public List<PurchaseOrderItemViewModel> ActiveAssignedInvoices { get; set; } = new();
        public List<PurchasingStaffOption> PurchasingStaffs { get; set; } = new();
        public List<PurchaseMaterialOption> Materials { get; set; } = new();
        public List<PurchaseSupplierOption> ActiveSuppliers { get; set; } = new();

        public decimal CurrentCeilingPrice { get; set; } = 900;
        public int DefaultMaterialId { get; set; }
        public string DefaultMaterialName { get; set; } = "Mùn cưa cao su & Keo";

        // Chỉ Manager mới có quyền tạo / sửa / xóa Yêu cầu thu mua; Owner chỉ xem danh sách Yêu cầu thu mua.
        public bool CanCreateOrder => IsManager;
        public bool CanCreateSubReceipt => IsPurchasingStaff;

        [TempData]
        public string? SuccessMessage { get; set; }

        [TempData]
        public string? ErrorMessage { get; set; }

        private const string DefaultMaterialType = "Mùn cưa cao su & Keo";

        private static decimal QuantityOf(PurchaseInvoice p) =>
            p.PurchaseInvoiceDetails.Sum(d => d.Quantity);

        private static string MaterialTypeOf(PurchaseInvoice p)
        {
            var names = p.PurchaseInvoiceDetails
                .Select(d => d.Material?.MaterialName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .ToList();
            return names.Count > 0 ? string.Join(", ", names) : DefaultMaterialType;
        }

        private static decimal UnitPriceOf(PurchaseInvoice p)
        {
            var qty = QuantityOf(p);
            return qty > 0 ? Math.Round(p.PurchaseInvoiceDetails.Sum(d => d.Quantity * d.UnitPrice) / qty, 0) : 0;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(RoleConstants.Owner, RoleConstants.Manager, RoleConstants.PurchasingStaff);
            if (check != null) return check;

            if (PageSize <= 0) PageSize = 10;
            if (CurrentPage <= 0) CurrentPage = 1;

            await LoadDataAsync();
            return Page();
        }

        private async Task LoadDataAsync()
        {
            // 1. Tải danh sách nguyên liệu và giá thu mua hiện hành
            Materials = await _context.RawMaterials
                .AsNoTracking()
                .OrderBy(m => m.MaterialName)
                .Select(m => new PurchaseMaterialOption
                {
                    MaterialId = m.MaterialId,
                    Name = m.MaterialName,
                    Unit = m.Unit,
                    Price = m.PurchasePrice
                })
                .ToListAsync();

            var defaultMat = Materials.FirstOrDefault(m => m.Price.HasValue && m.Price > 0)
                             ?? Materials.FirstOrDefault();
            if (defaultMat != null)
            {
                DefaultMaterialId = defaultMat.MaterialId;
                DefaultMaterialName = defaultMat.Name;
                CurrentCeilingPrice = defaultMat.Price ?? 900;
            }

            // 2. Tải danh sách nhà cung cấp đang hoạt động
            ActiveSuppliers = await _context.Suppliers
                .AsNoTracking()
                .Where(s => s.Status == StatusConstants.Active)
                .OrderBy(s => s.SupplierName)
                .Select(s => new PurchaseSupplierOption { SupplierId = s.SupplierId, Name = s.SupplierName })
                .ToListAsync();

            // 3. Tải danh sách nhân viên thu mua để gán và lọc
            PurchasingStaffs = await _context.Users
                .Include(u => u.Role)
                .AsNoTracking()
                .Where(u => u.Status == StatusConstants.Active &&
                            u.Role.RoleName == RoleConstants.PurchasingStaff)
                .OrderBy(u => u.FullName)
                .Select(u => new PurchasingStaffOption
                {
                    UserId = u.UserId,
                    FullName = u.FullName,
                    Phone = u.Phone ?? string.Empty,
                    RoleName = u.Role.RoleName
                })
                .ToListAsync();

            // 4. Tự động chuyển các phiếu tổng quá hạn (hết ngày lập phiếu) sang trạng thái Expired
            await ExpirePastDayInvoicesAsync(_context);

            // 5. Lấy toàn bộ phiếu thu mua
            var allInvoices = await _context.PurchaseInvoices
                .Include(p => p.Supplier)
                .Include(p => p.CreatedByNavigation)
                .Include(p => p.AssignedToNavigation)
                .Include(p => p.PurchaseReceipts)
                .Include(p => p.InboundRequests)
                .Include(p => p.PurchaseInvoiceDetails)
                    .ThenInclude(d => d.Material)
                .AsNoTracking()
                .ToListAsync();

            // Nhân viên thu mua chỉ thấy các phiếu tổng được giao cho mình (hỗ trợ giao nhiều nhân viên)
            if (IsPurchasingStaff)
            {
                allInvoices = allInvoices
                    .Where(p => NoteTags.IsStaffAssigned(p.Note, p.AssignedTo, p.CreatedBy, CurrentUserId))
                    .ToList();
                ActiveAssignedInvoices = allInvoices
                    .Where(p => !IsInvoiceExpiredByDate(p.PurchaseDate) && p.Status != "Expired" && p.Status != "Rejected")
                    .OrderByDescending(p => p.InvoiceId)
                    .Select(p => new PurchaseOrderItemViewModel
                    {
                        InvoiceId = p.InvoiceId,
                        InvoiceCode = FormatInvoiceBadgeCode(p.InvoiceCode, p.InvoiceId),
                        PlannedQuantity = QuantityOf(p),
                        WeighedQuantity = p.PurchaseReceipts.Where(r => r.Status != "Rejected").Sum(r => r.WeighedQuantity),
                        UnitPrice = UnitPriceOf(p)
                    })
                    .Where(p => p.WeighedQuantity < p.PlannedQuantity)
                    .ToList();
            }

            // Lọc theo ngày
            var filtered = allInvoices.AsEnumerable();
            var now = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(DateFilter) && DateFilter != "all")
            {
                if (DateFilter == "today")
                {
                    var today = now.Date;
                    filtered = filtered.Where(p => p.PurchaseDate.Date == today);
                }
                else if (DateFilter == "week")
                {
                    var startOfWeek = now.Date.AddDays(-(int)now.DayOfWeek + (int)DayOfWeek.Monday);
                    filtered = filtered.Where(p => p.PurchaseDate >= startOfWeek);
                }
                else if (DateFilter == "month")
                {
                    var startOfMonth = new DateTime(now.Year, now.Month, 1);
                    filtered = filtered.Where(p => p.PurchaseDate >= startOfMonth);
                }
            }

            // Lọc theo nhân viên thu mua
            if (StaffFilter.HasValue && StaffFilter.Value > 0)
            {
                filtered = filtered.Where(p => NoteTags.IsStaffAssigned(p.Note, p.AssignedTo, p.CreatedBy, StaffFilter.Value));
            }

            // Lọc theo trạng thái
            if (!string.IsNullOrWhiteSpace(StatusFilter) && StatusFilter != "all")
            {
                var sf = StatusFilter.Trim().ToLowerInvariant();
                filtered = filtered.Where(p =>
                {
                    var plannedQty = QuantityOf(p);
                    var activeReceipts = p.PurchaseReceipts.Where(r => r.Status != "Rejected" && r.Status != "OrderRejected").ToList();
                    var weighedQty = activeReceipts.Sum(r => r.WeighedQuantity);
                    var receivedQty = p.InboundRequests.Any()
                        ? p.InboundRequests.Where(ir => ir.Status == "Received").Sum(ir => ir.DeliveryQuantity)
                        : activeReceipts.Where(r => r.Status == "Received").Sum(r => r.WeighedQuantity);
                    var (_, type) = MapStatus(p.Status, p.PurchaseDate, weighedQty, plannedQty, receivedQty);
                    if (sf == "received" || sf == "completed")
                        return type == "received" || type == "completed";
                    return type == sf || (p.Status != null && p.Status.ToLowerInvariant() == sf);
                });
            }

            // Lọc theo từ khóa tìm kiếm
            if (!string.IsNullOrWhiteSpace(SearchTerm))
            {
                var term = SearchTerm.Trim().ToLowerInvariant();
                filtered = filtered.Where(p =>
                    p.InvoiceCode.ToLowerInvariant().Contains(term) ||
                    FormatInvoiceBadgeCode(p.InvoiceCode, p.InvoiceId).ToLowerInvariant().Contains(term) ||
                    (p.Supplier?.SupplierName != null && p.Supplier.SupplierName.ToLowerInvariant().Contains(term)) ||
                    MaterialTypeOf(p).ToLowerInvariant().Contains(term) ||
                    (p.CreatedByNavigation?.FullName != null && p.CreatedByNavigation.FullName.ToLowerInvariant().Contains(term)) ||
                    (NoteTags.Plain(p.Note) != null && NoteTags.Plain(p.Note)!.ToLowerInvariant().Contains(term))
                );
            }

            var mappedList = filtered
                .OrderByDescending(p => p.PurchaseDate)
                .ThenByDescending(p => p.InvoiceId)
                .Select(p =>
                {
                    var plannedQty = QuantityOf(p);
                    var activeReceipts = p.PurchaseReceipts.Where(r => r.Status != "Rejected" && r.Status != "OrderRejected").ToList();
                    decimal weighedQty = activeReceipts.Sum(r => r.WeighedQuantity);
                    decimal receivedQty = p.InboundRequests.Any()
                        ? p.InboundRequests.Where(ir => ir.Status == "Received").Sum(ir => ir.DeliveryQuantity)
                        : activeReceipts.Where(r => r.Status == "Received").Sum(r => r.WeighedQuantity);
                    var (dispStatus, badgeType) = MapStatus(p.Status, p.PurchaseDate, weighedQty, plannedQty, receivedQty);

                    var badgeCode = FormatInvoiceBadgeCode(p.InvoiceCode, p.InvoiceId);
                    var fallbackName = p.AssignedToNavigation?.FullName ?? p.CreatedByNavigation?.FullName;
                    var staffList = NoteTags.GetAssignments(p.Note, p.AssignedTo ?? p.CreatedBy, fallbackName);
                    var assignedNames = staffList.Count > 0
                        ? string.Join(", ", staffList.Select(a => a.FullName))
                        : (fallbackName ?? "Chưa phân công");

                    return new PurchaseOrderItemViewModel
                    {
                        InvoiceId = p.InvoiceId,
                        InvoiceCode = badgeCode,
                        SupplierId = p.SupplierId,
                        SupplierName = p.Supplier?.SupplierName ?? "Nhà cung cấp tổng hợp",
                        SupplierPhone = p.Supplier?.Phone,
                        SupplierAddress = p.Supplier?.Address,
                        RawMaterialType = MaterialTypeOf(p),
                        PurchaseDate = p.PurchaseDate,
                        PlannedQuantity = plannedQty,
                        WeighedQuantity = weighedQty,
                        ReceiptCount = p.PurchaseReceipts.Count,
                        UnitPrice = UnitPriceOf(p),
                        TotalAmount = p.TotalAmount,
                        CreatedByStaffId = p.AssignedTo ?? p.CreatedBy,
                        CreatedByName = assignedNames,
                        StaffAssignments = staffList,
                        Status = p.Status ?? "Pending",
                        StatusDisplayName = dispStatus,
                        StatusBadgeType = badgeType,
                        Note = NoteTags.Plain(p.Note),
                        RejectionReason = NoteTags.Get(p.Note, NoteTags.Rejected)
                    };
                })
                .ToList();

            TotalItems = mappedList.Count;
            if (CurrentPage > TotalPages) CurrentPage = TotalPages;
            if (CurrentPage < 1) CurrentPage = 1;

            Orders = mappedList
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .ToList();
        }

        public static string FormatInvoiceBadgeCode(string? code, int id)
        {
            if (string.IsNullOrWhiteSpace(code))
                return $"TM-26{id:D3}";

            if (code.StartsWith("TM-", StringComparison.OrdinalIgnoreCase))
                return code.ToUpperInvariant();

            if (code.StartsWith("INV-", StringComparison.OrdinalIgnoreCase))
            {
                var parts = code.Split('-');
                if (parts.Length >= 3 && int.TryParse(parts[parts.Length - 1], out var seq))
                {
                    return $"TM-26{seq:D3}";
                }
            }

            return code;
        }

        public static bool IsInvoiceExpiredByDate(DateTime purchaseDate) =>
            purchaseDate.Date < DateTime.Today;

        public static async Task ExpirePastDayInvoicesAsync(AppDbContext context)
        {
            var today = DateTime.Today;
            var invoices = await context.PurchaseInvoices
                .Include(p => p.PurchaseInvoiceDetails)
                .Include(p => p.PurchaseReceipts)
                .Include(p => p.InboundRequests)
                .Where(p => p.Status != "Rejected")
                .ToListAsync();

            var changed = false;
            foreach (var inv in invoices)
            {
                var plannedQty = inv.PurchaseInvoiceDetails.Sum(d => d.Quantity);
                var activeReceipts = inv.PurchaseReceipts.Where(r => r.Status != "Rejected" && r.Status != "OrderRejected").ToList();
                var weighedQty = activeReceipts.Sum(r => r.WeighedQuantity);
                var receivedQty = inv.InboundRequests.Any()
                    ? inv.InboundRequests.Where(ir => ir.Status == "Received").Sum(ir => ir.DeliveryQuantity)
                    : activeReceipts.Where(r => r.Status == "Received").Sum(r => r.WeighedQuantity);

                string targetStatus;
                if (plannedQty > 0 && receivedQty >= plannedQty)
                {
                    targetStatus = "Received";
                }
                else if (plannedQty > 0 && weighedQty >= plannedQty)
                {
                    targetStatus = "Completed";
                }
                else if (inv.PurchaseDate.Date < today)
                {
                    targetStatus = "Expired";
                }
                else
                {
                    targetStatus = string.IsNullOrWhiteSpace(inv.Status) || inv.Status == "Completed" || inv.Status == "Received" || inv.Status == "Expired"
                        ? "Approved"
                        : inv.Status;
                }

                if (!string.Equals(inv.Status, targetStatus, StringComparison.OrdinalIgnoreCase))
                {
                    inv.Status = targetStatus;
                    changed = true;
                }
            }

            if (changed)
            {
                await context.SaveChangesAsync();
            }
        }

        public static (string DisplayName, string BadgeType) MapStatus(
            string? status,
            DateTime? purchaseDate = null,
            decimal weighedQty = 0m,
            decimal plannedQty = 0m,
            decimal receivedQty = 0m)
        {
            var s = (status ?? "").Trim().ToLowerInvariant();
            if (s == "rejected" || s.Contains("từ chối"))
            {
                return ("Đã từ chối", "rejected");
            }
            if ((plannedQty > 0 && receivedQty >= plannedQty) || s == "received" || s.Contains("nhập kho"))
            {
                return ("Đã nhập kho", "received");
            }
            if ((plannedQty > 0 && weighedQty >= plannedQty) || s == "completed" || s.Contains("hoàn thành") || s.Contains("đủ"))
            {
                return ("Đã thu mua đủ", "completed");
            }
            if (s == "expired" || s.Contains("hết hạn") || (purchaseDate.HasValue && IsInvoiceExpiredByDate(purchaseDate.Value)))
            {
                return ("Đã hết hạn", "expired");
            }
            if (s == "pending" || s == "submitted" || s == "waitownerapproval" || s.Contains("chờ") || s.Contains("owner"))
            {
                return ("Chờ Owner duyệt giá trần", "wait_approval");
            }
            return ("Đang thu mua", "procuring");
        }
    }
}
