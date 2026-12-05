-- Install before deploying the Inventory Posting Setup form.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ACC_InventoryPostingAccount', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ACC_InventoryPostingAccount
    (
        CompanyId int NOT NULL REFERENCES dbo.POS_AppCompany(id),
        PostingRole varchar(20) NOT NULL CHECK (PostingRole IN
            ('Inventory','SupplierPayable','Cash','OpeningStockOffset','DamageExpense','TransferClearing')),
        AccountId int NOT NULL,
        PRIMARY KEY (CompanyId, PostingRole),
        FOREIGN KEY (CompanyId, AccountId) REFERENCES dbo.ACC_Account(CompanyId, Id)
    );
END;

COMMIT TRANSACTION;
