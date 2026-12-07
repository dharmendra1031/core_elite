-- Execute in the selected MVC Elite database. Permission metadata only.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 SELECT v.Code,v.ModuleName,v.ModuleAr,v.ActionName,v.ActionAr,v.SortOrder,1
 FROM (VALUES
 ('CB_VIEW',N'Cash Book',N'دفتر الصندوق',N'View',N'عرض',552),
 ('CB_PRINT',N'Cash Book',N'دفتر الصندوق',N'Print',N'طباعة',553),
 ('BB_VIEW',N'Bank Book',N'دفتر البنك',N'View',N'عرض',554),
 ('BB_PRINT',N'Bank Book',N'دفتر البنك',N'Print',N'طباعة',555)
 ) v(Code,ModuleName,ModuleAr,ActionName,ActionAr,SortOrder)
 WHERE NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster m WHERE m.PermissionCode=v.Code);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
