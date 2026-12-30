-- Run against each POS database. Set @Pause = 0 to restore the same SQL hooks.
SET XACT_ABORT ON;
DECLARE @Pause bit = 1;
DECLARE @Open nvarchar(100) = N'/* POS temporary Accounts posting pause: ';
DECLARE @Close nvarchar(10) = N' */';

DECLARE @Hooks TABLE (Id int IDENTITY PRIMARY KEY, ProcName sysname, CallSql nvarchar(400));
INSERT @Hooks (ProcName, CallSql) VALUES
(N'dbo.SP_SavePurchase', N'EXEC dbo.usp_PostInventoryAccounting ''Purchase'',@FinalTranNo,@UserName,@StoreCode;'),
(N'dbo.SP_SavePurchase', N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''Purchase'',@StoreCode,@InvType,@SUPP_CODE;'),
(N'dbo.SP_SavePurchaseReturn', N'EXEC dbo.usp_PostInventoryAccounting ''PurchaseReturn'',@FinalTransNo,@UserName,@StoreCode,@SourcePurchaseTransNo=@SourcePurchaseTransNo;'),
(N'dbo.SP_SavePurchaseReturn', N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''PurchaseReturn'',@StoreCode,@InvType,@SUPP_CODE,@SourcePurchaseTransNo;'),
(N'dbo.SP_SaveInventory', N'EXEC dbo.usp_PostInventoryAccounting ''OpeningStock'',@Ds_TransNo,@UserName,@StoreCode;'),
(N'dbo.SP_SaveInventory', N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''OpeningStock'',@StoreCode;'),
(N'dbo.sp_POS_SaveDamageVoucher', N'EXEC dbo.usp_PostInventoryAccounting ''StockDamage'',@VoucherID,@UserName;'),
(N'dbo.sp_POS_SaveDamageVoucher', N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''StockDamage'',@FromStoreCode;'),
(N'dbo.sp_POS_CancelDamageVoucher', N'EXEC dbo.usp_PostInventoryAccounting ''StockDamage'',@VoucherID,@UserName,@Cancel=1;');

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Id int = 1, @Name sysname, @Call nvarchar(400), @Definition nvarchar(max),
            @Comment nvarchar(550), @Start int, @At int, @Error nvarchar(2048), @ModuleSettings nvarchar(200);

    WHILE @Id <= (SELECT COUNT(*) FROM @Hooks)
    BEGIN
        SELECT @Name = ProcName, @Call = CallSql FROM @Hooks WHERE Id = @Id;
        SET @Definition = OBJECT_DEFINITION(OBJECT_ID(@Name, N'P'));
        SET @Comment = @Open + @Call + @Close;
        SET @At = CHARINDEX(@Call, @Definition);

        IF @Definition IS NULL OR ISNULL(@At, 0) = 0 OR CHARINDEX(@Call, @Definition, @At + LEN(@Call)) > 0
        BEGIN
            SET @Error = N'Expected exactly one Accounts hook in ' + @Name + N'. Review the installed procedure.';
            THROW 56580, @Error, 1;
        END;

        IF @Pause = 1 AND CHARINDEX(@Comment, @Definition) = 0
            SET @Definition = STUFF(@Definition, @At, LEN(@Call), @Comment);
        ELSE IF @Pause = 0 AND CHARINDEX(@Comment, @Definition) > 0
            SET @Definition = REPLACE(@Definition, @Comment, @Call);
        ELSE
        BEGIN
            SET @Id += 1;
            CONTINUE;
        END;

        SET @Start = CHARINDEX(N'CREATE OR ALTER ', @Definition);
        IF @Start > 0
            SET @Definition = STUFF(@Definition, @Start, LEN(N'CREATE OR ALTER '), N'ALTER ');
        ELSE
        BEGIN
            SET @Start = CHARINDEX(N'CREATE PROC', @Definition);
            IF @Start > 0
                SET @Definition = STUFF(@Definition, @Start, LEN(N'CREATE'), N'ALTER');
            ELSE IF CHARINDEX(N'ALTER PROC', @Definition) = 0
                THROW 56581, 'Unsupported inventory procedure declaration.', 1;
        END;

        SELECT @ModuleSettings =
            CASE WHEN uses_ansi_nulls = 1 THEN N'SET ANSI_NULLS ON; ' ELSE N'SET ANSI_NULLS OFF; ' END +
            CASE WHEN uses_quoted_identifier = 1 THEN N'SET QUOTED_IDENTIFIER ON; ' ELSE N'SET QUOTED_IDENTIFIER OFF; ' END
        FROM sys.sql_modules WHERE object_id = OBJECT_ID(@Name, N'P');
        SET @ModuleSettings += N'EXEC sys.sp_executesql @Body;';
        EXEC sys.sp_executesql @ModuleSettings, N'@Body nvarchar(max)', @Body=@Definition;
        SET @Id += 1;
    END;

    COMMIT TRANSACTION;
    SELECT @Pause AS InventoryAccountsPostingPaused;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
