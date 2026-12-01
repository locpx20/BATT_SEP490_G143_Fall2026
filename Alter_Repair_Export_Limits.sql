-- =====================================================================
-- Alter_Repair_Export_Limits.sql
-- Mở rộng giới hạn độ dài note/lý do lên 1500 ký tự cho luồng sửa chữa
-- và xuất kho, đồng thời mở rộng total_cost lên DECIMAL(27, 2) (tối đa 25 số).
-- An toàn khi chạy lại nhiều lần (idempotent).
-- =====================================================================
USE [ProductionManagementDB];
GO
SET NOCOUNT ON;
GO

IF COL_LENGTH(N'dbo.MaterialPurchaseRequest', N'note') IS NOT NULL
    ALTER TABLE dbo.MaterialPurchaseRequest ALTER COLUMN note NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.MaterialPurchaseRequest', N'result_note') IS NOT NULL
    ALTER TABLE dbo.MaterialPurchaseRequest ALTER COLUMN result_note NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.MaterialPurchaseRequest', N'total_cost') IS NOT NULL
    ALTER TABLE dbo.MaterialPurchaseRequest ALTER COLUMN total_cost DECIMAL(27, 2) NULL;
GO

IF COL_LENGTH(N'dbo.MaintenanceRequest', N'rejection_reason') IS NOT NULL
    ALTER TABLE dbo.MaintenanceRequest ALTER COLUMN rejection_reason NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.MaintenanceRequest', N'assignment_note') IS NOT NULL
    ALTER TABLE dbo.MaintenanceRequest ALTER COLUMN assignment_note NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.MaintenanceRequest', N'completion_note') IS NOT NULL
    ALTER TABLE dbo.MaintenanceRequest ALTER COLUMN completion_note NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.MaintenanceRequestLog', N'note') IS NOT NULL
    ALTER TABLE dbo.MaintenanceRequestLog ALTER COLUMN note NVARCHAR(1500) NULL;
GO

IF COL_LENGTH(N'dbo.Delivery', N'note') IS NOT NULL
    ALTER TABLE dbo.Delivery ALTER COLUMN note NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.Delivery', N'return_reason') IS NOT NULL
    ALTER TABLE dbo.Delivery ALTER COLUMN return_reason NVARCHAR(1500) NULL;
IF COL_LENGTH(N'dbo.ExportSlip', N'note') IS NOT NULL
    ALTER TABLE dbo.ExportSlip ALTER COLUMN note NVARCHAR(1500) NULL;
GO

PRINT N'Đã cập nhật giới hạn 1500 ký tự và total_cost DECIMAL(27, 2).';
GO
