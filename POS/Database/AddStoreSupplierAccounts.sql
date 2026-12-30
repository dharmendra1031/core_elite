SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.POS_Suppliers',N'StoreCode') IS NULL
    ALTER TABLE dbo.POS_Suppliers ADD StoreCode nvarchar(64) NULL;

IF OBJECT_ID(N'dbo.ACC_SupplierAccount',N'U') IS NULL
    CREATE TABLE dbo.ACC_SupplierAccount
    (
        CompanyId int NOT NULL,
        SupplierId int NOT NULL REFERENCES dbo.POS_Suppliers(id),
        AccountId int NOT NULL,
        PRIMARY KEY (CompanyId,SupplierId),
        UNIQUE (CompanyId,AccountId),
        FOREIGN KEY (CompanyId,AccountId) REFERENCES dbo.ACC_Account(CompanyId,Id)
    );

COMMIT;
