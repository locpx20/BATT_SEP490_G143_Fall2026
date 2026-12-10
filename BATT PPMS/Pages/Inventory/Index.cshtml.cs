using BATT_PPMS.Data;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace BATT_PPMS.Pages.Inventory
{
    public partial class IndexModel : BasePageModel
    {
        private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".jfif", ".heic" };
        private const long MaxImageBytes = 20 * 1024 * 1024;

        private readonly AppDbContext _context;
        private readonly IWebHostEnvironment _env;

        public IndexModel(AppDbContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        [BindProperty(SupportsGet = true)]
        public string Tab { get; set; } = "raw";

        [BindProperty(SupportsGet = true)]
        public string ViewMode { get; set; } = "requests"; // requests | imports

        [BindProperty(SupportsGet = true)]
        public string? SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateOnly? ProductionDateFilter { get; set; }

        public string? ProductionDateInput => ProductionDateFilter?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public bool InvalidProductionDateFilter =>
            ModelState.TryGetValue(nameof(ProductionDateFilter), out var state) && state.Errors.Count > 0;

        [BindProperty(SupportsGet = true)]
        public string? StockGrade { get; set; }

        public FinishedStockTotal TotalFinishedStock { get; private set; } = new(0, 0);
        public FinishedStockTotal StockA { get; private set; } = new(0, 0);
        public FinishedStockTotal StockB { get; private set; } = new(0, 0);
        public bool CanViewFinishedQcImage => IsWarehouseStaff || IsManager || IsOwner;

        [BindProperty(SupportsGet = true)]
        public int PageNumber { get; set; } = 1;

        [BindProperty(SupportsGet = true)]
        public string? StatusFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? SupplierFilter { get; set; }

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

        public List<RawMaterial> Materials { get; set; } = new();
        public List<FinishedStockLot> Batches { get; private set; } = [];
        public PageWindow Pagination { get; set; } = new(0, 1);

        public List<WarehouseReceiptRowViewModel> Receipts { get; set; } = new();
        public List<WarehouseReceiptRowViewModel> PendingInboundRequests { get; set; } = new();
        public List<RawMaterialImportRowViewModel> ImportTickets { get; set; } = new();
        public int TotalRequestsCount { get; set; }
        public int TotalImportsCount { get; set; }
        public List<SupplierFilterOption> Suppliers { get; set; } = new();
        public string NextSuggestedImportCode { get; set; } = string.Empty;

        // KPI
        public decimal TotalRawInventoryKg { get; set; }
        public int PendingWarehouseCount { get; set; }
        public int WaitingManagerApprovalCount { get; set; }
        public int ReceivedReceiptsCount { get; set; }
        public decimal TotalWeighedKg { get; set; }

        // Yêu cầu nhập kho (IR -> Lập PNK) chỉ có Warehouse Staff mới được xử lý; Phiếu nhập kho (PNK) chỉ có Manager mới được duyệt.
        public bool CanWarehouseConfirm => IsWarehouseStaff;
        public bool CanManagerApprove => IsManager;

        [TempData]
        public string? SuccessMessage { get; set; }

        [TempData]
        public string? ErrorMessage { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(
                RoleConstants.WarehouseStaff,
                RoleConstants.Manager,
                RoleConstants.Owner,
                RoleConstants.PurchasingStaff);
            if (check != null) return check;

            if (IsWarehouseStaff && Request.Query.ContainsKey("UsageStatusFilter"))
                return RedirectToPage("/Warehouse/Consumption", new { StatusFilter = Request.Query["UsageStatusFilter"].ToString(), pageNumber = Request.Query["usagePageNumber"].ToString() });
            // Nhân viên thu mua chỉ được xem Kho nguyên liệu thô (chỉ đọc, không xem Kho thành phẩm)
            if (IsPurchasingStaff || Tab != "finished") Tab = "raw";

            if (Tab == "finished")
            {
                await LoadFinishedStockAsync(HttpContext.RequestAborted);
                if (IsWarehouseStaff)
                    await WarehouseNavigationNotices.OpenAsync(_context, CurrentUserId, WarehouseNavigationNotice.FinishedStock, HttpContext.RequestAborted);
                return Page();
            }

            if (PageSize <= 0) PageSize = 10;
            if (CurrentPage <= 0) CurrentPage = 1;

            Materials = await _context.RawMaterials.AsNoTracking()
                .OrderBy(x => x.MaterialName)
                .ThenBy(x => x.MaterialId)
                .ToListAsync();

            await LoadDataAsync();
            return Page();
        }

        private async Task LoadFinishedStockAsync(CancellationToken cancellationToken)
        {
            StockGrade = StockGrade is "A" or "B" ? StockGrade : null;
            var gradedLots = from request in _context.ProductionQualityRequests.AsNoTracking()
                             join result in _context.ProductionQcResults on request.RequestId equals result.RequestId
                             where request.Inspection.Status == "Completed" && request.Inspection.Result == "Pass"
                             select new { request.Inspection.BatchId, request.RequestId, result.Grade };
            var latestResults = gradedLots.GroupBy(x => x.BatchId).Select(group => group.Max(x => x.RequestId));
            var latestGrades = gradedLots.Where(x => latestResults.Contains(x.RequestId));
            var receivedReceipts = from stockReceipt in _context.FinishedGoodsReceipts.AsNoTracking()
                                   where stockReceipt.ReceivedAt != null && stockReceipt.ActualQuantity > 0
                                       && (stockReceipt.Status == "Received" || stockReceipt.Status == "AwaitingStaffConfirmation")
                                   select new { stockReceipt.QualityRequest.Inspection.BatchId, stockReceipt.ReceiptId, stockReceipt.StorageGrade };
            var latestReceiptIds = receivedReceipts.GroupBy(x => x.BatchId).Select(group => group.Max(x => x.ReceiptId));
            var latestStorageGrades = receivedReceipts.Where(x => latestReceiptIds.Contains(x.ReceiptId));
            var stock = from batch in _context.FinishedGoodBatches.AsNoTracking()
                        where batch.Status == "In Stock"
                        join grade in latestGrades on batch.BatchId equals grade.BatchId into grades
                        from grade in grades.DefaultIfEmpty()
                        join receipt in latestStorageGrades on batch.BatchId equals receipt.BatchId into stockReceiptGroup
                        from receipt in stockReceiptGroup.DefaultIfEmpty()
                        select new FinishedStockLot
                        {
                            BatchId = batch.BatchId,
                            Lot = batch.BagNumber,
                            ProductionDate = batch.ProductionDate,
                            StockKg = batch.Quantity,
                            Grade = receipt.StorageGrade ?? grade.Grade
                        };

            var totals = await stock.Where(x => x.StockKg > 0).GroupBy(x => x.Grade)
                .Select(group => new { Grade = group.Key, Kg = group.Sum(x => x.StockKg), Lots = group.Count() })
                .ToListAsync(cancellationToken);
            TotalFinishedStock = new(totals.Sum(x => x.Kg), totals.Sum(x => x.Lots));
            var gradeA = totals.Find(x => x.Grade == "A");
            var gradeB = totals.Find(x => x.Grade == "B");
            StockA = new(gradeA?.Kg ?? 0, gradeA?.Lots ?? 0);
            StockB = new(gradeB?.Kg ?? 0, gradeB?.Lots ?? 0);

            var query = stock;
            if (StockGrade != null)
                query = query.Where(x => x.Grade == StockGrade);
            if (InvalidProductionDateFilter)
                query = query.Where(x => false);
            else if (ProductionDateFilter is { } productionDate)
                query = query.Where(x => x.ProductionDate == productionDate);

            Pagination = new(await query.CountAsync(cancellationToken), PageWindow.ReadRequestedPage(Request.Query, PageNumber));
            Batches = await query.OrderByDescending(x => x.ProductionDate).ThenByDescending(x => x.BatchId)
                .Skip(Pagination.Offset).Take(Pagination.PageSize).ToListAsync(cancellationToken);
            if (Batches.Count == 0)
                return;

            var batchIds = Batches.Select(x => x.BatchId).ToArray();
            var receipts = await _context.FinishedGoodsReceipts.AsNoTracking()
                .Where(r => batchIds.Contains(r.QualityRequest.Inspection.BatchId)
                    && r.ReceivedAt != null && r.ActualQuantity > 0
                    && (r.Status == "Received" || r.Status == "AwaitingStaffConfirmation"))
                .OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.ReceiptId)
                .Select(r => new
                {
                    r.QualityRequest.Inspection.BatchId,
                    Receipt = new FinishedStockReceipt(r.ReceiptId, r.QualityRequestId, r.ReceivedAt,
                        r.ActualQuantity, r.Receiver == null ? null : r.Receiver.FullName, r.DiscrepancyNote,
                        r.QualityRequest.ResultImage != null)
                }).ToListAsync(cancellationToken);
            var latestReceipts = receipts.GroupBy(x => x.BatchId).ToDictionary(group => group.Key, group => group.First().Receipt);
            foreach (var batch in Batches)
                batch.Receipt = latestReceipts.GetValueOrDefault(batch.BatchId);
        }

        private async Task LoadDataAsync()
        {
            TotalRawInventoryKg = await _context.RawMaterials
                .AsNoTracking()
                .SumAsync(m => (decimal?)m.CurrentQuantity) ?? 0m;

            Suppliers = await _context.Suppliers
                .AsNoTracking()
                .OrderBy(s => s.SupplierName)
                .Select(s => new SupplierFilterOption
                {
                    SupplierId = s.SupplierId,
                    Name = s.SupplierName
                })
                .ToListAsync();

            var allImports = await _context.RawMaterialImports
                .AsNoTracking()
                .Include(i => i.Material)
                .Include(i => i.Supplier)
                .Include(i => i.ImportedByNavigation)
                .Include(i => i.ApprovedByNavigation)
                .Include(i => i.InboundRequest)
                .Include(i => i.Receipt)
                    .ThenInclude(r => r!.Invoice)
                .OrderByDescending(i => i.ImportDate)
                .ThenByDescending(i => i.ImportId)
                .ToListAsync();

            var importByIrId = allImports
                .Where(i => i.InboundRequestId.HasValue)
                .GroupBy(i => i.InboundRequestId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var importByReceiptId = allImports
                .Where(i => !i.InboundRequestId.HasValue && i.ReceiptId.HasValue)
                .GroupBy(i => i.ReceiptId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var mappedImports = allImports.Select(i =>
            {
                var st = (i.Status ?? "Pending").Trim();
                var (stText, stType) = st switch
                {
                    "Approved" => ("Đã duyệt", "received"),
                    "Rejected" => ("Từ chối PNK", "rejected"),
                    _ => ("Chờ duyệt", "warehouse")
                };

                var invCode = i.Receipt?.Invoice != null
                    ? BATT_PPMS.Pages.PurchaseInvoices.IndexModel.FormatInvoiceBadgeCode(i.Receipt.Invoice.InvoiceId > 0 ? i.Receipt.Invoice.InvoiceCode : null, i.Receipt.Invoice.InvoiceId)
                    : "—";

                var irObj = i.InboundRequest;
                var irCode = irObj != null
                    ? irObj.RequestCode
                    : (i.ReceiptId.HasValue ? $"IR-26{i.ReceiptId.Value:D3}" : "—");

                var delivery = (irObj == null && i.Receipt != null)
                    ? NoteTags.GetInboundDelivery(i.Receipt.Invoice?.Note, i.Receipt.ReceiptId)
                    : null;

                return new RawMaterialImportRowViewModel
                {
                    ImportId = i.ImportId,
                    ImportCode = string.IsNullOrWhiteSpace(i.ImportCode) ? $"PNK-26{i.ImportId:D3}" : i.ImportCode!,
                    InboundRequestId = i.InboundRequestId,
                    RequestCode = irCode,
                    ReceiptId = i.ReceiptId ?? irObj?.ReceiptId,
                    ReceiptCode = i.Receipt?.ReceiptCode ?? "—",
                    InvoiceCode = invCode,
                    MaterialName = i.Material?.MaterialName ?? "Nguyên liệu thô",
                    SupplierId = i.SupplierId,
                    SupplierName = i.Supplier?.SupplierName ?? "—",
                    Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice,
                    ImportDate = i.ImportDate,
                    ImportedByName = i.ImportedByNavigation?.FullName ?? "—",
                    Status = st,
                    StatusText = stText,
                    StatusType = stType,
                    ApprovedByName = i.ApprovedByNavigation?.FullName,
                    ApprovedAt = i.ApprovedAt,
                    Note = i.Note,
                    RejectionReason = irObj?.RejectionReason ?? i.Receipt?.RejectionReason,
                    LicensePlate = irObj?.LicensePlate ?? delivery?.LicensePlate,
                    DriverName = irObj?.DriverName ?? delivery?.DriverName,
                    DeliveryTime = irObj != null ? irObj.DeliveryTime.ToString("HH:mm dd/MM/yyyy") : delivery?.DeliveryTime,
                    ScalePhotoPath = !string.IsNullOrWhiteSpace(irObj?.ScalePhotoPath)
                        ? irObj.ScalePhotoPath
                        : i.Receipt?.ScalePhotoPath,
                    InvoicePhotoPath = !string.IsNullOrWhiteSpace(irObj?.InvoicePhotoPath)
                        ? irObj.InvoicePhotoPath
                        : i.Receipt?.InvoicePhotoPath
                };
            }).ToList();

            TotalImportsCount = mappedImports.Count;

            // Tải danh sách Yêu cầu nhập kho (InboundRequest: IR-26xxx) từ bảng riêng InboundRequest
            var allInboundRequests = await _context.InboundRequests
                .AsNoTracking()
                .Include(ir => ir.Supplier)
                .Include(ir => ir.CreatedByNavigation)
                .Include(ir => ir.Receipt)
                .Include(ir => ir.Invoice)
                    .ThenInclude(i => i.PurchaseInvoiceDetails)
                        .ThenInclude(d => d.Material)
                .OrderByDescending(ir => ir.CreatedAt)
                .ThenByDescending(ir => ir.InboundRequestId)
                .ToListAsync();

            PendingWarehouseCount = allInboundRequests.Count(ir => ir.Status == null || ir.Status == "Pending" || ir.Status == "WaitWarehouse" || ir.Status == "ImportRejected");
            WaitingManagerApprovalCount = allInboundRequests.Count(ir => ir.Status == "WaitManagerApproval") +
                                          allImports.Count(i => i.Status == "Pending" && !i.InboundRequestId.HasValue && !i.ReceiptId.HasValue);
            ReceivedReceiptsCount = allInboundRequests.Count(ir => ir.Status == "Received");

            var mapped = allInboundRequests.Select(ir =>
            {
                var (statusText, statusType) = BATT_PPMS.Pages.PurchaseInvoices.DetailModel.InboundRequestStatus(ir.Status);
                var invoiceCode = ir.Invoice != null
                    ? BATT_PPMS.Pages.PurchaseInvoices.IndexModel.FormatInvoiceBadgeCode(ir.Invoice.InvoiceCode, ir.Invoice.InvoiceId)
                    : $"TM-26{ir.InvoiceId:D3}";

                var defaultMatId = Materials.FirstOrDefault()?.MaterialId ?? 1;
                var matDetail = ir.Invoice?.PurchaseInvoiceDetails.FirstOrDefault(d => d.Material != null)
                                ?? ir.Invoice?.PurchaseInvoiceDetails.FirstOrDefault();
                var matId = matDetail?.MaterialId ?? defaultMatId;
                var matName = matDetail?.Material?.MaterialName ?? "Nguyên liệu thô";

                var invoiceCeiling = ir.Invoice?.PurchaseInvoiceDetails
                    .Select(d => d.UnitPrice)
                    .DefaultIfEmpty(0m)
                    .Max() ?? 0m;
                var matPrice = matDetail?.Material?.PurchasePrice ?? 0m;
                var ceilingPrice = invoiceCeiling > 0
                    ? Math.Round(invoiceCeiling, 0)
                    : (matPrice > 0 ? Math.Round(matPrice, 0) : Math.Round(ir.UnitPrice, 0));

                if (!importByIrId.TryGetValue(ir.InboundRequestId, out var linkedImport))
                {
                    importByReceiptId.TryGetValue(ir.ReceiptId, out linkedImport);
                }

                var scalePhoto = !string.IsNullOrWhiteSpace(ir.ScalePhotoPath)
                    ? ir.ScalePhotoPath!
                    : (ir.Receipt?.ScalePhotoPath ?? string.Empty);
                var invoicePhoto = !string.IsNullOrWhiteSpace(ir.InvoicePhotoPath)
                    ? ir.InvoicePhotoPath
                    : ir.Receipt?.InvoicePhotoPath;

                return new WarehouseReceiptRowViewModel
                {
                    InboundRequestId = ir.InboundRequestId,
                    RequestCode = ir.RequestCode,
                    ReceiptId = ir.ReceiptId,
                    ReceiptCode = ir.Receipt?.ReceiptCode ?? $"PM-26{ir.ReceiptId:D3}",
                    InvoiceId = ir.InvoiceId,
                    InvoiceCode = invoiceCode,
                    MaterialId = matId,
                    MaterialName = matName,
                    SupplierId = ir.SupplierId,
                    SupplierName = ir.Supplier?.SupplierName ?? "—",
                    WeighedQuantity = ir.DeliveryQuantity,
                    ActualPrice = ir.UnitPrice,
                    CeilingPrice = ceilingPrice,
                    ImportedQuantity = linkedImport?.Quantity,
                    ImportedUnitPrice = linkedImport?.UnitPrice,
                    Status = ir.Status ?? "WaitWarehouse",
                    StatusText = statusText,
                    StatusType = statusType,
                    RejectionReason = ir.RejectionReason,
                    ScalePhotoPath = scalePhoto,
                    InvoicePhotoPath = invoicePhoto,
                    CreatedByName = ir.CreatedByNavigation?.FullName ?? "—",
                    CreatedAt = ir.CreatedAt,
                    LicensePlate = ir.LicensePlate,
                    DriverName = ir.DriverName,
                    DeliveryTime = ir.DeliveryTime.ToString("HH:mm dd/MM/yyyy"),
                    Note = ir.Note,
                    ImportId = linkedImport?.ImportId,
                    ImportCode = linkedImport != null
                        ? (string.IsNullOrWhiteSpace(linkedImport.ImportCode) ? $"PNK-26{linkedImport.ImportId:D3}" : linkedImport.ImportCode)
                        : null,
                    ImportStatus = linkedImport?.Status,
                    ImportedByName = linkedImport?.ImportedByNavigation?.FullName,
                    ImportDate = linkedImport?.ImportDate,
                    ApprovedByName = linkedImport?.ApprovedByNavigation?.FullName,
                    ApprovedAt = linkedImport?.ApprovedAt
                };
            }).ToList();

            TotalRequestsCount = mapped.Count;
            TotalWeighedKg = mapped.Sum(r => r.DisplayQuantity);

            var prefix = $"PNK-{DateTime.Now.Year % 100:D2}";
            var nextSeq = allImports
                .Where(i => !string.IsNullOrWhiteSpace(i.ImportCode) && i.ImportCode.StartsWith(prefix))
                .Select(i => int.TryParse(i.ImportCode!.Substring(prefix.Length), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            NextSuggestedImportCode = $"{prefix}{nextSeq:D3}";

            PendingInboundRequests = mapped
                .Where(r => r.Status == "WaitWarehouse" || r.Status == "Pending" || r.Status == "ImportRejected")
                .ToList();

            if (!string.Equals(ViewMode, "imports", StringComparison.OrdinalIgnoreCase))
            {
                ViewMode = "requests";
            }
            else
            {
                ViewMode = "imports";
            }

            var now = DateTime.Now;
            if (ViewMode == "imports")
            {
                var filteredImports = mappedImports.AsEnumerable();

                if (!string.IsNullOrWhiteSpace(DateFilter) && DateFilter != "all")
                {
                    if (DateFilter == "today")
                    {
                        var today = now.Date;
                        filteredImports = filteredImports.Where(i => i.ImportDate.Date == today);
                    }
                    else if (DateFilter == "week")
                    {
                        var startOfWeek = now.Date.AddDays(-(int)now.DayOfWeek + (int)DayOfWeek.Monday);
                        filteredImports = filteredImports.Where(i => i.ImportDate >= startOfWeek);
                    }
                    else if (DateFilter == "month")
                    {
                        var startOfMonth = new DateTime(now.Year, now.Month, 1);
                        filteredImports = filteredImports.Where(i => i.ImportDate >= startOfMonth);
                    }
                }

                if (SupplierFilter.HasValue && SupplierFilter.Value > 0)
                {
                    filteredImports = filteredImports.Where(i => i.SupplierId == SupplierFilter.Value);
                }

                if (!string.IsNullOrWhiteSpace(StatusFilter) && StatusFilter != "all")
                {
                    var sf = StatusFilter.Trim().ToLowerInvariant();
                    if (sf == "pending" || sf == "wait_manager")
                    {
                        filteredImports = filteredImports.Where(i => i.Status == "Pending");
                    }
                    else if (sf == "received" || sf == "approved")
                    {
                        filteredImports = filteredImports.Where(i => i.Status == "Approved");
                    }
                    else if (sf == "rejected")
                    {
                        filteredImports = filteredImports.Where(i => i.Status == "Rejected");
                    }
                }

                if (!string.IsNullOrWhiteSpace(SearchTerm))
                {
                    var term = SearchTerm.Trim().ToLowerInvariant();
                    filteredImports = filteredImports.Where(i =>
                        i.ImportCode.ToLowerInvariant().Contains(term) ||
                        i.RequestCode.ToLowerInvariant().Contains(term) ||
                        i.ReceiptCode.ToLowerInvariant().Contains(term) ||
                        i.InvoiceCode.ToLowerInvariant().Contains(term) ||
                        i.SupplierName.ToLowerInvariant().Contains(term) ||
                        i.ImportedByName.ToLowerInvariant().Contains(term) ||
                        i.MaterialName.ToLowerInvariant().Contains(term));
                }

                var finalImports = filteredImports.ToList();
                TotalItems = finalImports.Count;
                if (CurrentPage > TotalPages) CurrentPage = TotalPages;
                if (CurrentPage < 1) CurrentPage = 1;

                ImportTickets = finalImports
                    .Skip((CurrentPage - 1) * PageSize)
                    .Take(PageSize)
                    .ToList();
                return;
            }

            ImportTickets = mappedImports;
            var filtered = mapped.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(DateFilter) && DateFilter != "all")
            {
                if (DateFilter == "today")
                {
                    var today = now.Date;
                    filtered = filtered.Where(r => r.CreatedAt.Date == today);
                }
                else if (DateFilter == "week")
                {
                    var startOfWeek = now.Date.AddDays(-(int)now.DayOfWeek + (int)DayOfWeek.Monday);
                    filtered = filtered.Where(r => r.CreatedAt >= startOfWeek);
                }
                else if (DateFilter == "month")
                {
                    var startOfMonth = new DateTime(now.Year, now.Month, 1);
                    filtered = filtered.Where(r => r.CreatedAt >= startOfMonth);
                }
            }

            if (SupplierFilter.HasValue && SupplierFilter.Value > 0)
            {
                filtered = filtered.Where(r => r.SupplierId == SupplierFilter.Value);
            }

            if (!string.IsNullOrWhiteSpace(StatusFilter) && StatusFilter != "all")
            {
                var sf = StatusFilter.Trim().ToLowerInvariant();
                if (sf == "pending")
                {
                    filtered = filtered.Where(r => r.Status == "Pending" || r.Status == "WaitWarehouse" || r.Status == "ImportRejected");
                }
                else if (sf == "wait_manager")
                {
                    filtered = filtered.Where(r => r.Status == "WaitManagerApproval");
                }
                else if (sf == "received")
                {
                    filtered = filtered.Where(r => r.Status == "Received");
                }
            }

            if (!string.IsNullOrWhiteSpace(SearchTerm))
            {
                var term = SearchTerm.Trim().ToLowerInvariant();
                filtered = filtered.Where(r =>
                    r.RequestCode.ToLowerInvariant().Contains(term) ||
                    r.ReceiptCode.ToLowerInvariant().Contains(term) ||
                    r.InvoiceCode.ToLowerInvariant().Contains(term) ||
                    (r.ImportCode != null && r.ImportCode.ToLowerInvariant().Contains(term)) ||
                    r.SupplierName.ToLowerInvariant().Contains(term) ||
                    r.CreatedByName.ToLowerInvariant().Contains(term) ||
                    r.MaterialName.ToLowerInvariant().Contains(term));
            }

            var finalList = filtered.ToList();
            TotalItems = finalList.Count;
            if (CurrentPage > TotalPages) CurrentPage = TotalPages;
            if (CurrentPage < 1) CurrentPage = 1;

            Receipts = finalList
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .ToList();
        }
    }
}
