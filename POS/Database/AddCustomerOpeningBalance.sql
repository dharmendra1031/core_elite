-- Run once in each deployment database before publishing the application.
SET XACT_ABORT ON;

IF COL_LENGTH(N'dbo.POS_ShareHolder', N'OpeningBalance') IS NULL
    ALTER TABLE dbo.POS_ShareHolder ADD OpeningBalance decimal(18,3) NOT NULL
        CONSTRAINT DF_POS_ShareHolder_OpeningBalance DEFAULT (0);
