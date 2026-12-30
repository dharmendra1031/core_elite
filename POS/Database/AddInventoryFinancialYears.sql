-- Run with stop-on-error enabled (sqlcmd -b). Existing documents are left as saved.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ACC_FinancialYear',N'U') IS NULL OR COL_LENGTH(N'dbo.ACC_Period',N'FinancialYearId') IS NULL
    THROW 51200, 'Install the Accounts financial-year schema before upgrading inventory saves.', 1;

IF COL_LENGTH(N'dbo.POS_PurchaseHD',N'FinancialYearId') IS NULL
    ALTER TABLE dbo.POS_PurchaseHD ADD FinancialYearId int NULL;
IF COL_LENGTH(N'dbo.POS_InventoryVoucherHD',N'FinancialYearId') IS NULL
    ALTER TABLE dbo.POS_InventoryVoucherHD ADD FinancialYearId int NULL;
IF COL_LENGTH(N'dbo.POS_InventoryVoucherHD',N'ToFinancialYearId') IS NULL
    ALTER TABLE dbo.POS_InventoryVoucherHD ADD ToFinancialYearId int NULL;
GO

CREATE OR ALTER PROCEDURE dbo.usp_ResolveInventoryFinancialYear
    @StoreCode nvarchar(64), @DocumentDate date,
    @FinancialYearId int OUTPUT, @YearLabel nvarchar(20) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51201, 'Inventory financial year must be assigned inside the document transaction.', 1;

    DECLARE @CompanyId int=(SELECT TOP (1) id FROM dbo.POS_AppCompany
                            WHERE Store_Code=@StoreCode ORDER BY id);
    SELECT @FinancialYearId=y.Id,
           @YearLabel=CASE WHEN LEN(y.NameEn)<=20 THEN y.NameEn
                           ELSE CONCAT(YEAR(y.StartDate),'-',YEAR(y.EndDate)) END
    FROM dbo.ACC_Period p WITH (HOLDLOCK)
    JOIN dbo.ACC_FinancialYear y WITH (HOLDLOCK) ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
    WHERE p.CompanyId=@CompanyId AND p.IsLocked=0
      AND @DocumentDate BETWEEN p.StartDate AND p.EndDate
      AND @DocumentDate BETWEEN y.StartDate AND y.EndDate;
    IF @@ROWCOUNT<>1
    BEGIN
        DECLARE @Message nvarchar(2048)=CONCAT(N'Inventory transaction could not be saved. Configure one open accounting period linked to a financial year for Store ',
            @StoreCode,N' on ',CONVERT(char(10),@DocumentDate,23),N' in Accounts > Company & Financial Year.');
        THROW 51202,@Message,1;
    END;
END;
GO

CREATE OR ALTER PROCEDURE dbo.usp_AssignInventoryFinancialYear
    @StoreCode nvarchar(64)=NULL, @DocumentType nvarchar(30)=NULL,
    @TransactionNo int=NULL, @VoucherId int=NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51201, 'Inventory financial year must be assigned inside the document transaction.', 1;

    DECLARE @DocumentDate date,@YearId int,@YearLabel nvarchar(20),@DestinationStore nvarchar(64),
            @DestinationYearId int,@DestinationYearLabel nvarchar(20),@VoucherType nvarchar(20);
    IF @VoucherId IS NULL
    BEGIN
        SELECT @DocumentDate=COALESCE(TRY_CONVERT(date,CONVERT(char(8),Ds_DateNo),112),TRY_CONVERT(date,Ds_Date,23))
        FROM dbo.POS_PurchaseHD
        WHERE Store_Code=@StoreCode AND Doc_Type=@DocumentType AND Ds_TransNo=@TransactionNo;
        IF @@ROWCOUNT<>1 OR @DocumentDate IS NULL
            THROW 51203, 'Could not identify one saved inventory document with a valid date.', 1;

        EXEC dbo.usp_ResolveInventoryFinancialYear @StoreCode,@DocumentDate,@YearId OUTPUT,@YearLabel OUTPUT;
        UPDATE dbo.POS_PurchaseHD SET FinancialYearId=@YearId
        WHERE Store_Code=@StoreCode AND Doc_Type=@DocumentType AND Ds_TransNo=@TransactionNo;
    END
    ELSE
    BEGIN
        SELECT @StoreCode=FromStoreCode,@DestinationStore=ToStoreCode,@DocumentDate=VoucherDate,@VoucherType=VoucherType
        FROM dbo.POS_InventoryVoucherHD WHERE VoucherID=@VoucherId AND VoucherType IN ('TRANSFER','DAMAGE');
        IF @@ROWCOUNT<>1 OR @DocumentDate IS NULL
            THROW 51203, 'Could not identify one saved inventory voucher with a valid date.', 1;

        EXEC dbo.usp_ResolveInventoryFinancialYear @StoreCode,@DocumentDate,@YearId OUTPUT,@YearLabel OUTPUT;
        IF @VoucherType='TRANSFER'
            EXEC dbo.usp_ResolveInventoryFinancialYear @DestinationStore,@DocumentDate,@DestinationYearId OUTPUT,@DestinationYearLabel OUTPUT;
        UPDATE dbo.POS_InventoryVoucherHD
        SET FinancialYearId=@YearId, ToFinancialYearId=@DestinationYearId, FinancialYear=@YearLabel
        WHERE VoucherID=@VoucherId;
    END;
END;
GO

-- The established save procedures own stock, document numbering and rollback.
-- Add the year assignment at their validated pre-commit hook without replacing their bodies.
DECLARE @Hooks TABLE (Id int IDENTITY PRIMARY KEY, ProcName sysname, CallSql nvarchar(400));
INSERT @Hooks(ProcName,CallSql) VALUES
 (N'dbo.SP_SavePurchase',N'EXEC dbo.usp_AssignInventoryFinancialYear @StoreCode=@StoreCode,@DocumentType=N''Purchase'',@TransactionNo=@FinalTranNo;'),
 (N'dbo.SP_SavePurchaseReturn',N'EXEC dbo.usp_AssignInventoryFinancialYear @StoreCode=@StoreCode,@DocumentType=N''Purchase Return'',@TransactionNo=@FinalTransNo;'),
 (N'dbo.SP_SaveInventory',N'EXEC dbo.usp_AssignInventoryFinancialYear @StoreCode=@StoreCode,@DocumentType=N''Inventory'',@TransactionNo=@Ds_TransNo;'),
 (N'dbo.sp_POS_SaveTransferVoucherStoreWise',N'EXEC dbo.usp_AssignInventoryFinancialYear @VoucherId=@VoucherID;'),
 (N'dbo.sp_POS_SaveDamageVoucher',N'EXEC dbo.usp_AssignInventoryFinancialYear @VoucherId=@VoucherID;');

DECLARE @Row int=1,@Name sysname,@Call nvarchar(400),@Definition nvarchar(max),@Start int,@HookAt int,
        @Hook nvarchar(100)=N'EXEC dbo.usp_InventoryAssertChanged @Enforce=1;';
WHILE @Row<=(SELECT COUNT(*) FROM @Hooks)
BEGIN
    SELECT @Name=ProcName,@Call=CallSql FROM @Hooks WHERE Id=@Row;
    SET @Definition=OBJECT_DEFINITION(OBJECT_ID(@Name,N'P'));
    IF @Definition IS NULL THROW 51204, 'An inventory save procedure is missing or its definition is unavailable.', 1;
    IF CHARINDEX(@Call,@Definition)=0
    BEGIN
        SET @HookAt=CHARINDEX(@Hook,@Definition);
        IF @HookAt=0 OR CHARINDEX(@Hook,@Definition,@HookAt+LEN(@Hook))>0
            THROW 51205, 'An inventory save procedure differs from the expected version. Review its pre-commit hook before applying this migration.', 1;
        SET @Definition=STUFF(@Definition,@HookAt,0,@Call+CHAR(13)+CHAR(10)+N'        ');

        SET @Start=CHARINDEX(N'CREATE OR ALTER ',@Definition);
        IF @Start>0
            SET @Definition=STUFF(@Definition,@Start,LEN(N'CREATE OR ALTER '),N'ALTER ');
        ELSE
        BEGIN
            SET @Start=CHARINDEX(N'CREATE PROC',@Definition);
            IF @Start>0 SET @Definition=STUFF(@Definition,@Start,LEN(N'CREATE'),N'ALTER');
            ELSE IF CHARINDEX(N'ALTER PROC',@Definition)=0
                THROW 51206, 'Unable to identify an inventory procedure declaration.', 1;
        END;
        EXEC sys.sp_executesql @Definition;
    END;
    SET @Row+=1;
END;
COMMIT TRANSACTION;
GO
