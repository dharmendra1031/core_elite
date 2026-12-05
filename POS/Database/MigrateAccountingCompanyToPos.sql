-- Upgrade only: replace the first Accounts release's company table with POS company references.
-- Run while Accounts is offline. The script rolls back if any company cannot be mapped safely.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.ACC_Company', N'U') IS NOT NULL
    BEGIN
        CREATE TABLE #CompanyMap (OldId int PRIMARY KEY, PosCompanyId int NULL);

        INSERT #CompanyMap (OldId, PosCompanyId)
        SELECT old.Id, MIN(pos.id)
        FROM dbo.ACC_Company old WITH (TABLOCKX, HOLDLOCK)
        LEFT JOIN dbo.POS_AppCompany pos ON pos.Store_Code = old.StoreCode
        GROUP BY old.Id;

        IF EXISTS (SELECT 1 FROM #CompanyMap WHERE PosCompanyId IS NULL OR OldId <= 0 OR PosCompanyId <= 0)
            THROW 51000, 'An accounting company has no matching POS store. Resolve the store mapping before retrying.', 1;

        IF EXISTS (SELECT 1 FROM #CompanyMap GROUP BY PosCompanyId HAVING COUNT(*) > 1)
            THROW 51001, 'Multiple accounting companies belong to one POS store. Reconcile them before retrying.', 1;

        IF EXISTS (SELECT 1 FROM dbo.ACC_Company WHERE NULLIF(LTRIM(RTRIM(RegistrationNo)), N'') IS NOT NULL OR BaseCurrency <> 'KWD')
            THROW 51002, 'Archive the separate company registration or currency details and reconcile them before retrying.', 1;

        DECLARE @disable nvarchar(max) = N'', @enable nvarchar(max) = N'', @drop nvarchar(max) = N'';

        SELECT @drop = @drop + N'ALTER TABLE dbo.' + QUOTENAME(OBJECT_NAME(parent_object_id))
            + N' DROP CONSTRAINT ' + QUOTENAME(name) + N';'
        FROM sys.foreign_keys
        WHERE referenced_object_id = OBJECT_ID(N'dbo.ACC_Company')
          AND parent_object_id IN (OBJECT_ID(N'dbo.ACC_Period'), OBJECT_ID(N'dbo.ACC_Account'), OBJECT_ID(N'dbo.ACC_Audit'));

        SELECT @disable = @disable + N'ALTER TABLE dbo.' + QUOTENAME(OBJECT_NAME(parent_object_id))
                   + N' NOCHECK CONSTRAINT ' + QUOTENAME(name) + N';',
               @enable = @enable + N'ALTER TABLE dbo.' + QUOTENAME(OBJECT_NAME(parent_object_id))
                   + N' WITH CHECK CHECK CONSTRAINT ' + QUOTENAME(name) + N';'
        FROM sys.foreign_keys
        WHERE parent_object_id IN (OBJECT_ID(N'dbo.ACC_Account'), OBJECT_ID(N'dbo.ACC_Journal'), OBJECT_ID(N'dbo.ACC_JournalLine'))
          AND referenced_object_id IN (OBJECT_ID(N'dbo.ACC_Account'), OBJECT_ID(N'dbo.ACC_Period'), OBJECT_ID(N'dbo.ACC_Journal'));

        EXEC sys.sp_executesql @drop;
        EXEC sys.sp_executesql @disable;

        -- Temporary negative keys avoid collisions when old and new IDs overlap.
        UPDATE dbo.ACC_Period SET CompanyId = -CompanyId;
        UPDATE dbo.ACC_Account SET CompanyId = -CompanyId;
        UPDATE dbo.ACC_Journal SET CompanyId = -CompanyId;
        UPDATE dbo.ACC_JournalLine SET CompanyId = -CompanyId;
        UPDATE dbo.ACC_Audit SET CompanyId = -CompanyId;

        UPDATE t SET CompanyId = m.PosCompanyId FROM dbo.ACC_Period t JOIN #CompanyMap m ON t.CompanyId = -m.OldId;
        UPDATE t SET CompanyId = m.PosCompanyId FROM dbo.ACC_Account t JOIN #CompanyMap m ON t.CompanyId = -m.OldId;
        UPDATE t SET CompanyId = m.PosCompanyId FROM dbo.ACC_Journal t JOIN #CompanyMap m ON t.CompanyId = -m.OldId;
        UPDATE t SET CompanyId = m.PosCompanyId FROM dbo.ACC_JournalLine t JOIN #CompanyMap m ON t.CompanyId = -m.OldId;
        UPDATE t SET CompanyId = m.PosCompanyId FROM dbo.ACC_Audit t JOIN #CompanyMap m ON t.CompanyId = -m.OldId;

        EXEC sys.sp_executesql @enable;

        ALTER TABLE dbo.ACC_Period WITH CHECK ADD CONSTRAINT FK_ACC_Period_PosCompany
            FOREIGN KEY (CompanyId) REFERENCES dbo.POS_AppCompany(id);
        ALTER TABLE dbo.ACC_Account WITH CHECK ADD CONSTRAINT FK_ACC_Account_PosCompany
            FOREIGN KEY (CompanyId) REFERENCES dbo.POS_AppCompany(id);
        ALTER TABLE dbo.ACC_Audit WITH CHECK ADD CONSTRAINT FK_ACC_Audit_PosCompany
            FOREIGN KEY (CompanyId) REFERENCES dbo.POS_AppCompany(id);

        DROP TABLE dbo.ACC_Company;
        DROP TABLE #CompanyMap;
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
