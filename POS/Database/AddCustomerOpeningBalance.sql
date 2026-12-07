-- Run in the existing working MVC_Elite database after AR Foundation.
-- Registers permissions only; no schema changes or accounting data writes.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 IF OBJECT_ID(N'dbo.ACC_CustomerLedger',N'U') IS NULL THROW 50001,'Apply AR Foundation first.',1;
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 SELECT v.Code,N'Customer Opening Balance',N'الرصيد الافتتاحي للعميل',v.ActionName,v.ActionAr,v.SortOrder,1
 FROM (VALUES ('AR_OPEN_VIEW',N'View',N'عرض',565),('AR_OPEN_POST',N'Post opening balance',N'ترحيل الرصيد الافتتاحي',566)) v(Code,ActionName,ActionAr,SortOrder)
 WHERE NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster m WHERE m.PermissionCode=v.Code);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
