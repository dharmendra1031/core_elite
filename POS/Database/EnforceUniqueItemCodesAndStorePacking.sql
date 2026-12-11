-- Apply after reconciling duplicate product numbers and store packing.
SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (
        SELECT 1 FROM dbo.POS_ITEM WHERE Product_No IS NOT NULL
        GROUP BY Product_No HAVING COUNT(*) > 1
    )
        THROW 56531, 'Reconcile duplicate product numbers before applying the unique indexes.', 1;

    IF EXISTS (
        SELECT 1 FROM dbo.POS_ItemPackingStore
        GROUP BY StoreCode, BarCode, UnitID HAVING COUNT(*) > 1
    )
        THROW 56532, 'Reconcile duplicate store packing before applying the unique indexes.', 1;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.POS_ITEM') AND name = N'UX_POS_ITEM_ProductNo')
        CREATE UNIQUE INDEX UX_POS_ITEM_ProductNo ON dbo.POS_ITEM (Product_No) WHERE Product_No IS NOT NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.POS_ItemPackingStore') AND name = N'UX_POS_ItemPackingStore_StoreBarcodeUnit')
        CREATE UNIQUE INDEX UX_POS_ItemPackingStore_StoreBarcodeUnit
            ON dbo.POS_ItemPackingStore (StoreCode, BarCode, UnitID);

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
