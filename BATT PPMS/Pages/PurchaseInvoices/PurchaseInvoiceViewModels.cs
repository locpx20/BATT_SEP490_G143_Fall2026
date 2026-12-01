using BATT_PPMS.Helpers;

namespace BATT_PPMS.Pages.PurchaseInvoices
{
    // =========================================================================
    // VIEW MODELS DÙNG CHO TRANG DANH SÁCH YÊU CẦU THU MUA (INDEX)
    // =========================================================================
    public class PurchaseOrderItemViewModel
    {
        public int InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string? SupplierPhone { get; set; }
        public string? SupplierAddress { get; set; }
        public string RawMaterialType { get; set; } = "Mùn cưa cao su & Keo";
        public DateTime PurchaseDate { get; set; }
        public decimal PlannedQuantity { get; set; }
        public decimal WeighedQuantity { get; set; }
        public int ReceiptCount { get; set; }
        public bool HasReceipts => ReceiptCount > 0;
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
        public int? CreatedByStaffId { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public List<StaffAssignmentNote> StaffAssignments { get; set; } = new();
        public string StaffAssignmentsJson => System.Text.Json.JsonSerializer.Serialize(StaffAssignments);
        public string Status { get; set; } = "Pending";
        public string StatusDisplayName { get; set; } = "Đang thu mua";
        public string StatusBadgeType { get; set; } = "procuring"; // "procuring", "wait_approval", "received", "rejected"
        public string? Note { get; set; }
        public string? RejectionReason { get; set; }
    }

    public class PurchasingStaffOption
    {
        public int UserId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string RoleName { get; set; } = string.Empty;
    }

    public class PurchaseMaterialOption
    {
        public int MaterialId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public decimal? Price { get; set; }
    }

    public class PurchaseSupplierOption
    {
        public int SupplierId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    // =========================================================================
    // VIEW MODELS DÙNG CHO TRANG CHI TIẾT YÊU CẦU THU MUA (DETAIL: PO & IR)
    // =========================================================================

    /// <summary>
    /// Bảng 1: Phiếu mua hàng (Purchase Order - PM-26xxx).
    /// Một Phiếu mua hàng sau khi được Manager duyệt có thể tạo nhiều Yêu cầu nhập kho (Inbound Request - IR-26xxx).
    /// </summary>
    public class PurchaseReceiptViewModel
    {
        public int ReceiptId { get; set; }
        public string Code { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Price { get; set; }
        public decimal Total => Quantity * Price;
        public decimal RequestedInboundQuantity { get; set; }
        public decimal ReceivedInboundQuantity { get; set; }
        public decimal RemainingToRequestQuantity => Math.Max(0m, Quantity - RequestedInboundQuantity);
        public int InboundRequestCount { get; set; }
        public string InboundCodesSummary { get; set; } = string.Empty;
        public string RawStatus { get; set; } = "PendingOrderApproval";
        public string StatusText { get; set; } = string.Empty;
        public string StatusType { get; set; } = "pending"; // pending | warehouse | completed | received | rejected
        public string? RejectionReason { get; set; }
        public string ScalePhoto { get; set; } = string.Empty;
        public string? InvoicePhoto { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }

        public bool CanCreateMoreInbound =>
            (RawStatus == "OrderApproved" || RawStatus == "WaitWarehouse") &&
            RemainingToRequestQuantity > 0;
    }

    /// <summary>
    /// Bảng 2: Yêu cầu nhập kho (Inbound Request - IR-26xxx) tách riêng khỏi Phiếu mua hàng (PM-26xxx).
    /// </summary>
    public class InboundRequestItemViewModel
    {
        public int InboundRequestId { get; set; }
        public string RequestCode { get; set; } = string.Empty;
        public int ReceiptId { get; set; }
        public string ReceiptCode { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public decimal DeliveryQuantity { get; set; }
        public decimal? ImportedQuantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal Total => (ImportedQuantity ?? DeliveryQuantity) * UnitPrice;
        public string LicensePlate { get; set; } = string.Empty;
        public string DriverName { get; set; } = string.Empty;
        public string DeliveryTime { get; set; } = string.Empty;
        public string? Note { get; set; }
        public string RawStatus { get; set; } = "WaitWarehouse";
        public string StatusText { get; set; } = string.Empty;
        public string StatusType { get; set; } = "warehouse"; // pending | warehouse | received | rejected
        public string? RejectionReason { get; set; }
        public string ScalePhoto { get; set; } = string.Empty;
        public string? InvoicePhoto { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }

        // Thông tin Phiếu nhập kho nguyên liệu liên kết (PNK-26xxx)
        public int? ImportId { get; set; }
        public string? ImportCode { get; set; }
        public string? ImportStatus { get; set; }
        public string? ImportedByName { get; set; }
        public DateTime? ImportDate { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    public class TimelineEntry
    {
        public DateTime At { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    public class AssignedInvoiceOption
    {
        public int InvoiceId { get; set; }
        public string Code { get; set; } = string.Empty;
    }
}

