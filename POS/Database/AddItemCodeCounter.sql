SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock
        @Resource = N'DAR-EZWAH-INVENTORY-V1',
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
    IF @LockResult < 0
        THROW 56530, 'Inventory is busy. Retry the item-code setup.', 1;

    IF OBJECT_ID(N'dbo.POS_ItemCodeCounter', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.POS_ItemCodeCounter
        (
            Id tinyint NOT NULL PRIMARY KEY CHECK (Id = 1),
            LastNumber int NOT NULL CHECK (LastNumber BETWEEN 0 AND 9999)
        );

        INSERT dbo.POS_ItemCodeCounter (Id, LastNumber)
        SELECT 1, COALESCE(MAX(TRY_CONVERT(int, RIGHT(BarCode, 4))), 0)
        FROM dbo.POS_ITEM
        WHERE TRY_CONVERT(int, RIGHT(BarCode, 4)) BETWEEN 0 AND 9999;
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
