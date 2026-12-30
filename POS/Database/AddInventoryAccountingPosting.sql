-- Execute with sqlcmd -b after supplier accounts, inventory mappings and financial years.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.ACC_SupplierAccount',N'U') IS NULL OR OBJECT_ID(N'dbo.ACC_InventoryPostingAccount',N'U') IS NULL
   OR OBJECT_ID(N'dbo.usp_AssignInventoryFinancialYear',N'P') IS NULL
    THROW 51300, 'Install supplier accounts, inventory posting accounts and inventory financial years first.', 1;

DECLARE @Name sysname,@Check nvarchar(max),@Sql nvarchar(max);
SELECT @Name=name,@Check=definition FROM sys.check_constraints
WHERE parent_object_id=OBJECT_ID(N'dbo.ACC_Journal') AND definition LIKE N'%VoucherType%';
IF @@ROWCOUNT<>1 THROW 51301,'Expected one accounting voucher-type constraint.',1;
IF @Check NOT LIKE N'%''StockDamage''%'
BEGIN
    SET @Sql=N'ALTER TABLE dbo.ACC_Journal DROP CONSTRAINT '+QUOTENAME(@Name)
        +N'; ALTER TABLE dbo.ACC_Journal WITH CHECK ADD CONSTRAINT '+QUOTENAME(@Name)
        +N' CHECK ('+@Check+N' OR VoucherType IN (''Purchase'',''PurchaseReturn'',''OpeningStock'',''StockDamage''));';
    EXEC sys.sp_executesql @Sql;
END;

IF OBJECT_ID(N'dbo.ACC_InventoryPosting',N'U') IS NULL
    CREATE TABLE dbo.ACC_InventoryPosting
    (
        CompanyId int NOT NULL,
        StoreCode nvarchar(64) NOT NULL,
        DocumentType varchar(16) NOT NULL,
        DocumentNo int NOT NULL,
        JournalId int NOT NULL,
        PRIMARY KEY (CompanyId,StoreCode,DocumentType,DocumentNo,JournalId),
        UNIQUE (CompanyId,JournalId),
        FOREIGN KEY (CompanyId,JournalId) REFERENCES dbo.ACC_Journal(CompanyId,Id)
    );
GO

CREATE OR ALTER PROCEDURE dbo.usp_ResolveInventoryPostingLedgers
    @DocumentType varchar(16), @StoreCode nvarchar(64), @Tender nvarchar(20)=NULL,
    @Supplier nvarchar(50)=NULL, @SourcePurchaseTransNo int=NULL,
    @Debit int=NULL OUTPUT, @Credit int=NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51302,'Inventory posting requires the active document transaction.',1;

    DECLARE @Company int=(SELECT TOP(1) id FROM dbo.POS_AppCompany WHERE Store_Code=@StoreCode ORDER BY id);
    SET @Tender=UPPER(LTRIM(RTRIM(@Tender)));
    IF @DocumentType='PurchaseReturn' AND NULLIF(@Tender,N'') IS NULL
        SELECT @Tender=UPPER(LTRIM(RTRIM(InvType))) FROM dbo.POS_PurchaseHD
        WHERE Store_Code=@StoreCode AND Doc_Type='Purchase' AND Ds_TransNo=@SourcePurchaseTransNo;

    DECLARE @Inventory int,@Offset int,@Role varchar(20);
    SET @Role=CASE @DocumentType WHEN 'OpeningStock' THEN 'OpeningStockOffset' WHEN 'StockDamage' THEN 'DamageExpense'
        ELSE CASE @Tender WHEN 'CASH' THEN 'Cash' WHEN 'CREDIT' THEN 'SupplierPayable' END END;
    IF @Role IS NULL THROW 51309,'Select Cash or Credit for inventory accounting posting.',1;

    SELECT @Inventory=a.Id FROM dbo.ACC_InventoryPostingAccount m WITH (HOLDLOCK)
    JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
    WHERE m.CompanyId=@Company AND m.PostingRole='Inventory' AND a.IsActive=1 AND a.IsGroup=0 AND a.AccountType='Asset';
    IF @Inventory IS NULL
        THROW 51311,'Inventory posting setup required. Ask an administrator to declare the Inventory Asset ledger in Accounts > Administration > Inventory Posting Setup for this store, then retry.',1;
    IF @Role='SupplierPayable'
    BEGIN
        SELECT @Offset=a.Id FROM dbo.POS_Suppliers s
        JOIN dbo.ACC_SupplierAccount l WITH (HOLDLOCK) ON l.SupplierId=s.id AND l.CompanyId=@Company
        JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
        WHERE s.SUPP_CODE=@Supplier AND (s.StoreCode=@StoreCode OR s.StoreCode IS NULL)
            AND a.IsActive=1 AND a.IsGroup=0 AND a.AccountType='Liability';
        IF @@ROWCOUNT<>1 THROW 51310,'Inventory posting setup required. Ask an administrator to create or link the supplier payable ledger for this store in Supplier Creation, then retry.',1;
    END
    ELSE
        SELECT @Offset=a.Id FROM dbo.ACC_InventoryPostingAccount m WITH (HOLDLOCK)
        JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
        WHERE m.CompanyId=@Company AND m.PostingRole=@Role AND a.IsActive=1 AND a.IsGroup=0
            AND (@Role<>'Cash' OR a.AccountType='Asset') AND (@Role<>'DamageExpense' OR a.AccountType='Expense');
    IF @Offset IS NULL OR @Inventory=@Offset
        THROW 51311,'Inventory posting setup required. Ask an administrator to declare the required ledgers in Accounts > Administration > Inventory Posting Setup for this store, then retry.',1;

    SET @Debit=CASE WHEN @DocumentType IN ('PurchaseReturn','StockDamage') THEN @Offset ELSE @Inventory END;
    SET @Credit=CASE WHEN @DocumentType IN ('PurchaseReturn','StockDamage') THEN @Inventory ELSE @Offset END;
END;
GO

CREATE OR ALTER PROCEDURE dbo.usp_PostInventoryAccounting
    @DocumentType varchar(16), @DocumentNo int, @Actor nvarchar(128),
    @StoreCode nvarchar(64)=NULL, @Cancel bit=0, @SourcePurchaseTransNo int=NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_WARNINGS ON;
    SET ANSI_PADDING ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51302,'Inventory posting requires the active document transaction.',1;
    IF @DocumentType IS NULL OR @DocumentType NOT IN ('Purchase','PurchaseReturn','OpeningStock','StockDamage')
        THROW 51303,'Unsupported inventory accounting document.',1;

    DECLARE @Date date,@Year int,@Amount decimal(19,3),@Tender nvarchar(20),@Supplier nvarchar(50),
            @Status nvarchar(20),@LegacyType nvarchar(30),@VoucherNo int=@DocumentNo;
    IF @DocumentType='StockDamage'
    BEGIN
        SELECT @StoreCode=FromStoreCode,@Date=VoucherDate,@Year=FinancialYearId,
            @Amount=NetCost,@Status=Status,@VoucherNo=VoucherNo
        FROM dbo.POS_InventoryVoucherHD WITH (UPDLOCK,HOLDLOCK) WHERE VoucherID=@DocumentNo AND VoucherType='DAMAGE';
        IF @@ROWCOUNT<>1 OR ISNULL(@Status,'')<>CASE WHEN @Cancel=1 THEN 'CANCELLED' ELSE 'POSTED' END
            THROW 51304,'Could not identify the saved damage voucher for accounting.',1;
    END
    ELSE
    BEGIN
        SET @LegacyType=CASE @DocumentType WHEN 'PurchaseReturn' THEN N'Purchase Return' WHEN 'OpeningStock' THEN N'Inventory' ELSE N'Purchase' END;
        SELECT @Date=COALESCE(TRY_CONVERT(date,CONVERT(char(8),Ds_DateNo),112),TRY_CONVERT(date,Ds_Date,23)),
               @Year=FinancialYearId,@Amount=NetTotal,@Tender=UPPER(LTRIM(RTRIM(InvType))),@Supplier=SUPP_CODE
        FROM dbo.POS_PurchaseHD WITH (UPDLOCK,HOLDLOCK)
        WHERE Store_Code=@StoreCode AND Doc_Type=@LegacyType AND Ds_TransNo=@DocumentNo;
        IF @@ROWCOUNT<>1 THROW 51304,'Could not identify the saved inventory document for accounting.',1;
    END;

    DECLARE @Company int=(SELECT TOP(1) id FROM dbo.POS_AppCompany WHERE Store_Code=@StoreCode ORDER BY id);
    DECLARE @OldJournal int,@OldDate date,@Period int,@ResolvedYear int,@Label nvarchar(20),@Journal int,
            @Number varchar(50),@Narration nvarchar(500);
    SELECT @OldJournal=j.Id,@OldDate=j.JournalDate
    FROM dbo.ACC_InventoryPosting p WITH (UPDLOCK,HOLDLOCK)
    JOIN dbo.ACC_Journal j ON j.CompanyId=p.CompanyId AND j.Id=p.JournalId
    WHERE p.CompanyId=@Company AND p.StoreCode=@StoreCode AND p.DocumentType=@DocumentType AND p.DocumentNo=@DocumentNo
        AND j.ReversesId IS NULL
        AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id);
    IF @@ROWCOUNT>1 THROW 51305,'Multiple active inventory journals exist for this document.',1;

    IF @OldJournal IS NOT NULL
    BEGIN
        IF @Cancel=1 SET @OldDate=CONVERT(date,GETDATE());
        EXEC dbo.usp_ResolveInventoryFinancialYear @StoreCode,@OldDate,@ResolvedYear OUTPUT,@Label OUTPUT;
        SELECT @Period=Id FROM dbo.ACC_Period WHERE CompanyId=@Company AND FinancialYearId=@ResolvedYear
            AND IsLocked=0 AND @OldDate BETWEEN StartDate AND EndDate;
        SET @Number=CONCAT('INVR-',REPLACE(CONVERT(char(36),NEWID()),'-',''));
        SET @Narration=CONCAT(N'Inventory reversal / ',@DocumentType,N' ',@VoucherNo,N' / Store ',@StoreCode);
        INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,IsPosted,ReversesId,CreatedBy,PostedBy,PostedUtc,VoucherNo)
        VALUES(@Company,@Period,@OldDate,'Reversal',@Narration,1,@OldJournal,@Actor,@Actor,SYSUTCDATETIME(),@Number);
        SET @Journal=CONVERT(int,SCOPE_IDENTITY());
        INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
        SELECT @Company,@Journal,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
        WHERE CompanyId=@Company AND JournalId=@OldJournal;
        IF @@ROWCOUNT<>2 THROW 51306,'The original inventory journal does not have the expected lines.',1;
        INSERT dbo.ACC_InventoryPosting VALUES(@Company,@StoreCode,@DocumentType,@DocumentNo,@Journal);
        INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details)
        VALUES(@Company,'Journal',@Journal,'INVENTORY_REVERSE',@Actor,@Narration);
    END;
    IF @Cancel=1 RETURN;

    IF @Year IS NULL OR @Date IS NULL OR @Amount IS NULL OR (@Amount<0 AND @DocumentType<>'PurchaseReturn')
        THROW 51307,'The inventory document is missing a valid financial year, date or amount.',1;
    SET @Amount=ABS(@Amount);
    IF @Amount=0 RETURN;
    SET @Period=NULL;
    SELECT @Period=Id FROM dbo.ACC_Period WITH (HOLDLOCK) WHERE CompanyId=@Company AND FinancialYearId=@Year
        AND IsLocked=0 AND @Date BETWEEN StartDate AND EndDate;
    IF @@ROWCOUNT<>1 THROW 51308,'The inventory document requires one open accounting period.',1;

    DECLARE @Debit int,@Credit int;
    EXEC dbo.usp_ResolveInventoryPostingLedgers @DocumentType,@StoreCode,@Tender,@Supplier,@SourcePurchaseTransNo,@Debit OUTPUT,@Credit OUTPUT;
    SET @Number=CONCAT('INV-',REPLACE(CONVERT(char(36),NEWID()),'-',''));
    SET @Narration=CONCAT(@DocumentType,N' ',@VoucherNo,N' / Store ',@StoreCode);
    INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,IsPosted,CreatedBy,PostedBy,PostedUtc,VoucherNo)
    VALUES(@Company,@Period,@Date,@DocumentType,@Narration,1,@Actor,@Actor,SYSUTCDATETIME(),@Number);
    SET @Journal=CONVERT(int,SCOPE_IDENTITY());
    INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
    VALUES(@Company,@Journal,1,@Debit,@Amount,0),(@Company,@Journal,2,@Credit,0,@Amount);
    INSERT dbo.ACC_InventoryPosting VALUES(@Company,@StoreCode,@DocumentType,@DocumentNo,@Journal);
    INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details)
    VALUES(@Company,'Journal',@Journal,'INVENTORY_POST',@Actor,@Narration);
END;
GO

-- Extend the installed save procedures at their existing transaction boundary.
DECLARE @Hooks TABLE(Id int IDENTITY PRIMARY KEY, ProcName sysname, CallSql nvarchar(400), CheckSql nvarchar(400));
INSERT @Hooks(ProcName,CallSql,CheckSql) VALUES
 (N'dbo.SP_SavePurchase',N'EXEC dbo.usp_PostInventoryAccounting ''Purchase'',@FinalTranNo,@UserName,@StoreCode;',
    N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''Purchase'',@StoreCode,@InvType,@SUPP_CODE;'),
 (N'dbo.SP_SavePurchaseReturn',N'EXEC dbo.usp_PostInventoryAccounting ''PurchaseReturn'',@FinalTransNo,@UserName,@StoreCode,@SourcePurchaseTransNo=@SourcePurchaseTransNo;',
    N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''PurchaseReturn'',@StoreCode,@InvType,@SUPP_CODE,@SourcePurchaseTransNo;'),
 (N'dbo.SP_SaveInventory',N'EXEC dbo.usp_PostInventoryAccounting ''OpeningStock'',@Ds_TransNo,@UserName,@StoreCode;',
    N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''OpeningStock'',@StoreCode;'),
 (N'dbo.sp_POS_SaveDamageVoucher',N'EXEC dbo.usp_PostInventoryAccounting ''StockDamage'',@VoucherID,@UserName;',
    N'EXEC dbo.usp_ResolveInventoryPostingLedgers ''StockDamage'',@FromStoreCode;'),
 (N'dbo.sp_POS_CancelDamageVoucher',N'EXEC dbo.usp_PostInventoryAccounting ''StockDamage'',@VoucherID,@UserName,@Cancel=1;',NULL);
DECLARE @Row int=1,@Name sysname,@Call nvarchar(400),@Precheck nvarchar(400),@Definition nvarchar(max),@At int,@Start int,
        @Hook nvarchar(100)=N'EXEC dbo.usp_InventoryAssertChanged @Enforce=1;',
        @BeforeWrites nvarchar(100)=N'EXEC dbo.usp_InventoryBegin;';
WHILE @Row<=(SELECT COUNT(*) FROM @Hooks)
BEGIN
    SELECT @Name=ProcName,@Call=CallSql,@Precheck=CheckSql FROM @Hooks WHERE Id=@Row;
    SET @Definition=OBJECT_DEFINITION(OBJECT_ID(@Name,N'P'));
    IF @Definition IS NULL THROW 51312,'An inventory procedure definition is missing.',1;
    IF CHARINDEX(@Call,@Definition)=0
       OR (@Precheck IS NOT NULL AND CHARINDEX(@Precheck,@Definition)=0)
    BEGIN
        IF CHARINDEX(@Call,@Definition)=0
        BEGIN
        SET @At=CHARINDEX(@Hook,@Definition);
        IF @At=0 OR CHARINDEX(@Hook,@Definition,@At+LEN(@Hook))>0
           OR (@Row<5 AND (CHARINDEX(N'EXEC dbo.usp_AssignInventoryFinancialYear',@Definition)=0
                 OR CHARINDEX(N'EXEC dbo.usp_AssignInventoryFinancialYear',@Definition)>@At))
            THROW 51313,'Inventory save procedure has an unexpected version or missing financial-year hook.',1;
        SET @Definition=STUFF(@Definition,@At,0,@Call+CHAR(13)+CHAR(10)+N'        ');
        END;
        IF @Precheck IS NOT NULL AND CHARINDEX(@Precheck,@Definition)=0
        BEGIN
            SET @At=CHARINDEX(@BeforeWrites,@Definition);
            IF @At=0 OR CHARINDEX(@BeforeWrites,@Definition,@At+LEN(@BeforeWrites))>0
                THROW 51315,'Could not locate the inventory pre-save validation point.',1;
            SET @Definition=STUFF(@Definition,@At,0,@Precheck+CHAR(13)+CHAR(10)+N'        ');
        END;
        SET @Start=CHARINDEX(N'CREATE OR ALTER ',@Definition);
        IF @Start>0 SET @Definition=STUFF(@Definition,@Start,LEN(N'CREATE OR ALTER '),N'ALTER ');
        ELSE
        BEGIN
            SET @Start=CHARINDEX(N'CREATE PROC',@Definition);
            IF @Start>0 SET @Definition=STUFF(@Definition,@Start,LEN(N'CREATE'),N'ALTER');
            ELSE IF CHARINDEX(N'ALTER PROC',@Definition)=0 THROW 51314,'Unexpected inventory procedure declaration.',1;
        END;
        EXEC sys.sp_executesql @Definition;
    END;
    SET @Row+=1;
END;
COMMIT TRANSACTION;
GO
