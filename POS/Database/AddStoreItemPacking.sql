-- Run before deploying the updated Item Creation page.
-- Supports both a fresh install and an upgrade from POS_ItemStore.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock
        @Resource = N'DAR-EZWAH-INVENTORY-V1',
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
    IF @LockResult < 0
        THROW 56510, 'Inventory is busy. Retry the store packing migration.', 1;

    IF OBJECT_ID(N'dbo.POS_ItemPackingStore', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.POS_ItemPackingStore
        (
            ItemId int NOT NULL,
            StoreCode nvarchar(64) COLLATE DATABASE_DEFAULT NOT NULL,
            BarCode nvarchar(20) COLLATE DATABASE_DEFAULT NOT NULL,
            UnitID int NOT NULL,
            Packing int NULL,
            UnitPer decimal(18,3) NULL,
            Cost decimal(18,3) NULL,
            CostAvg decimal(18,3) NULL,
            CostLast decimal(18,3) NULL,
            Price decimal(18,3) NULL,
            SaleAvg decimal(18,3) NULL,
            SaleLast decimal(18,3) NULL,
            SalePriceOverride decimal(18,3) NULL,
            CONSTRAINT PK_POS_ItemPackingStore PRIMARY KEY (ItemId, StoreCode, BarCode, UnitID),
            CONSTRAINT FK_POS_ItemPackingStore_Item FOREIGN KEY (ItemId)
                REFERENCES dbo.POS_ITEM(id) ON DELETE CASCADE,
            CONSTRAINT CK_POS_ItemPackingStore_Override CHECK (SalePriceOverride >= 0)
        );

        CREATE INDEX IX_POS_ItemPackingStore_StoreBarcode
            ON dbo.POS_ItemPackingStore (StoreCode, BarCode)
            INCLUDE (UnitID, SaleLast, SalePriceOverride);
    END;

    IF OBJECT_ID(N'dbo.POS_ItemStore', N'U') IS NOT NULL
    BEGIN
        EXEC sys.sp_executesql N'
            IF EXISTS (
                SELECT 1 FROM dbo.POS_ItemStore s
                JOIN dbo.POS_ITEM i ON i.id = s.ItemId
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.POS_ItemPacking p
                    WHERE p.Product_No = i.Product_No AND NULLIF(LTRIM(RTRIM(p.BarCode)), N'''') IS NOT NULL
                )
            )
                THROW 56511, ''An assigned item has no usable packing. Correct its packing and retry the migration.'', 1;

            INSERT dbo.POS_ItemPackingStore
                (ItemId, StoreCode, BarCode, UnitID, Packing, UnitPer, Cost, CostAvg, CostLast, Price, SaleAvg, SaleLast)
            SELECT s.ItemId, s.StoreCode, LTRIM(RTRIM(p.BarCode)), p.UnitID, p.Packing, p.UnitPer,
                   p.Cost, p.CostAvg, p.CostLast, p.Price, p.SaleAvg, p.SaleLast
            FROM dbo.POS_ItemStore s
            JOIN dbo.POS_ITEM i ON i.id = s.ItemId
            JOIN dbo.POS_ItemPacking p ON p.Product_No = i.Product_No
            WHERE NULLIF(LTRIM(RTRIM(p.BarCode)), N'''') IS NOT NULL
              AND NOT EXISTS (
                SELECT 1 FROM dbo.POS_ItemPackingStore target
                WHERE target.ItemId = s.ItemId AND target.StoreCode = s.StoreCode
                  AND target.BarCode = LTRIM(RTRIM(p.BarCode)) COLLATE DATABASE_DEFAULT AND target.UnitID = p.UnitID
              );

            DROP TABLE dbo.POS_ItemStore;';
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
