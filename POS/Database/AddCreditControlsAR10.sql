-- AR-10. Apply after AR-9, before deploying the updated source files.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRY
 BEGIN TRAN;
 IF COL_LENGTH('dbo.ACC_SalesPostingSetup','CreditSalesEnabled') IS NULL OR OBJECT_ID('dbo.ACC_CreditInvoiceBalance','V') IS NULL
 OR OBJECT_ID('dbo.ACC_ReceiptAllocation','U') IS NULL OR OBJECT_ID('dbo.ACC_NoteAllocation','U') IS NULL
 OR OBJECT_ID('dbo.ACC_CustomerProfile','U') IS NULL OR OBJECT_ID('dbo.usp_PostPosSalesAccounting','P') IS NULL
 THROW 51034,'Apply AR-4 through AR-7 before AR-10.',1;
 IF COL_LENGTH('dbo.ACC_SalesPostingSetup','EnforceCreditLimit') IS NULL
 ALTER TABLE dbo.ACC_SalesPostingSetup ADD EnforceCreditLimit bit NOT NULL CONSTRAINT DF_ACC_SalesPostingSetup_EnforceCreditLimit DEFAULT(1);
 IF COL_LENGTH('dbo.ACC_SalesPostingSetup','BlockOverdueCreditSales') IS NULL
 ALTER TABLE dbo.ACC_SalesPostingSetup ADD BlockOverdueCreditSales bit NOT NULL CONSTRAINT DF_ACC_SalesPostingSetup_BlockOverdue DEFAULT(0);
 EXEC sys.sp_executesql N'CREATE OR ALTER FUNCTION dbo.fn_ARCreditStatus(@CompanyId int,@AccountId int,@AsOf date)
RETURNS TABLE AS RETURN
(
 WITH InvoiceTotals AS (
    SELECT CONVERT(decimal(28,3),COALESCE(SUM(CASE WHEN b.Outstanding>0 THEN b.Outstanding ELSE 0 END),0)) GrossOutstanding
    FROM dbo.ACC_CreditInvoice c JOIN dbo.ACC_CreditInvoiceBalance b ON b.CompanyId=c.CompanyId AND b.InvoiceId=c.InvoiceId
    JOIN dbo.ACC_Journal j ON j.CompanyId=c.CompanyId AND j.Id=c.JournalId AND j.IsPosted=1
    WHERE c.CompanyId=@CompanyId AND c.AccountId=@AccountId
    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal z WHERE z.CompanyId=j.CompanyId AND z.ReversesId=j.Id AND z.IsPosted=1)
 ), Ledger AS (
    SELECT CONVERT(decimal(28,3),COALESCE(SUM(CONVERT(decimal(28,3),l.Debit)-CONVERT(decimal(28,3),l.Credit)),0)) NetLedger
    FROM dbo.ACC_JournalLine l JOIN dbo.ACC_Journal j ON j.CompanyId=l.CompanyId AND j.Id=l.JournalId
    WHERE l.CompanyId=@CompanyId AND l.AccountId=@AccountId AND j.IsPosted=1
 ), ActiveJournal AS (
    SELECT j.Id,j.VoucherType FROM dbo.ACC_Journal j
    WHERE j.CompanyId=@CompanyId AND j.IsPosted=1 AND j.ReversesId IS NULL AND j.JournalDate<=@AsOf
    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal z WHERE z.CompanyId=j.CompanyId AND z.ReversesId=j.Id AND z.IsPosted=1 AND z.JournalDate<=@AsOf)
 ), OverdueInvoices AS (
    SELECT CONVERT(decimal(28,3),c.OriginalAmount)+CONVERT(decimal(28,3),COALESCE(n.Adjusted,0))-CONVERT(decimal(28,3),COALESCE(r.Paid,0)) Outstanding
    FROM dbo.ACC_CreditInvoice c JOIN ActiveJournal j ON j.Id=c.JournalId
    OUTER APPLY (SELECT SUM(a.Amount) Paid FROM dbo.ACC_ReceiptAllocation a JOIN ActiveJournal x ON x.Id=a.ReceiptJournalId AND x.VoucherType=''Receipt''
      WHERE a.CompanyId=c.CompanyId AND a.InvoiceId=c.InvoiceId AND a.AllocationDate<=@AsOf) r
    OUTER APPLY (SELECT SUM(CASE WHEN x.VoucherType=''DebitNote'' THEN a.Amount ELSE -a.Amount END) Adjusted FROM dbo.ACC_NoteAllocation a
      JOIN ActiveJournal x ON x.Id=a.NoteJournalId AND x.VoucherType IN (''DebitNote'',''CreditNote'')
      WHERE a.CompanyId=c.CompanyId AND a.InvoiceId=c.InvoiceId AND a.AllocationDate<=@AsOf) n
    WHERE c.CompanyId=@CompanyId AND c.AccountId=@AccountId AND c.InvoiceDate<=@AsOf AND c.DueDate<@AsOf
 ), Overdue AS (
    SELECT CONVERT(decimal(28,3),COALESCE(SUM(CASE WHEN Outstanding>0 THEN Outstanding ELSE 0 END),0)) Overdue FROM OverdueInvoices
 )
 SELECT CONVERT(decimal(28,3),p.CreditLimit) CreditLimit,l.NetLedger,i.GrossOutstanding,e.Exposure,o.Overdue,
 CONVERT(decimal(28,3),CASE WHEN p.CreditLimit>e.Exposure THEN p.CreditLimit-e.Exposure ELSE 0 END) AvailableCredit,
 s.EnforceCreditLimit,s.BlockOverdueCreditSales
 FROM dbo.ACC_CustomerProfile p JOIN dbo.ACC_SalesPostingSetup s ON s.CompanyId=p.CompanyId
 CROSS JOIN InvoiceTotals i CROSS JOIN Ledger l CROSS JOIN Overdue o
 CROSS APPLY (SELECT CASE WHEN l.NetLedger>i.GrossOutstanding THEN l.NetLedger ELSE i.GrossOutstanding END Exposure) e
 WHERE p.CompanyId=@CompanyId AND p.AccountId=@AccountId
);';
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
    IF @CreditAccountId IS NOT NULL
    BEGIN
        DECLARE @CreditLockResult int, @CreditLockResource nvarchar(255)=CONCAT(N''Accounts:'',@CompanyId);
        EXEC @CreditLockResult=sys.sp_getapplock @Resource=@CreditLockResource,@LockMode=''Exclusive'',@LockOwner=''Transaction'',@LockTimeout=5000;
        IF @CreditLockResult<0 THROW 51030,''Credit validation is busy. Retry the sale.'',1;
    END;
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
    IF @CreditAccountId IS NOT NULL
    BEGIN
        DECLARE @Limit decimal(28,3), @Exposure decimal(28,3), @Overdue decimal(28,3), @EnforceLimit bit, @BlockOverdue bit;
        SELECT @Limit=CreditLimit,@Exposure=Exposure,@Overdue=Overdue,@EnforceLimit=EnforceCreditLimit,@BlockOverdue=BlockOverdueCreditSales
        FROM dbo.fn_ARCreditStatus(@CompanyId,@CreditAccountId,@Date);
        IF @Limit IS NULL THROW 51031,''Customer credit status is unavailable.'',1;
        IF @EnforceLimit=1 AND (@Limit=0 OR @Exposure+CONVERT(decimal(28,3),@Outstanding)>@Limit)
            THROW 51032,''Credit limit exceeded or zero credit limit. Review the customer account.'',1;
        IF @BlockOverdue=1 AND @Overdue>0
            THROW 51033,''Customer has overdue invoices. Allocate payments before credit sales.'',1;
    END;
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
-- No change to CreditSalesEnabled or existing payment modes.
-- Review flags per verified company:
SELECT CompanyId,IsEnabled,CreditSalesEnabled,EnforceCreditLimit,BlockOverdueCreditSales FROM dbo.ACC_SalesPostingSetup;
