-- Run against the selected MVC Elite database, not master.
SET XACT_ABORT ON;
BEGIN TRY
 BEGIN TRAN;
 DECLARE @definition nvarchar(max), @sql nvarchar(max);
 SELECT @definition=definition FROM sys.check_constraints
 WHERE parent_object_id=OBJECT_ID(N'dbo.ACC_Journal') AND name=N'CK_ACC_Journal_VoucherType_Receipt';
 IF @definition IS NULL THROW 50001, 'Expected accounting voucher constraint not found.', 1;
 IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.ACC_Journal') AND name=N'CK_ACC_Journal_VoucherType_Receipt' AND is_disabled=0 AND is_not_trusted=0)
  THROW 50002, 'Expected an enabled, trusted voucher constraint.', 1;
 IF CHARINDEX(N'''DebitNote''', @definition)=0
 BEGIN
  ALTER TABLE dbo.ACC_Journal DROP CONSTRAINT CK_ACC_Journal_VoucherType_Receipt;
  SET @sql=N'ALTER TABLE dbo.ACC_Journal WITH CHECK ADD CONSTRAINT CK_ACC_Journal_VoucherType_Receipt CHECK ('+@definition+N' OR [VoucherType]=''DebitNote'')';
  EXEC sys.sp_executesql @sql;
 END;
 INSERT dbo.ACC_PermissionMaster(PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr,SortOrder,IsActive)
 SELECT v.Code,N'Debit Note Voucher',N'إشعار مدين',v.ActionName,v.ActionAr,v.SortOrder,1
 FROM (VALUES ('DN_VIEW',N'View',N'عرض',530),('DN_ADD',N'Add',N'إضافة',531),('DN_EDIT',N'Edit draft',N'تعديل المسودة',532),('DN_POST',N'Post',N'ترحيل',533),('DN_REVERSE',N'Reverse',N'عكس',534),('DN_PRINT',N'Print',N'طباعة',535)) v(Code,ActionName,ActionAr,SortOrder)
 WHERE NOT EXISTS(SELECT 1 FROM dbo.ACC_PermissionMaster m WHERE m.PermissionCode=v.Code);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
