-- Add manager review fields to the existing mid-shift absence table.
-- Existing absence records are treated as already approved.
IF OBJECT_ID(N'dbo.ShiftWorkerAbsence', N'U') IS NULL
    THROW 50001, 'Table dbo.ShiftWorkerAbsence does not exist. Run the original absence setup script first.', 1;

IF COL_LENGTH(N'dbo.ShiftWorkerAbsence', N'Status') IS NULL
    ALTER TABLE dbo.ShiftWorkerAbsence
        ADD Status nvarchar(20) NOT NULL
            CONSTRAINT DF_ShiftWorkerAbsence_Status DEFAULT (N'Approved') WITH VALUES;

IF COL_LENGTH(N'dbo.ShiftWorkerAbsence', N'ReviewedBy') IS NULL
    ALTER TABLE dbo.ShiftWorkerAbsence ADD ReviewedBy int NULL;

IF COL_LENGTH(N'dbo.ShiftWorkerAbsence', N'ReviewedAt') IS NULL
    ALTER TABLE dbo.ShiftWorkerAbsence ADD ReviewedAt datetime2 NULL;

IF COL_LENGTH(N'dbo.ShiftWorkerAbsence', N'RejectionReason') IS NULL
    ALTER TABLE dbo.ShiftWorkerAbsence ADD RejectionReason nvarchar(1000) NULL;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.ShiftWorkerAbsence')
      AND name = N'IX_ShiftWorkerAbsence_Status_ShiftDate'
)
    CREATE INDEX IX_ShiftWorkerAbsence_Status_ShiftDate
        ON dbo.ShiftWorkerAbsence (Status, ShiftDate DESC);
