namespace BATT_PPMS.Pages.Inventory
{
    public class WarehouseReceiptRowViewModel
    {
        public int InboundRequestId { get; set; }
        public string RequestCode { get; set; } = string.Empty; // IR-26xxx
        public int ReceiptId { get; set; }
        public string ReceiptCode { get; set; } = string.Empty; // PM-26xxx (Purchase Order)
        public int InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = string.Empty; // TM-26xxx
        public int MaterialId { get; set; }
        public string MaterialName { get; set; } = "Nguyên liệu thô";
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public decimal WeighedQuantity { get; set; }
        public decimal ActualPrice { get; set; }
        public decimal CeilingPrice { get; set; }
        public decimal? ImportedQuantity { get; set; }
        public decimal? ImportedUnitPrice { get; set; }
        public decimal DisplayQuantity => ImportedQuantity ?? WeighedQuantity;
        public decimal DisplayPrice => ImportedUnitPrice ?? ActualPrice;
        public decimal TotalAmount => DisplayQuantity * DisplayPrice;
        public string Status { get; set; } = "WaitWarehouse";
        public string StatusText { get; set; } = "Chờ nhập kho";
        public string StatusType { get; set; } = "warehouse"; // pending | warehouse | received | rejected
        public string? RejectionReason { get; set; }
        public string ScalePhotoPath { get; set; } = string.Empty;
        public string? InvoicePhotoPath { get; set; }
        public string CreatedByName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }

        // Thông tin vận chuyển từ Yêu cầu nhập kho (Inbound Request)
        public string? LicensePlate { get; set; }
        public string? DriverName { get; set; }
        public string? DeliveryTime { get; set; }
        public string? Note { get; set; }

        // Thông tin phiếu nhập kho nguyên liệu liên kết (nếu kho đã xác nhận)
        public int? ImportId { get; set; }
        public string? ImportCode { get; set; }
        public string? ImportStatus { get; set; }
        public string? ImportedByName { get; set; }
        public DateTime? ImportDate { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    public class RawMaterialImportRowViewModel
    {
        public int ImportId { get; set; }
        public string ImportCode { get; set; } = string.Empty;
        public int? InboundRequestId { get; set; }
        public string RequestCode { get; set; } = "—";
        public int? ReceiptId { get; set; }
        public string ReceiptCode { get; set; } = "—";
        public string InvoiceCode { get; set; } = "—";
        public string MaterialName { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount => Quantity * UnitPrice;
        public DateTime ImportDate { get; set; }
        public string ImportedByName { get; set; } = string.Empty;
        public string Status { get; set; } = "Pending";
        public string StatusText { get; set; } = "Chờ Manager duyệt";
        public string StatusType { get; set; } = "warehouse"; // warehouse | received | rejected
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string? Note { get; set; }
        public string? RejectionReason { get; set; }
        public string? LicensePlate { get; set; }
        public string? DriverName { get; set; }
        public string? DeliveryTime { get; set; }
        public string? ScalePhotoPath { get; set; }
        public string? InvoicePhotoPath { get; set; }
    }

    public class SupplierFilterOption
    {
        public int SupplierId { get; set; }
        public string Name { get; set; } = string.Empty;
    }
}

