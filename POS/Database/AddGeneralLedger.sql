-- Execute in the selected MVC Elite database. Permission metadata only.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 SELECT v.Code,N'General Ledger',N'دفتر الأستاذ العام',v.ActionName,v.ActionAr,v.SortOrder,1
 FROM (VALUES ('GL_VIEW',N'View',N'عرض',550),('GL_PRINT',N'Print',N'طباعة',551)) v(Code,ActionName,ActionAr,SortOrder)
 WHERE NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster m WHERE m.PermissionCode=v.Code);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
