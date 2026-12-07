-- Apply after AR-4. Run in the working database.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.ACC_CreditInvoice',N'U') IS NULL THROW 51000,'Apply AR-4 first.',1;
 IF OBJECT_ID(N'dbo.ACC_ReceiptAllocation',N'U') IS NULL
 CREATE TABLE dbo.ACC_ReceiptAllocation(
   Id bigint IDENTITY(1,1) PRIMARY KEY,
   CompanyId int NOT NULL, InvoiceId int NOT NULL, ReceiptJournalId int NOT NULL,
   Amount decimal(19,3) NOT NULL CHECK(Amount>0), AllocationDate date NOT NULL,
   RequestToken uniqueidentifier NOT NULL UNIQUE, CreatedBy nvarchar(128) NOT NULL,
   CreatedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
   FOREIGN KEY(InvoiceId) REFERENCES dbo.ACC_CreditInvoice(InvoiceId),
   FOREIGN KEY(CompanyId,ReceiptJournalId) REFERENCES dbo.ACC_Journal(CompanyId,Id)
 );
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ACC_ReceiptAllocation') AND name=N'IX_ACC_ReceiptAllocation_Invoice')
 CREATE INDEX IX_ACC_ReceiptAllocation_Invoice ON dbo.ACC_ReceiptAllocation(CompanyId,InvoiceId) INCLUDE(Amount,ReceiptJournalId);
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ACC_ReceiptAllocation') AND name=N'IX_ACC_ReceiptAllocation_Receipt')
 CREATE INDEX IX_ACC_ReceiptAllocation_Receipt ON dbo.ACC_ReceiptAllocation(CompanyId,ReceiptJournalId) INCLUDE(Amount,InvoiceId,AllocationDate);
 EXEC(N'CREATE OR ALTER VIEW dbo.ACC_ActiveReceiptAllocation AS
 SELECT a.Id,a.CompanyId,a.InvoiceId,a.ReceiptJournalId,a.Amount,a.AllocationDate
 FROM dbo.ACC_ReceiptAllocation a
 JOIN dbo.ACC_CreditInvoice c ON c.InvoiceId=a.InvoiceId AND c.CompanyId=a.CompanyId
 JOIN dbo.ACC_Journal j ON j.CompanyId=a.CompanyId AND j.Id=a.ReceiptJournalId
 JOIN dbo.ACC_Journal i ON i.CompanyId=c.CompanyId AND i.Id=c.JournalId
 WHERE j.IsPosted=1 AND j.VoucherType=''Receipt'' AND j.ReversesId IS NULL AND i.IsPosted=1
 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=i.CompanyId AND r.ReversesId=i.Id AND r.IsPosted=1)');
 IF NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster WHERE PermissionCode='AR_ALLOCATE')
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 VALUES('AR_ALLOCATE',N'Accounts Receivable',N'الحسابات المدينة',N'Allocate Receipt',N'تخصيص سند القبض',895,1);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
