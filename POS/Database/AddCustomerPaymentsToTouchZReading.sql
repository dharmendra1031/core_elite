-- Run after AddPosCustomerPayments.sql and before deploying the updated POS.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.POS_CustomerPayment', N'CollectionPosNo') IS NULL
    ALTER TABLE dbo.POS_CustomerPayment ADD CollectionPosNo smallint NULL;

IF COL_LENGTH(N'dbo.POS_CustomerPayment', N'CollectionShiftNo') IS NULL
    ALTER TABLE dbo.POS_CustomerPayment ADD CollectionShiftNo int NULL;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.POS_CustomerPayment')
      AND name = N'IX_POS_CustomerPayment_CollectionShift'
)
    EXEC(N'CREATE INDEX IX_POS_CustomerPayment_CollectionShift
        ON dbo.POS_CustomerPayment(StoreCode, CollectionPosNo, CollectionShiftNo)
        INCLUDE (Amount, Cashier, ReversedUtc);');

IF COL_LENGTH(N'dbo.POS_DaySummary', N'DueCollectionAmount') IS NULL
    ALTER TABLE dbo.POS_DaySummary ADD DueCollectionAmount decimal(28,3) NULL;

IF COL_LENGTH(N'dbo.POS_DaySummary', N'OpeningBalanceCollectionAmount') IS NULL
    ALTER TABLE dbo.POS_DaySummary ADD OpeningBalanceCollectionAmount decimal(28,3) NULL;

COMMIT TRANSACTION;
