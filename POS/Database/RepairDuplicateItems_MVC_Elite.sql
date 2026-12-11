-- MVC_Elite repair based on the supplied workbook. Review results before enabling @Apply.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;

IF DB_NAME() <> N'MVC_Elite'
    THROW 56560, 'Select MVC_Elite before running this repair.', 1;

-- One verified/proposed packing owner per product. Recode=1 receives a new item code.
-- Review the assignments against the original labels, especially inferred ownership.
DECLARE @Owners TABLE
(
    ItemId int PRIMARY KEY, OldCode nvarchar(20), PackingId int UNIQUE,
    Barcode nvarchar(30), Recode bit
);
INSERT @Owners VALUES
(638,N'0020020596',713,N'6281006408685',0),(640,N'0020020596',715,N'8906073510434',1),
(642,N'0030030599',717,N'6901997605367',0),(643,N'0030030599',718,N'6291103683014',1),
(206,N'0120120198',243,N'6281100173007',0),(207,N'0120120198',244,N'2007166600721',1),
(214,N'0120120205',252,N'2007166600516',0),(215,N'0120120205',253,N'6281100174752',1),
(228,N'0130130215',1085,N'841165143078',0),(230,N'0130130215',1086,N'6291003003165',1),
(236,N'0130130222',1102,N'6271001620908',0),(237,N'0130130222',1103,N'6291003003202',1),
(243,N'0130130228',281,N'841165157105',0),(244,N'0130130228',282,N'6281105473065',1),
(245,N'0130130229',283,N'840205740918',0),(247,N'0130130229',285,N'841165130337',1),
(1222,N'0180181167',1326,N'0180181167001',0),(1223,N'0180181167',1327,N'6225000058569',1),
(1283,N'0180181206',1393,N'5285004333889',0),(1285,N'0180181206',1395,N'9556619129201',1);

DROP TABLE IF EXISTS #RepairCodes, #References;
CREATE TABLE #RepairCodes (OldCode nvarchar(20) COLLATE DATABASE_DEFAULT PRIMARY KEY);
INSERT #RepairCodes SELECT DISTINCT OldCode FROM @Owners;
CREATE TABLE #References (TableName nvarchar(517), ColumnName sysname, ReferenceCount bigint);

BEGIN TRY
    BEGIN TRANSACTION;

    IF @Apply = 1
    BEGIN
        DECLARE @LockResult int;
        EXEC @LockResult = sys.sp_getapplock
            @Resource=N'DAR-EZWAH-INVENTORY-V1',
            @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
        IF @LockResult < 0 THROW 56561, 'Inventory is busy. Retry the repair.', 1;
    END;

    -- Report known product-code columns across live tables before moving any records.
    DECLARE @TableName nvarchar(517), @ColumnName sysname, @Sql nvarchar(max);
    DECLARE ReferenceColumns CURSOR LOCAL FAST_FORWARD FOR
        SELECT QUOTENAME(sc.name) + N'.' + QUOTENAME(t.name), c.name
        FROM sys.tables t
        JOIN sys.schemas sc ON sc.schema_id=t.schema_id
        JOIN sys.columns c ON c.object_id=t.object_id
        WHERE LOWER(REPLACE(c.name,N'_',N'')) IN
            (N'productno',N'dsprodid',N'productid',N'prodno',N'prodid',N'itemcode')
          AND c.system_type_id IN (167,175,231,239)
          AND t.name NOT IN (N'POS_ITEM',N'POS_ItemPacking',N'POS_ItemPackingStore',
                             N'POS_InventoryBaseUnit',N'POS_InventoryUnitMap')
          AND t.name NOT LIKE N'BAK[_]%';

    OPEN ReferenceColumns;
    FETCH NEXT FROM ReferenceColumns INTO @TableName,@ColumnName;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'INSERT #References SELECT @TableName,@ColumnName,COUNT_BIG(*)
            FROM ' + @TableName + N' AS t
            JOIN #RepairCodes AS r ON t.' + QUOTENAME(@ColumnName) + N' COLLATE DATABASE_DEFAULT = r.OldCode
            HAVING COUNT_BIG(*) > 0;';
        EXEC sys.sp_executesql @Sql,N'@TableName nvarchar(517),@ColumnName sysname',@TableName,@ColumnName;
        FETCH NEXT FROM ReferenceColumns INTO @TableName,@ColumnName;
    END;
    CLOSE ReferenceColumns;
    DEALLOCATE ReferenceColumns;

    SELECT o.*, i.Product_NameEng, i.Product_NameArb, p.UnitID,
           CASE WHEN s.ItemId IS NULL THEN N'Create store packing' ELSE N'Keep store packing' END AS StoreAction
    FROM @Owners o
    LEFT JOIN dbo.POS_ITEM i ON i.id=o.ItemId
    LEFT JOIN dbo.POS_ItemPacking p ON p.Id=o.PackingId
    LEFT JOIN dbo.POS_ItemPackingStore s ON s.ItemId=o.ItemId AND s.StoreCode=N'1'
                                        AND s.BarCode=o.Barcode AND s.UnitID=p.UnitID
    ORDER BY o.OldCode,o.ItemId;
    SELECT * FROM #References ORDER BY TableName,ColumnName;
    SELECT s.* FROM dbo.POS_ItemPackingStore s
    JOIN @Owners o ON o.ItemId=s.ItemId
    WHERE s.BarCode<>o.Barcode;

    IF @Apply = 0
    BEGIN
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    IF EXISTS (SELECT 1 FROM #References)
        THROW 56562, 'Existing product-code references require a separate transaction and stock review.', 1;

    IF EXISTS (
        SELECT 1 FROM @Owners o
        WHERE NOT EXISTS (
            SELECT 1 FROM dbo.POS_ITEM i
            JOIN dbo.POS_ItemPacking p ON p.Id=o.PackingId AND p.Product_No=o.OldCode
                                        AND p.BarCode=o.Barcode AND p.UnitID=3
            WHERE i.id=o.ItemId AND i.Product_No=o.OldCode AND i.BarCode=o.OldCode
              AND i.GroupCode BETWEEN 0 AND 999 AND i.SubGroupCode BETWEEN 0 AND 999))
      OR EXISTS (
        SELECT 1 FROM dbo.POS_ITEM i JOIN #RepairCodes c ON c.OldCode=i.Product_No
        WHERE NOT EXISTS (SELECT 1 FROM @Owners o WHERE o.ItemId=i.id))
      OR EXISTS (
        SELECT 1 FROM dbo.POS_ItemPacking p JOIN #RepairCodes c ON c.OldCode=p.Product_No
        WHERE NOT EXISTS (SELECT 1 FROM @Owners o WHERE o.PackingId=p.Id))
      OR EXISTS (
        SELECT 1 FROM dbo.POS_ItemPackingStore s JOIN @Owners o ON o.ItemId=s.ItemId
        WHERE s.StoreCode<>N'1' OR s.UnitID<>3
           OR NOT EXISTS (SELECT 1 FROM @Owners sibling WHERE sibling.OldCode=o.OldCode AND sibling.Barcode=s.BarCode)
           OR (s.BarCode<>o.Barcode AND s.SalePriceOverride IS NOT NULL))
        THROW 56563, 'Live item, packing or store data differs from the reviewed repair assumptions.', 1;

    IF OBJECT_ID(N'dbo.POS_ItemCodeCounter',N'U') IS NULL
        THROW 56564, 'Run AddItemCodeCounter.sql first.', 1;

    DECLARE @ItemId int,@PackingId int,@OldCode nvarchar(20),@Barcode nvarchar(30),
            @Prefix nvarchar(6),@NewCode nvarchar(20),@Number int;
    DECLARE @Changed TABLE (ItemId int, OldCode nvarchar(20), NewCode nvarchar(20), Barcode nvarchar(30));

    -- Keep the correct existing store row (and its override). Add a missing row from master packing.
    DELETE s FROM dbo.POS_ItemPackingStore s JOIN @Owners o ON o.ItemId=s.ItemId
    WHERE s.StoreCode=N'1' AND s.BarCode<>o.Barcode;

    INSERT dbo.POS_ItemPackingStore
        (ItemId,StoreCode,BarCode,UnitID,Packing,UnitPer,Cost,CostAvg,CostLast,Price,SaleAvg,SaleLast)
    SELECT o.ItemId,N'1',p.BarCode,p.UnitID,p.Packing,p.UnitPer,p.Cost,p.CostAvg,p.CostLast,p.Price,p.SaleAvg,p.SaleLast
    FROM @Owners o JOIN dbo.POS_ItemPacking p ON p.Id=o.PackingId
    WHERE NOT EXISTS (
        SELECT 1 FROM dbo.POS_ItemPackingStore s
        WHERE s.ItemId=o.ItemId AND s.StoreCode=N'1' AND s.BarCode=p.BarCode AND s.UnitID=p.UnitID);

    DECLARE RecodeItems CURSOR LOCAL FAST_FORWARD FOR
        SELECT o.ItemId,o.PackingId,o.OldCode,o.Barcode,
               RIGHT(N'000'+CONVERT(nvarchar(3),i.GroupCode),3)+RIGHT(N'000'+CONVERT(nvarchar(3),i.SubGroupCode),3)
        FROM @Owners o JOIN dbo.POS_ITEM i ON i.id=o.ItemId WHERE o.Recode=1 ORDER BY o.ItemId;
    OPEN RecodeItems;
    FETCH NEXT FROM RecodeItems INTO @ItemId,@PackingId,@OldCode,@Barcode,@Prefix;
    WHILE @@FETCH_STATUS=0
    BEGIN
        WHILE 1=1
        BEGIN
            UPDATE dbo.POS_ItemCodeCounter SET @Number=LastNumber=LastNumber+1
            WHERE Id=1 AND LastNumber<9999;
            IF @@ROWCOUNT<>1 THROW 56565, 'No automatic item code is available.', 1;
            SET @NewCode=@Prefix+RIGHT(N'0000'+CONVERT(nvarchar(4),@Number),4);
            IF NOT EXISTS (SELECT 1 FROM dbo.POS_ITEM WHERE Product_No=@NewCode OR BarCode=@NewCode)
                BREAK;
        END;

        UPDATE dbo.POS_ITEM SET Product_No=@NewCode,BarCode=@NewCode WHERE id=@ItemId;
        UPDATE dbo.POS_ItemPacking SET Product_No=@NewCode WHERE Id=@PackingId;

        DELETE FROM dbo.POS_InventoryUnitMap
        WHERE Product_No=@OldCode AND Barcode=@Barcode AND UOM_ID=3;

        EXEC dbo.usp_InventorySyncItemMappings @Product_No=@OldCode;
        EXEC dbo.usp_InventorySyncItemMappings @Product_No=@NewCode;
        INSERT @Changed VALUES (@ItemId,@OldCode,@NewCode,@Barcode);
        FETCH NEXT FROM RecodeItems INTO @ItemId,@PackingId,@OldCode,@Barcode,@Prefix;
    END;
    CLOSE RecodeItems;
    DEALLOCATE RecodeItems;

    IF EXISTS (
        SELECT 1 FROM dbo.POS_ITEM WHERE Product_No IS NOT NULL GROUP BY Product_No HAVING COUNT(*)>1
    ) OR EXISTS (
        SELECT 1 FROM dbo.POS_ItemPackingStore GROUP BY StoreCode,BarCode,UnitID HAVING COUNT(*)>1
    )
        THROW 56566, 'Duplicate item codes or store packing remain. Repair rolled back.', 1;

    COMMIT TRANSACTION;
    SELECT * FROM @Changed ORDER BY OldCode,ItemId;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
