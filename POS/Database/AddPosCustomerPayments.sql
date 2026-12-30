SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.POS_DayMast', N'PosCreditCustomerId') IS NULL
BEGIN
    ALTER TABLE dbo.POS_DayMast ADD PosCreditCustomerId int NULL
        CONSTRAINT FK_POS_DayMast_PosCreditCustomer REFERENCES dbo.POS_ShareHolder(id);
    EXEC(N'CREATE INDEX IX_POS_DayMast_PosCreditCustomer ON dbo.POS_DayMast(Store_No, PosCreditCustomerId) WHERE PosCreditCustomerId IS NOT NULL;');
END;
IF OBJECT_ID(N'dbo.POS_CustomerPayment',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.POS_CustomerPayment
    (
        Id int IDENTITY PRIMARY KEY,
        RequestId uniqueidentifier NOT NULL UNIQUE,
        StoreCode nvarchar(20) NOT NULL,
        CustomerId int NOT NULL REFERENCES dbo.POS_ShareHolder(id),
        Amount decimal(18,3) NOT NULL CHECK(Amount>0),
        Method varchar(10) NOT NULL CHECK(Method IN ('Cash','Knet','Link')),
        Cashier nvarchar(128) NOT NULL,
        PaidUtc datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
        ReversedUtc datetime2(3) NULL,
        ReversedBy nvarchar(128) NULL,
        ReversalReason nvarchar(200) NULL
    );
    CREATE INDEX IX_POS_CustomerPayment_Customer ON dbo.POS_CustomerPayment(StoreCode,CustomerId,Id);
END;
IF OBJECT_ID(N'dbo.POS_CustomerPaymentAllocation',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.POS_CustomerPaymentAllocation
    (
        PaymentId int NOT NULL REFERENCES dbo.POS_CustomerPayment(Id),
        InvoiceId int NOT NULL REFERENCES dbo.POS_DayMast(id),
        Amount decimal(18,3) NOT NULL CHECK(Amount>0),
        PRIMARY KEY(PaymentId,InvoiceId)
    );
    CREATE INDEX IX_POS_CustomerPaymentAllocation_Invoice ON dbo.POS_CustomerPaymentAllocation(InvoiceId,PaymentId) INCLUDE(Amount);
END;
COMMIT TRANSACTION;
