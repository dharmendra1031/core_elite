-- Run after AddInventoryPostingAccounts.sql and the Accounts financial-year migration.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ACC_InventoryPostingAccount', N'U') IS NULL
   OR OBJECT_ID(N'dbo.ACC_FinancialYear', N'U') IS NULL
   OR COL_LENGTH(N'dbo.ACC_Period', N'FinancialYearId') IS NULL
   OR COL_LENGTH(N'dbo.ACC_Journal', N'VoucherNo') IS NULL
    THROW 51100, 'Install the inventory posting accounts and Accounts financial-year schemas first.', 1;

DECLARE @Constraint sysname, @Definition nvarchar(max), @Sql nvarchar(max);
SELECT @Constraint=name,@Definition=definition FROM sys.check_constraints
WHERE parent_object_id=OBJECT_ID(N'dbo.ACC_Journal') AND definition LIKE N'%VoucherType%';
IF @@ROWCOUNT<>1 THROW 51101, 'Expected one voucher type check on ACC_Journal.', 1;
IF @Definition NOT LIKE N'%''StockTransfer''%'
BEGIN
    SET @Sql=N'ALTER TABLE dbo.ACC_Journal DROP CONSTRAINT '+QUOTENAME(@Constraint)
        +N'; ALTER TABLE dbo.ACC_Journal WITH CHECK ADD CONSTRAINT '+QUOTENAME(@Constraint)
        +N' CHECK ('+@Definition+N' OR VoucherType=''StockTransfer'');';
    EXEC sys.sp_executesql @Sql;
END;

IF OBJECT_ID(N'dbo.ACC_TransferPosting',N'U') IS NULL
    CREATE TABLE dbo.ACC_TransferPosting
    (
        VoucherId int NOT NULL REFERENCES dbo.POS_InventoryVoucherHD(VoucherID),
        StoreCode nvarchar(64) NOT NULL,
        CompanyId int NOT NULL,
        JournalId int NOT NULL,
        PRIMARY KEY (VoucherId, CompanyId, JournalId),
        UNIQUE (CompanyId, JournalId),
        FOREIGN KEY (CompanyId, JournalId) REFERENCES dbo.ACC_Journal(CompanyId,Id)
    );
GO

CREATE OR ALTER PROCEDURE dbo.usp_PostStoreTransferAccounting
    @VoucherId int,
    @Operation varchar(6),
    @Actor nvarchar(128),
    @CancelDate date = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_WARNINGS ON;
    SET ANSI_PADDING ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51102, 'Transfer posting requires the active voucher transaction.', 1;
    IF @Operation IS NULL OR @Operation NOT IN ('NEW','EDIT','CANCEL')
        THROW 51103, 'Invalid transfer accounting operation.', 1;

    DECLARE @FromStore nvarchar(64), @ToStore nvarchar(64), @Date date, @VoucherNo int,
            @Amount decimal(19,3), @Status nvarchar(20);
    SELECT @FromStore=FromStoreCode,@ToStore=ToStoreCode,@Date=VoucherDate,@VoucherNo=VoucherNo,
           @Amount=NetCost,@Status=Status
    FROM dbo.POS_InventoryVoucherHD WITH (UPDLOCK,HOLDLOCK)
    WHERE VoucherID=@VoucherId AND VoucherType='TRANSFER';
    IF @@ROWCOUNT<>1 OR @Date IS NULL OR @Amount IS NULL OR @Amount<0
        THROW 51104, 'Transfer voucher date or saved cost is invalid.', 1;
    IF (@Operation='CANCEL' AND ISNULL(@Status,'')<>'CANCELLED')
       OR (@Operation<>'CANCEL' AND ISNULL(@Status,'')<>'POSTED')
        THROW 51105, 'Transfer status is invalid for accounting posting.', 1;

    DECLARE @Work TABLE
    (
        RowNo int IDENTITY PRIMARY KEY, CompanyId int NOT NULL, StoreCode nvarchar(64) NOT NULL,
        EntryDate date NOT NULL, ReverseId int NULL, InventoryId int NULL, ClearingId int NULL,
        IsIncoming bit NULL
    );
    IF @Operation<>'NEW'
    BEGIN
        INSERT @Work(CompanyId,StoreCode,EntryDate,ReverseId)
        SELECT p.CompanyId,p.StoreCode,CASE WHEN @Operation='CANCEL' THEN @CancelDate ELSE j.JournalDate END,j.Id
        FROM dbo.ACC_TransferPosting p
        JOIN dbo.ACC_Journal j ON j.CompanyId=p.CompanyId AND j.Id=p.JournalId
        WHERE p.VoucherId=@VoucherId AND j.VoucherType='StockTransfer'
          AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id);
    END
    ELSE IF EXISTS(SELECT 1 FROM dbo.ACC_TransferPosting WHERE VoucherId=@VoucherId)
        RETURN;

    IF @Operation<>'CANCEL' AND @Amount>0
    BEGIN
        INSERT @Work(CompanyId,StoreCode,EntryDate,InventoryId,ClearingId,IsIncoming)
        SELECT c.CompanyId,s.StoreCode,@Date,
               MAX(CASE WHEN m.PostingRole='Inventory' THEN a.Id END),
               MAX(CASE WHEN m.PostingRole='TransferClearing' THEN a.Id END),s.IsIncoming
        FROM (VALUES(@FromStore,CONVERT(bit,0)),(@ToStore,CONVERT(bit,1))) s(StoreCode,IsIncoming)
        CROSS APPLY (SELECT TOP (1) id AS CompanyId FROM dbo.POS_AppCompany WHERE Store_Code=s.StoreCode ORDER BY id) c
        LEFT JOIN dbo.ACC_InventoryPostingAccount m WITH (HOLDLOCK) ON m.CompanyId=c.CompanyId
            AND m.PostingRole IN ('Inventory','TransferClearing')
        LEFT JOIN dbo.ACC_Account a WITH (HOLDLOCK) ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
            AND a.IsActive=1 AND a.IsGroup=0 AND a.AccountType='Asset'
        GROUP BY c.CompanyId,s.StoreCode,s.IsIncoming;
        IF @@ROWCOUNT<>2 OR EXISTS(SELECT 1 FROM @Work WHERE ReverseId IS NULL
                                     AND (InventoryId IS NULL OR ClearingId IS NULL OR InventoryId=ClearingId))
            THROW 51106, 'Transfer posting requires distinct, active Inventory Asset and Transfer Clearing asset ledgers for both stores. Configure them in Accounts > Administration > Inventory Posting Setup.', 1;
    END;

    DECLARE @Row int=1,@Company int,@Store nvarchar(64),@EntryDate date,@Reverse int,@Inventory int,@Clearing int,
            @Incoming bit,@Period int,@Journal int,@Type varchar(16),@Number varchar(50),@Narration nvarchar(500);
    WHILE @Row<=(SELECT ISNULL(MAX(RowNo),0) FROM @Work)
    BEGIN
        SELECT @Company=CompanyId,@Store=StoreCode,@EntryDate=EntryDate,@Reverse=ReverseId,
               @Inventory=InventoryId,@Clearing=ClearingId,@Incoming=IsIncoming FROM @Work WHERE RowNo=@Row;
        SELECT @Period=p.Id FROM dbo.ACC_Period p WITH (HOLDLOCK)
        JOIN dbo.ACC_FinancialYear y WITH (HOLDLOCK) ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
        WHERE p.CompanyId=@Company AND p.IsLocked=0
          AND @EntryDate BETWEEN p.StartDate AND p.EndDate AND @EntryDate BETWEEN y.StartDate AND y.EndDate;
        IF @@ROWCOUNT<>1 THROW 51107, 'Both stores need an open financial period for their transfer journal dates.', 1;
        IF @Reverse IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.ACC_Journal WHERE Id=@Reverse AND JournalDate>@EntryDate)
            THROW 51108, 'The transfer reversal cannot predate the original journal.', 1;

        SET @Type=CASE WHEN @Reverse IS NULL THEN 'StockTransfer' ELSE 'Reversal' END;
        SET @Number=CONCAT('TRF-',@VoucherId,'-',REPLACE(CONVERT(char(36),NEWID()),'-',''));
        SET @Narration=CONCAT(CASE WHEN @Reverse IS NULL THEN N'Stock transfer ' ELSE N'Stock transfer reversal ' END,
                              @VoucherNo,N' / ',@FromStore,N' to ',@ToStore,N' / Store ',@Store);
        INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,IsPosted,ReversesId,CreatedBy,PostedBy,PostedUtc,VoucherNo)
        VALUES(@Company,@Period,@EntryDate,@Type,@Narration,1,@Reverse,@Actor,@Actor,SYSUTCDATETIME(),@Number);
        SET @Journal=CONVERT(int,SCOPE_IDENTITY());
        IF @Reverse IS NULL
            INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
            VALUES(@Company,@Journal,1,CASE WHEN @Incoming=1 THEN @Inventory ELSE @Clearing END,@Amount,0),
                  (@Company,@Journal,2,CASE WHEN @Incoming=1 THEN @Clearing ELSE @Inventory END,0,@Amount);
        ELSE
            INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
            SELECT @Company,@Journal,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
            WHERE CompanyId=@Company AND JournalId=@Reverse;

        INSERT dbo.ACC_TransferPosting(VoucherId,StoreCode,CompanyId,JournalId) VALUES(@VoucherId,@Store,@Company,@Journal);
        INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details)
        VALUES(@Company,'Journal',@Journal,'TRANSFER_POST',@Actor,@Narration);
        SET @Row+=1;
    END;
END;
GO
COMMIT TRANSACTION;
GO
