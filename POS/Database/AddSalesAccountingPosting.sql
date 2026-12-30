-- Run against the POS database after the Accounts financial-year upgrade.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ACC_FinancialYear', N'U') IS NULL
    OR COL_LENGTH(N'dbo.ACC_Period', N'FinancialYearId') IS NULL
    OR COL_LENGTH(N'dbo.ACC_Journal', N'VoucherNo') IS NULL
    THROW 51000, 'Install the Accounts financial-year and voucher-number schema before sales posting.', 1;

-- Extend the existing voucher check without replacing the site's allowed manual types.
DECLARE @VoucherCheck sysname, @VoucherDefinition nvarchar(max), @VoucherSql nvarchar(max);
SELECT @VoucherCheck=name, @VoucherDefinition=definition
FROM sys.check_constraints
WHERE parent_object_id=OBJECT_ID(N'dbo.ACC_Journal') AND definition LIKE N'%VoucherType%';
IF @@ROWCOUNT <> 1
    THROW 51009, 'Expected exactly one voucher type check on ACC_Journal.', 1;
IF @VoucherDefinition NOT LIKE N'%''SalesReturn''%' OR @VoucherDefinition NOT LIKE N'%''Sales''%'
BEGIN
    SET @VoucherSql=N'ALTER TABLE dbo.ACC_Journal DROP CONSTRAINT '+QUOTENAME(@VoucherCheck)
        +N'; ALTER TABLE dbo.ACC_Journal WITH CHECK ADD CONSTRAINT '+QUOTENAME(@VoucherCheck)
        +N' CHECK ('+@VoucherDefinition+N' OR VoucherType IN (''Sales'',''SalesReturn''));';
    EXEC sys.sp_executesql @VoucherSql;
END;

IF COL_LENGTH(N'dbo.POS_DayMast', N'FinancialYearId') IS NULL
    ALTER TABLE dbo.POS_DayMast ADD FinancialYearId int NULL;

IF OBJECT_ID(N'dbo.ACC_SalesPostingSetup', N'U') IS NULL
    CREATE TABLE dbo.ACC_SalesPostingSetup
    (
        CompanyId int PRIMARY KEY REFERENCES dbo.POS_AppCompany(id),
        IsEnabled bit NOT NULL DEFAULT 0
    );

IF OBJECT_ID(N'dbo.ACC_SalesPostingAccount', N'U') IS NULL
    CREATE TABLE dbo.ACC_SalesPostingAccount
    (
        CompanyId int NOT NULL REFERENCES dbo.ACC_SalesPostingSetup(CompanyId),
        PostingRole varchar(20) NOT NULL CHECK (PostingRole IN
            ('Sales','SalesReturn','Cash','Knet','Link','Visa','Master','Amex','Coupon','Receivable')),
        AccountId int NOT NULL,
        PRIMARY KEY (CompanyId, PostingRole),
        FOREIGN KEY (CompanyId, AccountId) REFERENCES dbo.ACC_Account(CompanyId, Id)
    );

IF OBJECT_ID(N'dbo.ACC_SalesPosting', N'U') IS NULL
    CREATE TABLE dbo.ACC_SalesPosting
    (
        InvoiceId int PRIMARY KEY REFERENCES dbo.POS_DayMast(id),
        CompanyId int NOT NULL,
        JournalId int NOT NULL,
        UNIQUE (CompanyId, JournalId),
        FOREIGN KEY (CompanyId, JournalId) REFERENCES dbo.ACC_Journal(CompanyId, Id)
    );
GO

CREATE OR ALTER PROCEDURE dbo.usp_PostPosSalesAccounting
    @StoreCode nvarchar(64),
    @PosNo int,
    @InvoiceNo int,
    @IsReturn bit,
    @CashIncludesChange bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_WARNINGS ON;
    SET ANSI_PADDING ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1
        THROW 51001, 'POS accounting posting requires the active invoice transaction.', 1;

    -- Match AccountsController.FindCompany. All terminals in the store share its ledger.
    DECLARE @CompanyId int =
        (SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@StoreCode ORDER BY id);
    IF NOT EXISTS (SELECT 1 FROM dbo.ACC_SalesPostingSetup WITH (HOLDLOCK)
                   WHERE CompanyId=@CompanyId AND IsEnabled=1)
       OR (SELECT COUNT(*) FROM dbo.ACC_SalesPostingAccount m WITH (HOLDLOCK)
           JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
           WHERE m.CompanyId=@CompanyId AND a.IsActive=1 AND a.IsGroup=0
             AND m.PostingRole IN ('Sales','SalesReturn','Cash','Knet','Link')) <> 5
        THROW 51010, 'Sales and returns are unavailable until accounting setup is complete. Ask an administrator to declare all ledgers and enable posting in Accounts > Administration > Sales Posting Setup for this store.', 1;

    DECLARE @InvoiceId int, @Date date, @Actor nvarchar(128), @Amount decimal(19,3),
            @Cash decimal(19,3), @Knet decimal(19,3), @Link decimal(19,3),
            @Visa decimal(19,3), @Master decimal(19,3), @Amex decimal(19,3),
            @Coupon decimal(19,3), @Customer int, @Change decimal(19,3);

    SELECT @InvoiceId=id, @Date=TRY_CONVERT(date,CONVERT(char(8),Ds_DateNo),112),
           @Actor=COALESCE(NULLIF(Ds_Cashier,N''),N'POS'), @Amount=ISNULL(Ds_Amount,0),
           @Cash=ISNULL(Ds_Cash,0), @Knet=ISNULL(Ds_Knet,0), @Link=ISNULL(Ds_Link,0),
           @Visa=ISNULL(Ds_Visa,0), @Master=ISNULL(Ds_Master,0), @Amex=ISNULL(Ds_AmEx,0),
           @Coupon=ISNULL(Ds_Coupon,0), @Customer=ISNULL(Ds_CustCode,0),
           @Change=ISNULL(Ds_Change,0)
    FROM dbo.POS_DayMast
    WHERE Store_No=@StoreCode AND Ds_PosNo=@PosNo AND Ds_InvoiceNo=@InvoiceNo;
    IF @@ROWCOUNT <> 1 OR @Date IS NULL
        THROW 51002, 'Accounting requires exactly one invoice header with a valid date.', 1;

    IF EXISTS (SELECT 1 FROM dbo.ACC_SalesPosting WHERE InvoiceId=@InvoiceId)
        RETURN;

    DECLARE @PeriodId int, @YearId int;
    SELECT @PeriodId=p.Id, @YearId=y.Id
    FROM dbo.ACC_Period p WITH (HOLDLOCK)
    JOIN dbo.ACC_FinancialYear y WITH (HOLDLOCK)
      ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
    WHERE p.CompanyId=@CompanyId AND p.IsLocked=0
      AND @Date BETWEEN p.StartDate AND p.EndDate
      AND @Date BETWEEN y.StartDate AND y.EndDate;
    IF @@ROWCOUNT <> 1
        THROW 51003, 'Configure exactly one open accounting period linked to a financial year for the invoice date.', 1;

    UPDATE dbo.POS_DayMast SET FinancialYearId=@YearId WHERE id=@InvoiceId;

    DECLARE @Direction int=CASE WHEN @IsReturn=1 THEN -1 ELSE 1 END,
            @Net decimal(19,3), @Outstanding decimal(19,3);
    SET @Net=@Amount*@Direction;
    SET @Cash=@Cash*@Direction;
    SET @Knet=@Knet*@Direction;
    SET @Link=@Link*@Direction;
    SET @Visa=@Visa*@Direction;
    SET @Master=@Master*@Direction;
    SET @Amex=@Amex*@Direction;
    SET @Coupon=@Coupon*@Direction;
    -- The legacy POS stores tendered cash. Touch POS stores applied cash.
    IF @CashIncludesChange=1 AND @IsReturn=0
       AND @Cash+@Knet+@Link+@Visa+@Master+@Amex+@Coupon>@Net
       AND @Change>0
        SET @Cash=@Cash-@Change;
    SET @Outstanding=@Net-(@Cash+@Knet+@Link+@Visa+@Master+@Amex+@Coupon);

    IF @Net<0 OR @Cash<0 OR @Knet<0 OR @Link<0 OR @Visa<0 OR @Master<0 OR @Amex<0 OR @Coupon<0
       OR @Outstanding<0 OR (@Outstanding>0 AND (@IsReturn=1 OR @Customer<=0))
        THROW 51004, 'Invoice payment amounts do not reconcile for accounting posting.', 1;
    -- A fully discounted sale has a year but no nonzero monetary journal in this posting model.
    IF @Net=0 RETURN;

    DECLARE @Lines TABLE (LineNumber smallint PRIMARY KEY, PostingRole varchar(20), Amount decimal(19,3));
    INSERT @Lines(LineNumber,PostingRole,Amount)
    SELECT LineNumber, PostingRole, Amount FROM (VALUES
        (1,CASE WHEN @IsReturn=1 THEN 'SalesReturn' ELSE 'Sales' END,-@Net*@Direction),
        (2,'Cash',@Cash*@Direction),(3,'Knet',@Knet*@Direction),(4,'Link',@Link*@Direction),
        (5,'Visa',@Visa*@Direction),(6,'Master',@Master*@Direction),
        (7,'Amex',@Amex*@Direction),(8,'Coupon',@Coupon*@Direction),
        (9,'Receivable',@Outstanding)
    ) entries(LineNumber,PostingRole,Amount) WHERE Amount<>0;

    DECLARE @MissingRole varchar(20);
    SELECT TOP (1) @MissingRole=l.PostingRole
    FROM @Lines l
    LEFT JOIN dbo.ACC_SalesPostingAccount m WITH (HOLDLOCK)
      ON m.CompanyId=@CompanyId AND m.PostingRole=l.PostingRole
    LEFT JOIN dbo.ACC_Account a WITH (HOLDLOCK)
      ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId AND a.IsActive=1 AND a.IsGroup=0
    WHERE a.Id IS NULL ORDER BY l.LineNumber;
    IF @MissingRole IS NOT NULL
    BEGIN
        DECLARE @Message nvarchar(2048)=CONCAT(N'Configure an active posting ledger for ',@MissingRole,N'.');
        THROW 51005, @Message, 1;
    END;
    IF (SELECT SUM(Amount) FROM @Lines)<>0
        THROW 51006, 'The sales accounting journal is not balanced.', 1;

    DECLARE @VoucherNo varchar(40)=CONCAT(CASE WHEN @IsReturn=1 THEN 'POS-RET-' ELSE 'POS-SALE-' END,@InvoiceId),
            @Narration nvarchar(500)=CONCAT(CASE WHEN @IsReturn=1 THEN N'Sales return' ELSE N'Sale' END,
                N' ',@InvoiceNo,N' / Store ',@StoreCode,N' / POS ',@PosNo),
            @JournalId int;
    INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,IsPosted,CreatedBy,PostedBy,PostedUtc,VoucherNo)
    VALUES(@CompanyId,@PeriodId,@Date,CASE WHEN @IsReturn=1 THEN 'SalesReturn' ELSE 'Sales' END,
           @Narration,1,@Actor,@Actor,SYSUTCDATETIME(),@VoucherNo);
    SET @JournalId=CONVERT(int,SCOPE_IDENTITY());

    INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
    SELECT @CompanyId,@JournalId,l.LineNumber,m.AccountId,
           CASE WHEN l.Amount>0 THEN l.Amount ELSE 0 END,
           CASE WHEN l.Amount<0 THEN -l.Amount ELSE 0 END
    FROM @Lines l JOIN dbo.ACC_SalesPostingAccount m
      ON m.CompanyId=@CompanyId AND m.PostingRole=l.PostingRole;

    INSERT dbo.ACC_SalesPosting(InvoiceId,CompanyId,JournalId) VALUES(@InvoiceId,@CompanyId,@JournalId);
    INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details)
    VALUES(@CompanyId,'Journal',@JournalId,'POS_POST',@Actor,@Narration);
END;
GO
UPDATE j
SET VoucherType=CASE WHEN h.Ds_Amount<0 THEN 'SalesReturn' ELSE 'Sales' END
FROM dbo.ACC_SalesPosting p
JOIN dbo.ACC_Journal j ON j.CompanyId=p.CompanyId AND j.Id=p.JournalId
JOIN dbo.POS_DayMast h ON h.id=p.InvoiceId
WHERE j.VoucherType='Journal';

COMMIT TRANSACTION;
GO

/*
Store activation example (edit store and account codes before running).
Use the same company ID and active detail accounts shown in Accounts > Chart of Accounts.
Add rows for every tender the store accepts: Link, Visa, Master, Amex, Coupon, or Receivable.
Create an open period linked to the appropriate financial year before enabling.

SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @CompanyId int =
    (SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=N'YOUR-STORE' ORDER BY id);
IF @CompanyId IS NULL THROW 51007, 'Store company was not found.', 1;
IF NOT EXISTS (SELECT 1 FROM dbo.ACC_SalesPostingSetup WHERE CompanyId=@CompanyId)
    INSERT dbo.ACC_SalesPostingSetup(CompanyId) VALUES(@CompanyId);

DECLARE @Roles TABLE (PostingRole varchar(20) PRIMARY KEY, AccountCode nvarchar(30));
INSERT @Roles VALUES
    ('Sales',N'YOUR-SALES-CODE'), ('SalesReturn',N'YOUR-RETURNS-CODE'),
    ('Cash',N'YOUR-CASH-CODE'), ('Knet',N'YOUR-KNET-CODE'), ('Link',N'YOUR-LINK-CODE');
IF EXISTS (
    SELECT 1 FROM @Roles r LEFT JOIN dbo.ACC_Account a
      ON a.CompanyId=@CompanyId AND a.Code=r.AccountCode AND a.IsGroup=0 AND a.IsActive=1
    WHERE a.Id IS NULL
) THROW 51008, 'Every configured posting role needs an active detail ledger.', 1;

UPDATE m SET AccountId=a.Id
FROM dbo.ACC_SalesPostingAccount m JOIN @Roles r ON r.PostingRole=m.PostingRole
JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Code=r.AccountCode
WHERE m.CompanyId=@CompanyId;
INSERT dbo.ACC_SalesPostingAccount(CompanyId,PostingRole,AccountId)
SELECT @CompanyId,r.PostingRole,a.Id FROM @Roles r
JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=r.AccountCode
WHERE NOT EXISTS (SELECT 1 FROM dbo.ACC_SalesPostingAccount m
                  WHERE m.CompanyId=@CompanyId AND m.PostingRole=r.PostingRole);
UPDATE dbo.ACC_SalesPostingSetup SET IsEnabled=1 WHERE CompanyId=@CompanyId;
COMMIT TRANSACTION;
*/
