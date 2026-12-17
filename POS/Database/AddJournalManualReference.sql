-- Run in each accounting database before deploying the journal voucher update.
IF COL_LENGTH(N'dbo.ACC_Journal', N'JournalManualReference') IS NULL
    ALTER TABLE dbo.ACC_Journal ADD JournalManualReference nvarchar(100) NULL;
