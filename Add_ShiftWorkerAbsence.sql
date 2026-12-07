-- Chạy trên database ProductionManagementDB sau khi sao lưu dữ liệu.
-- Chỉ bổ sung bảng lưu lịch sử; không xóa hay thay đổi dữ liệu hiện có.
IF OBJECT_ID(N'dbo.ShiftWorkerAbsence', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ShiftWorkerAbsence (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShiftWorkerAbsence PRIMARY KEY,
        WorkerId int NOT NULL,
        ShiftDate date NOT NULL,
        Shift nvarchar(50) NOT NULL,
        StoppedAt datetime2 NOT NULL,
        Reason nvarchar(1000) NOT NULL,
        ReplacementId int NULL,
        RecordedBy int NOT NULL,
        RecordedAt datetime2 NOT NULL,
        CONSTRAINT UQ_ShiftWorkerAbsence UNIQUE (WorkerId, ShiftDate, Shift)
    );
END;
