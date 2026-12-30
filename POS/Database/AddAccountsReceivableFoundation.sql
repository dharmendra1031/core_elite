-- Apply after corrected Debit Note and Cash & Bank Book scripts, in the working database.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 IF OBJECT_ID(N'dbo.ACC_CustomerLedger',N'U') IS NULL THROW 50001,'Apply CorrectDebitNoteVoucher.sql first.',1;
 IF OBJECT_ID(N'dbo.ACC_CustomerProfile',N'U') IS NULL
 CREATE TABLE dbo.ACC_CustomerProfile(
   CompanyId int NOT NULL, AccountId int NOT NULL,
   Phone nvarchar(50) NULL, Email nvarchar(150) NULL,
   CreditLimit decimal(19,3) NOT NULL CONSTRAINT DF_ACC_CustomerProfile_Limit DEFAULT(0),
   PaymentDays int NOT NULL CONSTRAINT DF_ACC_CustomerProfile_Days DEFAULT(0),
   CONSTRAINT PK_ACC_CustomerProfile PRIMARY KEY(CompanyId,AccountId),
   CONSTRAINT FK_ACC_CustomerProfile_Ledger FOREIGN KEY(CompanyId,AccountId) REFERENCES dbo.ACC_CustomerLedger(CompanyId,AccountId),
   CONSTRAINT CK_ACC_CustomerProfile_Limit CHECK(CreditLimit>=0),
   CONSTRAINT CK_ACC_CustomerProfile_Days CHECK(PaymentDays BETWEEN 0 AND 3650)
 );
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 SELECT v.Code,v.ModuleName,v.ModuleAr,v.ActionName,v.ActionAr,v.SortOrder,1 FROM (VALUES
 ('AR_VIEW',N'Customer Master',N'بيانات العملاء',N'View',N'عرض',560),
 ('AR_ADD',N'Customer Master',N'بيانات العملاء',N'Register',N'تسجيل',561),
 ('AR_EDIT',N'Customer Master',N'بيانات العملاء',N'Edit profile',N'تعديل',562),
 ('AR_STMT_VIEW',N'Customer Statement',N'كشف حساب العميل',N'View',N'عرض',563),
 ('AR_STMT_PRINT',N'Customer Statement',N'كشف حساب العميل',N'Print',N'طباعة',564)
 ) v(Code,ModuleName,ModuleAr,ActionName,ActionAr,SortOrder)
 WHERE NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster m WHERE m.PermissionCode=v.Code);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
