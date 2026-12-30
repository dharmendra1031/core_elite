-- Apply after AddDebitNoteVoucher.sql, to the actual working database.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 IF OBJECT_ID(N'dbo.ACC_SupplierAccount',N'U') IS NULL THROW 50001, 'Install existing supplier ledger mapping first.', 1;
 IF COL_LENGTH(N'dbo.ACC_Journal',N'DebitNoteInvoiceRef') IS NULL
  ALTER TABLE dbo.ACC_Journal ADD DebitNoteInvoiceRef nvarchar(100) NULL;
 IF OBJECT_ID(N'dbo.ACC_CustomerLedger',N'U') IS NULL
 BEGIN
  CREATE TABLE dbo.ACC_CustomerLedger(
   CompanyId int NOT NULL,
   AccountId int NOT NULL,
   CONSTRAINT PK_ACC_CustomerLedger PRIMARY KEY (CompanyId,AccountId),
   CONSTRAINT FK_ACC_CustomerLedger_Account FOREIGN KEY (CompanyId,AccountId) REFERENCES dbo.ACC_Account(CompanyId,Id)
  );
 END;
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
GO
-- Existing registered suppliers are available automatically if their mapped ledger is active.
-- Customer registration is explicit: create an individual customer asset ledger in COA,
-- then review the following result and register ONLY a confirmed customer ledger.
SELECT CompanyId,Id AS AccountId,Code,NameEn,NameAr FROM dbo.ACC_Account
WHERE IsActive=1 AND IsGroup=0 AND AccountType='Asset' AND CashBankType='None' AND IsControl=0
ORDER BY CompanyId,Code;
-- Example template (replace both IDs with verified values; do not register the AR control account):
-- INSERT dbo.ACC_CustomerLedger(CompanyId,AccountId) VALUES (1,123);
