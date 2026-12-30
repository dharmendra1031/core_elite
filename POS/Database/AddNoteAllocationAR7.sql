SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 IF OBJECT_ID('dbo.ACC_ActiveReceiptAllocation','V') IS NULL THROW 51000,'Apply AR-5 first.',1;
 IF OBJECT_ID('dbo.ACC_NoteAllocation','U') IS NULL
 CREATE TABLE dbo.ACC_NoteAllocation(
 Id bigint IDENTITY PRIMARY KEY, CompanyId int NOT NULL, InvoiceId int NOT NULL, NoteJournalId int NOT NULL,
 Amount decimal(19,3) NOT NULL CHECK(Amount>0), AllocationDate date NOT NULL,
 RequestToken uniqueidentifier NOT NULL UNIQUE, CreatedBy nvarchar(128) NOT NULL, CreatedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
 FOREIGN KEY(InvoiceId) REFERENCES dbo.ACC_CreditInvoice(InvoiceId), FOREIGN KEY(CompanyId,NoteJournalId) REFERENCES dbo.ACC_Journal(CompanyId,Id));
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.ACC_NoteAllocation') AND name='IX_ACC_NoteAllocation_Invoice')
 CREATE INDEX IX_ACC_NoteAllocation_Invoice ON dbo.ACC_NoteAllocation(CompanyId,InvoiceId) INCLUDE(NoteJournalId,Amount,AllocationDate);
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.ACC_NoteAllocation') AND name='IX_ACC_NoteAllocation_Note')
 CREATE INDEX IX_ACC_NoteAllocation_Note ON dbo.ACC_NoteAllocation(CompanyId,NoteJournalId) INCLUDE(InvoiceId,Amount,AllocationDate);
 EXEC(N'CREATE OR ALTER VIEW dbo.ACC_ActiveNoteAllocation AS
 SELECT a.*,j.VoucherType FROM dbo.ACC_NoteAllocation a
 JOIN dbo.ACC_CreditInvoice c ON c.CompanyId=a.CompanyId AND c.InvoiceId=a.InvoiceId
 JOIN dbo.ACC_Journal j ON j.CompanyId=a.CompanyId AND j.Id=a.NoteJournalId
 JOIN dbo.ACC_Journal i ON i.CompanyId=c.CompanyId AND i.Id=c.JournalId
 WHERE j.IsPosted=1 AND j.ReversesId IS NULL AND j.VoucherType IN (''DebitNote'',''CreditNote'') AND i.IsPosted=1
 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=i.CompanyId AND r.ReversesId=i.Id AND r.IsPosted=1)');
 EXEC(N'CREATE OR ALTER VIEW dbo.ACC_CreditInvoiceBalance AS
 SELECT c.CompanyId,c.InvoiceId,CONVERT(decimal(28,3),c.OriginalAmount)+ISNULL(n.Adjustment,0)-ISNULL(r.Paid,0) Outstanding
 FROM dbo.ACC_CreditInvoice c
 OUTER APPLY (SELECT CONVERT(decimal(28,3),SUM(CASE WHEN VoucherType=''DebitNote'' THEN Amount ELSE -Amount END)) Adjustment FROM dbo.ACC_ActiveNoteAllocation WHERE CompanyId=c.CompanyId AND InvoiceId=c.InvoiceId) n
 OUTER APPLY (SELECT CONVERT(decimal(28,3),SUM(Amount)) Paid FROM dbo.ACC_ActiveReceiptAllocation WHERE CompanyId=c.CompanyId AND InvoiceId=c.InvoiceId) r');
 IF NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster WHERE PermissionCode='AR_NOTE_ALLOCATE')
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive) VALUES('AR_NOTE_ALLOCATE',N'Accounts Receivable',N'الحسابات المدينة',N'Allocate debit/credit note',N'تخصيص إشعار مدين أو دائن',896,1);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
