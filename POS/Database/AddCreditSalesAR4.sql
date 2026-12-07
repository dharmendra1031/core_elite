-- AR-4. Run in working database before deploying code. Credit mode is disabled by default.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.ACC_CustomerProfile',N'U') IS NULL OR OBJECT_ID(N'dbo.usp_PostPosSalesAccounting',N'P') IS NULL
    THROW 51025, 'Install AR foundation and sales accounting first.', 1;
 IF COL_LENGTH(N'dbo.ACC_SalesPostingSetup',N'CreditSalesEnabled') IS NULL
    ALTER TABLE dbo.ACC_SalesPostingSetup ADD CreditSalesEnabled bit NOT NULL CONSTRAINT DF_ACC_SalesPostingSetup_Credit DEFAULT(0);
 IF OBJECT_ID(N'dbo.ACC_CreditInvoice',N'U') IS NULL
    CREATE TABLE dbo.ACC_CreditInvoice(
       InvoiceId int NOT NULL PRIMARY KEY REFERENCES dbo.POS_DayMast(id),
       CompanyId int NOT NULL, AccountId int NOT NULL, JournalId int NOT NULL,
       InvoiceDate date NOT NULL, DueDate date NOT NULL, OriginalAmount decimal(19,3) NOT NULL,
       CONSTRAINT FK_ACC_CreditInvoice_Customer FOREIGN KEY(CompanyId,AccountId) REFERENCES dbo.ACC_CustomerLedger(CompanyId,AccountId),
       CONSTRAINT FK_ACC_CreditInvoice_Journal FOREIGN KEY(CompanyId,JournalId) REFERENCES dbo.ACC_Journal(CompanyId,Id),
       CONSTRAINT UQ_ACC_CreditInvoice_Journal UNIQUE(CompanyId,JournalId),
       CONSTRAINT CK_ACC_CreditInvoice_Amount CHECK(OriginalAmount>0 AND DueDate>=InvoiceDate)
    );
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ACC_CreditInvoice') AND name=N'IX_ACC_CreditInvoice_CompanyDate')
    CREATE INDEX IX_ACC_CreditInvoice_CompanyDate ON dbo.ACC_CreditInvoice(CompanyId,InvoiceDate,InvoiceId) INCLUDE(AccountId,DueDate,OriginalAmount,JournalId);
 EXEC sys.sp_executesql N'CREATE OR ALTER PROCEDURE [dbo].[usp_PostPosSalesAccounting]
    @StoreCode nvarchar(64),
    @PosNo int,
    @InvoiceNo int,
    @IsReturn bit,
    @CashIncludesChange bit = 0,
    @CreditAccountId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_WARNINGS ON;
    SET ANSI_PADDING ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1
        THROW 51001, ''POS accounting posting requires the active invoice transaction.'', 1;

    -- Match AccountsController.FindCompany. All terminals in the store share its ledger.
    DECLARE @CompanyId int =
        (SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@StoreCode ORDER BY id);
    IF NOT EXISTS (SELECT 1 FROM dbo.ACC_SalesPostingSetup WITH (HOLDLOCK)
                   WHERE CompanyId=@CompanyId AND IsEnabled=1)
       OR (SELECT COUNT(*) FROM dbo.ACC_SalesPostingAccount m WITH (HOLDLOCK)
           JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
           WHERE m.CompanyId=@CompanyId AND a.IsActive=1 AND a.IsGroup=0
             AND m.PostingRole IN (''Sales'',''SalesReturn'',''Cash'',''Knet'',''Link'')) <> 5
        THROW 51010, ''Sales and returns are unavailable until accounting setup is complete. Ask an administrator to declare all ledgers and enable posting in Accounts > Administration > Sales Posting Setup for this store.'', 1;

    DECLARE @InvoiceId int, @Date date, @Actor nvarchar(128), @Amount decimal(19,3),
            @Cash decimal(19,3), @Knet decimal(19,3), @Link decimal(19,3),
            @Visa decimal(19,3), @Master decimal(19,3), @Amex decimal(19,3),
            @Coupon decimal(19,3), @Customer int, @Change decimal(19,3);

    SELECT @InvoiceId=id, @Date=TRY_CONVERT(date,CONVERT(char(8),Ds_DateNo),112),
           @Actor=COALESCE(NULLIF(Ds_Cashier,N''''),N''POS''), @Amount=ISNULL(Ds_Amount,0),
           @Cash=ISNULL(Ds_Cash,0), @Knet=ISNULL(Ds_Knet,0), @Link=ISNULL(Ds_Link,0),
           @Visa=ISNULL(Ds_Visa,0), @Master=ISNULL(Ds_Master,0), @Amex=ISNULL(Ds_AmEx,0),
           @Coupon=ISNULL(Ds_Coupon,0), @Customer=ISNULL(Ds_CustCode,0),
           @Change=ISNULL(Ds_Change,0)
    FROM dbo.POS_DayMast
    WHERE Store_No=@StoreCode AND Ds_PosNo=@PosNo AND Ds_InvoiceNo=@InvoiceNo;
    IF @@ROWCOUNT <> 1 OR @Date IS NULL
        THROW 51002, ''Accounting requires exactly one invoice header with a valid date.'', 1;

    IF EXISTS (SELECT 1 FROM dbo.ACC_SalesPosting WHERE InvoiceId=@InvoiceId)
        RETURN;

    DECLARE @PaymentMode nvarchar(10), @OriginalPos int, @OriginalInvoice int;
    SELECT @PaymentMode=Ds_PayMode,@OriginalPos=Pre_PosNo,@OriginalInvoice=Pre_InvoiceNo
    FROM dbo.POS_DayMast WHERE id=@InvoiceId;
    IF @IsReturn=1 AND EXISTS(SELECT 1 FROM dbo.POS_DayMast h WHERE h.Store_No=@StoreCode
       AND h.Ds_PosNo=@OriginalPos AND h.Ds_InvoiceNo=@OriginalInvoice AND h.Ds_PayMode=''CREDIT'')
        THROW 51020, ''Credit sale returns require the receivables return workflow.'', 1;
    IF (@PaymentMode=''CREDIT'' AND @CreditAccountId IS NULL) OR
       (@CreditAccountId IS NOT NULL AND (ISNULL(@PaymentMode,'''')<>''CREDIT'' OR @IsReturn=1))
        THROW 51021, ''Invalid credit sale posting request.'', 1;
    DECLARE @PaymentDays int;
    IF @CreditAccountId IS NOT NULL
    BEGIN
        IF NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPostingSetup WITH (HOLDLOCK)
             WHERE CompanyId=@CompanyId AND IsEnabled=1 AND CreditSalesEnabled=1)
            THROW 51022, ''Credit sales are disabled for this company.'', 1;
        SELECT @PaymentDays=c.PaymentDays FROM dbo.ACC_CustomerProfile c WITH (HOLDLOCK)
        JOIN dbo.ACC_CustomerLedger m WITH (HOLDLOCK) ON m.CompanyId=c.CompanyId AND m.AccountId=c.AccountId
        JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
        WHERE c.CompanyId=@CompanyId AND c.AccountId=@CreditAccountId AND a.IsActive=1 AND a.IsGroup=0
          AND a.AccountType=''Asset'' AND a.CashBankType=''None'' AND a.IsControl=0
          AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount s WHERE s.CompanyId=a.CompanyId AND s.AccountId=a.Id);
        IF NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPostingAccount m WITH (HOLDLOCK)
             JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
             WHERE m.CompanyId=@CompanyId AND m.PostingRole=''Sales'' AND a.AccountType=''Revenue'' AND a.IsActive=1 AND a.IsGroup=0)
            THROW 51026, ''Credit sales require an active revenue posting ledger.'', 1;
        IF @PaymentDays IS NULL OR @PaymentDays<0 OR @PaymentDays>3650
            THROW 51023, ''Select a registered active customer with valid payment terms.'', 1;
    END;
    DECLARE @PeriodId int, @YearId int;
    SELECT @PeriodId=p.Id, @YearId=y.Id
    FROM dbo.ACC_Period p WITH (HOLDLOCK)
    JOIN dbo.ACC_FinancialYear y WITH (HOLDLOCK)
      ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
    WHERE p.CompanyId=@CompanyId AND p.IsLocked=0
      AND @Date BETWEEN p.StartDate AND p.EndDate
      AND @Date BETWEEN y.StartDate AND y.EndDate;
    IF @@ROWCOUNT <> 1
        THROW 51003, ''Configure exactly one open accounting period linked to a financial year for the invoice date.'', 1;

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
       OR @Outstanding<0 OR (@Outstanding>0 AND (@IsReturn=1 OR (@Customer<=0 AND @CreditAccountId IS NULL)))
        THROW 51004, ''Invoice payment amounts do not reconcile for accounting posting.'', 1;
    IF @CreditAccountId IS NOT NULL AND (@Net<=0 OR @Outstanding<>@Net OR @Customer<>0)
        THROW 51024, ''Credit mode must be a fully unpaid sale without a shareholder code.'', 1;
    -- A fully discounted sale has a year but no nonzero monetary journal in this posting model.
    IF @Net=0 RETURN;

    DECLARE @Lines TABLE (LineNumber smallint PRIMARY KEY, PostingRole varchar(20), Amount decimal(19,3));
    INSERT @Lines(LineNumber,PostingRole,Amount)
    SELECT LineNumber, PostingRole, Amount FROM (VALUES
        (1,CASE WHEN @IsReturn=1 THEN ''SalesReturn'' ELSE ''Sales'' END,-@Net*@Direction),
        (2,''Cash'',@Cash*@Direction),(3,''Knet'',@Knet*@Direction),(4,''Link'',@Link*@Direction),
        (5,''Visa'',@Visa*@Direction),(6,''Master'',@Master*@Direction),
        (7,''Amex'',@Amex*@Direction),(8,''Coupon'',@Coupon*@Direction),
        (9,''Receivable'',@Outstanding)
    ) entries(LineNumber,PostingRole,Amount) WHERE Amount<>0;

    DECLARE @MissingRole varchar(20);
    SELECT TOP (1) @MissingRole=l.PostingRole
    FROM @Lines l
    LEFT JOIN dbo.ACC_SalesPostingAccount m WITH (HOLDLOCK)
      ON m.CompanyId=@CompanyId AND m.PostingRole=l.PostingRole
    LEFT JOIN dbo.ACC_Account a WITH (HOLDLOCK)
      ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId AND a.IsActive=1 AND a.IsGroup=0
    WHERE a.Id IS NULL AND NOT (l.PostingRole=''Receivable'' AND @CreditAccountId IS NOT NULL) ORDER BY l.LineNumber;
    IF @MissingRole IS NOT NULL
    BEGIN
        DECLARE @Message nvarchar(2048)=CONCAT(N''Configure an active posting ledger for '',@MissingRole,N''.'');
        THROW 51005, @Message, 1;
    END;
    IF (SELECT SUM(Amount) FROM @Lines)<>0
        THROW 51006, ''The sales accounting journal is not balanced.'', 1;

    DECLARE @VoucherNo varchar(40)=CONCAT(CASE WHEN @IsReturn=1 THEN ''POS-RET-'' ELSE ''POS-SALE-'' END,@InvoiceId),
            @Narration nvarchar(500)=CONCAT(CASE WHEN @IsReturn=1 THEN N''Sales return'' ELSE N''Sale'' END,
                N'' '',@InvoiceNo,N'' / Store '',@StoreCode,N'' / POS '',@PosNo),
            @JournalId int;
    INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,IsPosted,CreatedBy,PostedBy,PostedUtc,VoucherNo)
    VALUES(@CompanyId,@PeriodId,@Date,CASE WHEN @IsReturn=1 THEN ''SalesReturn'' ELSE ''Sales'' END,
           @Narration,1,@Actor,@Actor,SYSUTCDATETIME(),@VoucherNo);
    SET @JournalId=CONVERT(int,SCOPE_IDENTITY());

    INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
    SELECT @CompanyId,@JournalId,l.LineNumber,CASE WHEN l.PostingRole=''Receivable'' AND @CreditAccountId IS NOT NULL THEN @CreditAccountId ELSE m.AccountId END,
           CASE WHEN l.Amount>0 THEN l.Amount ELSE 0 END,
           CASE WHEN l.Amount<0 THEN -l.Amount ELSE 0 END
    FROM @Lines l LEFT JOIN dbo.ACC_SalesPostingAccount m
      ON m.CompanyId=@CompanyId AND m.PostingRole=l.PostingRole;

    INSERT dbo.ACC_SalesPosting(InvoiceId,CompanyId,JournalId) VALUES(@InvoiceId,@CompanyId,@JournalId);
    IF @CreditAccountId IS NOT NULL
        INSERT dbo.ACC_CreditInvoice(InvoiceId,CompanyId,AccountId,JournalId,InvoiceDate,DueDate,OriginalAmount)
        VALUES(@InvoiceId,@CompanyId,@CreditAccountId,@JournalId,@Date,DATEADD(day,@PaymentDays,@Date),@Outstanding);
    INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details)
    VALUES(@CompanyId,''Journal'',@JournalId,''POS_POST'',@Actor,@Narration);
END;';
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
GO
-- Enable only after testing on a test database:
-- UPDATE dbo.ACC_SalesPostingSetup SET CreditSalesEnabled=1 WHERE CompanyId=<verified id> AND IsEnabled=1;
