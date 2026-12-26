-- Run in the intended POS database after installing the Accounts schema.
-- Set the store code and, if needed, both financial-year dates.
-- Preview first. Set @Apply=1 to initialize accounts and replace the listed posting mappings.
-- Existing journal entries, posting history and party mappings are preserved.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @StoreCode nvarchar(50) = N'1';
DECLARE @Apply bit = 0;
DECLARE @EnableSalesPosting bit = 0;
DECLARE @YearStart date = NULL, @YearEnd date = NULL;
DECLARE @CompanyId int, @YearId int, @LockResult int, @LockResource nvarchar(255);

IF OBJECT_ID(N'dbo.ACC_Account', N'U') IS NULL
    THROW 51000, 'Install the Accounts schema before initializing master data.', 1;

IF (@YearStart IS NULL AND @YearEnd IS NOT NULL)
   OR (@YearStart IS NOT NULL AND @YearEnd IS NULL)
   OR @YearStart > @YearEnd
    THROW 51001, 'Supply both financial-year dates in chronological order.', 1;

SELECT TOP (1) @CompanyId = id
FROM dbo.POS_AppCompany
WHERE Store_Code = @StoreCode
ORDER BY id;

IF @CompanyId IS NULL
    THROW 51002, 'Set up Company Info for this store first.', 1;

DECLARE @Chart TABLE
(
    Code nvarchar(30) PRIMARY KEY,
    NameEn nvarchar(150), NameAr nvarchar(150),
    AccountType varchar(20), ParentCode nvarchar(30),
    IsGroup bit, CashBankType varchar(10), IsControl bit
);

INSERT @Chart VALUES
    (N'1000', N'Assets', N'الأصول', N'Asset', NULL, 1, N'None', 0),
    (N'1100', N'Current Assets', N'الأصول المتداولة', N'Asset', N'1000', 1, N'None', 0),
    (N'1110', N'Cash in Hand', N'النقد في الصندوق', N'Asset', N'1100', 0, N'Cash', 0),
    (N'1120', N'Bank', N'البنك', N'Asset', N'1100', 0, N'Bank', 0),
    (N'1130', N'Accounts Receivable', N'الذمم المدينة', N'Asset', N'1100', 0, N'None', 1),
    (N'1140', N'Inventory', N'المخزون', N'Asset', N'1100', 0, N'None', 0),
    (N'1200', N'Non-current Assets', N'الأصول غير المتداولة', N'Asset', N'1000', 1, N'None', 0),
    (N'1210', N'Fixed Assets', N'الأصول الثابتة', N'Asset', N'1200', 0, N'None', 0),
    (N'2000', N'Liabilities', N'الخصوم', N'Liability', NULL, 1, N'None', 0),
    (N'2100', N'Current Liabilities', N'الخصوم المتداولة', N'Liability', N'2000', 1, N'None', 0),
    (N'2110', N'Accounts Payable', N'الذمم الدائنة', N'Liability', N'2100', 0, N'None', 1),
    (N'2120', N'Accrued Expenses', N'المصروفات المستحقة', N'Liability', N'2100', 0, N'None', 0),
    (N'3000', N'Equity', N'حقوق الملكية', N'Equity', NULL, 1, N'None', 0),
    (N'3100', N'Capital', N'رأس المال', N'Equity', N'3000', 0, N'None', 0),
    (N'3200', N'Retained Earnings', N'الأرباح المحتجزة', N'Equity', N'3000', 0, N'None', 0),
    (N'4000', N'Revenue', N'الإيرادات', N'Revenue', NULL, 1, N'None', 0),
    (N'4100', N'Sales Revenue', N'إيرادات المبيعات', N'Revenue', N'4000', 0, N'None', 0),
    (N'5000', N'Expenses', N'المصروفات', N'Expense', NULL, 1, N'None', 0),
    (N'5100', N'Cost of Goods Sold', N'تكلفة البضاعة المباعة', N'Expense', N'5000', 0, N'None', 0),
    (N'5200', N'Operating Expenses', N'المصروفات التشغيلية', N'Expense', N'5000', 1, N'None', 0),
    (N'5210', N'Rent Expense', N'مصروف الإيجار', N'Expense', N'5200', 0, N'None', 0),
    (N'5220', N'Utilities Expense', N'مصروف الخدمات', N'Expense', N'5200', 0, N'None', 0),
    (N'5230', N'Inventory Damage Expense', N'مصروف تلف المخزون', N'Expense', N'5200', 0, N'None', 0),
    (N'1150', N'Knet Clearing', N'تسوية كي نت', N'Asset', N'1100', 0, N'None', 0),
    (N'1160', N'Payment Link Clearing', N'تسوية روابط الدفع', N'Asset', N'1100', 0, N'None', 0),
    (N'1170', N'Inter-store Transfer Clearing', N'تسوية التحويلات بين المخازن', N'Asset', N'1100', 0, N'None', 0),
    (N'1180', N'Visa Clearing', N'تسوية فيزا', N'Asset', N'1100', 0, N'None', 0),
    (N'1181', N'Mastercard Clearing', N'تسوية ماستركارد', N'Asset', N'1100', 0, N'None', 0),
    (N'1182', N'American Express Clearing', N'تسوية أمريكان إكسبريس', N'Asset', N'1100', 0, N'None', 0),
    (N'1190', N'Coupon Clearing', N'تسوية القسائم', N'Asset', N'1100', 0, N'None', 0),
    (N'3300', N'Opening Stock Offset', N'مقابل المخزون الافتتاحي', N'Equity', N'3000', 0, N'None', 0),
    (N'4200', N'Sales Returns', N'مردودات المبيعات', N'Revenue', N'4000', 0, N'None', 0);

DECLARE @Roles TABLE (Area varchar(10), PostingRole varchar(20), Code nvarchar(30), PRIMARY KEY (Area,PostingRole));
INSERT @Roles VALUES
    ('Sales','Sales','4100'),('Sales','SalesReturn','4200'),('Sales','Cash','1110'),
    ('Sales','Knet','1150'),('Sales','Link','1160'),('Sales','Visa','1180'),
    ('Sales','Master','1181'),('Sales','Amex','1182'),('Sales','Coupon','1190'),
    ('Sales','Receivable','1130'),
    ('Inventory','Inventory','1140'),('Inventory','SupplierPayable','2110'),
    ('Inventory','Cash','1110'),('Inventory','OpeningStockOffset','3300'),
    ('Inventory','DamageExpense','5230'),('Inventory','TransferClearing','1170');

IF OBJECT_ID(N'dbo.ACC_SalesPostingSetup', N'U') IS NULL
    OR OBJECT_ID(N'dbo.ACC_SalesPostingAccount', N'U') IS NULL
    OR OBJECT_ID(N'dbo.ACC_InventoryPostingAccount', N'U') IS NULL
    THROW 51008, 'Install the sales and inventory posting setup schema first.', 1;

IF @Apply=0
BEGIN
    SELECT DB_NAME() AS DatabaseName,@StoreCode AS StoreCode,@CompanyId AS CompanyId,
           @YearStart AS YearStart,@YearEnd AS YearEnd,@EnableSalesPosting AS EnableSalesPostingWhenApplied;
    SELECT c.Code,c.NameEn,c.AccountType,c.ParentCode,
           CASE WHEN a.Id IS NULL THEN 'Insert' ELSE 'Verify and reuse' END AS PlannedAction
    FROM @Chart c LEFT JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=c.Code ORDER BY c.Code;
    SELECT r.Area,r.PostingRole,old.Code AS CurrentCode,old.NameEn AS CurrentLedger,r.Code AS ProposedCode,c.NameEn AS ProposedLedger
    FROM @Roles r JOIN @Chart c ON c.Code=r.Code
    LEFT JOIN dbo.ACC_SalesPostingAccount s ON r.Area='Sales' AND s.CompanyId=@CompanyId AND s.PostingRole=r.PostingRole
    LEFT JOIN dbo.ACC_InventoryPostingAccount i ON r.Area='Inventory' AND i.CompanyId=@CompanyId AND i.PostingRole=r.PostingRole
    LEFT JOIN dbo.ACC_Account old ON old.CompanyId=@CompanyId AND old.Id=COALESCE(s.AccountId,i.AccountId)
    ORDER BY r.Area,r.PostingRole;
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    SET @LockResource = CONCAT(N'Accounts:', @CompanyId);
    EXEC @LockResult = sys.sp_getapplock @Resource = @LockResource,
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 51003, 'Another accounting update is in progress.', 1;

    IF EXISTS (
        SELECT 1 FROM @Chart c
        JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=c.Code
        LEFT JOIN dbo.ACC_Account p ON p.CompanyId=a.CompanyId AND p.Id=a.ParentId
        WHERE a.AccountType<>c.AccountType OR a.IsGroup<>c.IsGroup OR a.IsActive<>1
           OR a.CashBankType<>c.CashBankType OR a.IsControl<>c.IsControl
           OR ISNULL(p.Code,N'')<>ISNULL(c.ParentCode,N'')
           OR a.NormalBalance<>CASE WHEN c.AccountType IN ('Asset','Expense') OR c.Code=N'4200' THEN 'Debit' ELSE 'Credit' END
    )
        THROW 51009, 'An existing starter account code has conflicting ledger settings. Review the chart before applying.', 1;

    DELETE c FROM @Chart c JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=c.Code;
    IF EXISTS (SELECT 1 FROM @Chart)
    BEGIN
        WHILE EXISTS (SELECT 1 FROM @Chart)
        BEGIN
            INSERT dbo.ACC_Account(CompanyId, Code, NameEn, NameAr, AccountType,
                ParentId, IsGroup, NormalBalance, IsControl, CashBankType)
            SELECT @CompanyId, c.Code, c.NameEn, c.NameAr, c.AccountType, p.Id, c.IsGroup,
                CASE WHEN c.AccountType IN ('Asset','Expense') OR c.Code=N'4200' THEN 'Debit' ELSE 'Credit' END,
                c.IsControl, c.CashBankType
            FROM @Chart c
            LEFT JOIN dbo.ACC_Account p ON p.CompanyId = @CompanyId AND p.Code = c.ParentCode
            WHERE c.ParentCode IS NULL OR p.Id IS NOT NULL;

            IF @@ROWCOUNT = 0
                THROW 51004, 'Starter chart has an unresolved account group.', 1;

            DELETE c
            FROM @Chart c
            JOIN dbo.ACC_Account a ON a.CompanyId = @CompanyId AND a.Code = c.Code;
        END;
    END;

    IF @YearStart IS NOT NULL
    BEGIN
        IF OBJECT_ID(N'dbo.ACC_FinancialYear', N'U') IS NULL
            OR COL_LENGTH(N'dbo.ACC_Period', N'FinancialYearId') IS NULL
            THROW 51005, 'Install the financial-year schema first.', 1;

        -- The year and period rules follow the Accounts setup.
        EXEC sys.sp_executesql N'
            SELECT @yearId = Id FROM dbo.ACC_FinancialYear
            WHERE CompanyId = @company AND StartDate = @start AND EndDate = @end;

            IF @yearId IS NULL
            BEGIN
                IF EXISTS (SELECT 1 FROM dbo.ACC_FinancialYear
                           WHERE CompanyId = @company AND StartDate <= @end AND EndDate >= @start)
                    THROW 51006, ''The requested financial year overlaps an existing year.'', 1;

                IF EXISTS (SELECT 1 FROM dbo.ACC_Period
                           WHERE CompanyId = @company AND StartDate <= @end AND EndDate >= @start
                             AND (StartDate < @start OR EndDate > @end OR FinancialYearId IS NOT NULL))
                    THROW 51007, ''An existing accounting period conflicts with the requested year.'', 1;

                INSERT dbo.ACC_FinancialYear (CompanyId, NameEn, NameAr, StartDate, EndDate)
                VALUES (@company, CONCAT(N''FY '', YEAR(@start)), CONCAT(N''السنة المالية '', YEAR(@start)), @start, @end);
                SET @yearId = CONVERT(int, SCOPE_IDENTITY());

                UPDATE dbo.ACC_Period SET FinancialYearId = @yearId
                WHERE CompanyId = @company AND FinancialYearId IS NULL AND StartDate >= @start AND EndDate <= @end;
            END;

            IF NOT EXISTS (SELECT 1 FROM dbo.ACC_Period
                           WHERE CompanyId = @company AND StartDate <= @end AND EndDate >= @start)
            BEGIN
                DECLARE @periodStart date = @start, @periodEnd date;
                WHILE @periodStart <= @end
                BEGIN
                    SET @periodEnd = EOMONTH(@periodStart);
                    IF @periodEnd > @end SET @periodEnd = @end;
                    INSERT dbo.ACC_Period (CompanyId, Name, StartDate, EndDate, FinancialYearId)
                    VALUES (@company, CONVERT(char(7), @periodStart, 120), @periodStart, @periodEnd, @yearId);
                    IF @periodEnd = @end BREAK;
                    SET @periodStart = DATEADD(day, 1, @periodEnd);
                END;
            END;',
            N'@company int, @start date, @end date, @yearId int OUTPUT',
            @CompanyId, @YearStart, @YearEnd, @YearId OUTPUT;
    END;

    UPDATE dbo.ACC_SalesPostingSetup SET IsEnabled=@EnableSalesPosting WHERE CompanyId=@CompanyId;
    IF @@ROWCOUNT=0
        INSERT dbo.ACC_SalesPostingSetup (CompanyId,IsEnabled) VALUES (@CompanyId,@EnableSalesPosting);

    UPDATE s SET AccountId=a.Id
    FROM dbo.ACC_SalesPostingAccount s JOIN @Roles r ON r.Area='Sales' AND r.PostingRole=s.PostingRole
    JOIN dbo.ACC_Account a ON a.CompanyId=s.CompanyId AND a.Code=r.Code
    WHERE s.CompanyId=@CompanyId AND s.AccountId<>a.Id;
    INSERT dbo.ACC_SalesPostingAccount(CompanyId,PostingRole,AccountId)
    SELECT @CompanyId,r.PostingRole,a.Id FROM @Roles r JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=r.Code
    WHERE r.Area='Sales' AND NOT EXISTS (SELECT 1 FROM dbo.ACC_SalesPostingAccount s WHERE s.CompanyId=@CompanyId AND s.PostingRole=r.PostingRole);

    UPDATE i SET AccountId=a.Id
    FROM dbo.ACC_InventoryPostingAccount i JOIN @Roles r ON r.Area='Inventory' AND r.PostingRole=i.PostingRole
    JOIN dbo.ACC_Account a ON a.CompanyId=i.CompanyId AND a.Code=r.Code
    WHERE i.CompanyId=@CompanyId AND i.AccountId<>a.Id;
    INSERT dbo.ACC_InventoryPostingAccount(CompanyId,PostingRole,AccountId)
    SELECT @CompanyId,r.PostingRole,a.Id FROM @Roles r JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=r.Code
    WHERE r.Area='Inventory' AND NOT EXISTS (SELECT 1 FROM dbo.ACC_InventoryPostingAccount i WHERE i.CompanyId=@CompanyId AND i.PostingRole=r.PostingRole);

    COMMIT TRANSACTION;

    SELECT @StoreCode AS StoreCode, @CompanyId AS CompanyId, @YearId AS FinancialYearId,
           (SELECT COUNT(*) FROM dbo.ACC_Account WHERE CompanyId = @CompanyId) AS AccountCount,
           (SELECT COUNT(*) FROM dbo.ACC_Period WHERE CompanyId = @CompanyId) AS PeriodCount;
    SELECT r.Area,r.PostingRole,a.Code,a.NameEn
    FROM @Roles r JOIN dbo.ACC_Account a ON a.CompanyId=@CompanyId AND a.Code=r.Code
    ORDER BY r.Area,r.PostingRole;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
