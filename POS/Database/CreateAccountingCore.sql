SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ACC_Period', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ACC_Period (
        Id int IDENTITY PRIMARY KEY,
        CompanyId int NOT NULL REFERENCES dbo.POS_AppCompany(id),
        Name nvarchar(80) NOT NULL,
        StartDate date NOT NULL,
        EndDate date NOT NULL,
        IsLocked bit NOT NULL DEFAULT 0,
        CHECK (StartDate <= EndDate),
        UNIQUE (CompanyId, Id),
        UNIQUE (CompanyId, StartDate)
    );

    CREATE TABLE dbo.ACC_Account (
        Id int IDENTITY PRIMARY KEY,
        CompanyId int NOT NULL REFERENCES dbo.POS_AppCompany(id),
        Code nvarchar(30) NOT NULL,
        NameEn nvarchar(150) NOT NULL,
        NameAr nvarchar(150) NOT NULL,
        AccountType varchar(12) NOT NULL CHECK (AccountType IN ('Asset','Liability','Equity','Revenue','Expense')),
        ParentId int NULL,
        IsGroup bit NOT NULL,
        IsActive bit NOT NULL DEFAULT 1,
        UNIQUE (CompanyId, Code),
        UNIQUE (CompanyId, Id),
        FOREIGN KEY (CompanyId, ParentId) REFERENCES dbo.ACC_Account(CompanyId, Id)
    );

    CREATE TABLE dbo.ACC_Journal (
        Id int IDENTITY PRIMARY KEY,
        CompanyId int NOT NULL,
        PeriodId int NOT NULL,
        JournalDate date NOT NULL,
        VoucherType varchar(16) NOT NULL CHECK (VoucherType IN ('Journal','Opening','Adjustment','Accrual','Prepayment','Depreciation','Reversal','Closing')),
        Narration nvarchar(500) NOT NULL,
        IsPosted bit NOT NULL DEFAULT 0,
        ReversesId int NULL,
        CreatedBy nvarchar(128) NOT NULL,
        CreatedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
        PostedBy nvarchar(128) NULL,
        PostedUtc datetime2(0) NULL,
        UNIQUE (CompanyId, Id),
        FOREIGN KEY (CompanyId, PeriodId) REFERENCES dbo.ACC_Period(CompanyId, Id),
        FOREIGN KEY (CompanyId, ReversesId) REFERENCES dbo.ACC_Journal(CompanyId, Id)
    );
    CREATE UNIQUE INDEX UX_ACC_Journal_Reversal ON dbo.ACC_Journal(CompanyId, ReversesId) WHERE ReversesId IS NOT NULL;
    CREATE INDEX IX_ACC_Journal_Report ON dbo.ACC_Journal(CompanyId, IsPosted, JournalDate, Id);

    CREATE TABLE dbo.ACC_JournalLine (
        CompanyId int NOT NULL,
        JournalId int NOT NULL,
        LineNumber smallint NOT NULL,
        AccountId int NOT NULL,
        Debit decimal(19,3) NOT NULL,
        Credit decimal(19,3) NOT NULL,
        PRIMARY KEY (CompanyId, JournalId, LineNumber),
        FOREIGN KEY (CompanyId, JournalId) REFERENCES dbo.ACC_Journal(CompanyId, Id),
        FOREIGN KEY (CompanyId, AccountId) REFERENCES dbo.ACC_Account(CompanyId, Id),
        CHECK ((Debit > 0 AND Credit = 0) OR (Credit > 0 AND Debit = 0))
    );

    CREATE TABLE dbo.ACC_Audit (
        Id bigint IDENTITY PRIMARY KEY,
        CompanyId int NOT NULL REFERENCES dbo.POS_AppCompany(id),
        Entity varchar(20) NOT NULL,
        EntityId int NOT NULL,
        EventName varchar(20) NOT NULL,
        Actor nvarchar(128) NOT NULL,
        OccurredUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
        Details nvarchar(500) NULL
    );
    CREATE INDEX IX_ACC_Audit_Company ON dbo.ACC_Audit(CompanyId, Id DESC);
END;

COMMIT TRANSACTION;
