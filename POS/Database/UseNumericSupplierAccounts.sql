-- Run after AddStoreSupplierAccounts.sql in each deployment database.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
CREATE OR ALTER PROCEDURE dbo.usp_SetNumericSupplierLedger
    @CompanyId int, @SupplierId int, @RenameLegacy bit=0
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1
        THROW 51400,'Supplier account setup requires an active transaction.',1;
    DECLARE @Lock int,@Resource nvarchar(255)=CONCAT(N'SupplierLedger:',@CompanyId);
    EXEC @Lock=sys.sp_getapplock @Resource=@Resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
    IF @Lock<0 THROW 51401,'Supplier account numbering is busy. Please retry.',1;

    DECLARE @AccountId int,@OldCode nvarchar(30),@Parent int,@Group int,@Suffix int,@Code nvarchar(30);
    SELECT @AccountId=a.Id,@OldCode=a.Code FROM dbo.ACC_SupplierAccount l
    JOIN dbo.ACC_Account a ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
    WHERE l.CompanyId=@CompanyId AND l.SupplierId=@SupplierId;
    IF @AccountId IS NOT NULL AND (@RenameLegacy=0 OR @OldCode<>CONCAT(N'SUP-',@SupplierId)) RETURN;

    SELECT @Parent=Id FROM dbo.ACC_Account WITH (UPDLOCK,HOLDLOCK)
    WHERE CompanyId=@CompanyId AND Code=N'0004' AND IsGroup=1 AND IsActive=1 AND AccountType='Liability';
    IF @Parent IS NULL
    BEGIN
        IF EXISTS(SELECT 1 FROM dbo.ACC_Account WHERE CompanyId=@CompanyId AND Code=N'0004')
            THROW 51402,'Account 0004 must be an active liability group for supplier numbering.',1;
        INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,IsGroup,NormalBalance)
        VALUES(@CompanyId,N'0004',N'Current Liabilities',N'الالتزامات المتداولة','Liability',1,'Credit');
        SET @Parent=CONVERT(int,SCOPE_IDENTITY());
    END;
    SELECT @Group=Id FROM dbo.ACC_Account WITH (UPDLOCK,HOLDLOCK)
    WHERE CompanyId=@CompanyId AND Code=N'00040002' AND ParentId=@Parent AND IsGroup=1 AND IsActive=1
      AND AccountType='Liability' AND NameEn=N'Supplier Ledgers';
    IF @Group IS NULL
    BEGIN
        IF EXISTS(SELECT 1 FROM dbo.ACC_Account WHERE CompanyId=@CompanyId AND Code=N'00040002')
            THROW 51403,'Account 00040002 is already used by an incompatible account.',1;
        INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,NormalBalance)
        VALUES(@CompanyId,N'00040002',N'Supplier Ledgers',N'حسابات الموردين','Liability',@Parent,1,'Credit');
        SET @Group=CONVERT(int,SCOPE_IDENTITY());
    END;
    SELECT @Suffix=ISNULL(MAX(TRY_CONVERT(int,RIGHT(Code,4))),0)+1
    FROM dbo.ACC_Account WITH (UPDLOCK,HOLDLOCK)
    WHERE CompanyId=@CompanyId AND Code LIKE N'00040002%' AND LEN(Code)=12;
    IF @Suffix>9999 THROW 51404,'Supplier account numbering range is full.',1;
    SET @Code=N'00040002'+RIGHT(N'0000'+CONVERT(nvarchar(4),@Suffix),4);

    IF @AccountId IS NULL
    BEGIN
        INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,NormalBalance)
        SELECT @CompanyId,@Code,SUPP_NAME_ENG,SUPP_NAME,'Liability',@Group,0,'Credit'
        FROM dbo.POS_Suppliers WHERE id=@SupplierId;
        IF @@ROWCOUNT<>1 THROW 51405,'Supplier was not found for account creation.',1;
        SET @AccountId=CONVERT(int,SCOPE_IDENTITY());
        INSERT dbo.ACC_SupplierAccount(CompanyId,SupplierId,AccountId) VALUES(@CompanyId,@SupplierId,@AccountId);
    END
    ELSE
    BEGIN
        UPDATE dbo.ACC_Account SET Code=@Code,ParentId=@Group
        WHERE CompanyId=@CompanyId AND Id=@AccountId AND AccountType='Liability' AND IsGroup=0;
        IF @@ROWCOUNT<>1 THROW 51406,'The linked supplier account is not a liability ledger.',1;
    END;
END;
GO

BEGIN TRANSACTION;
DECLARE @Company int,@Supplier int;
DECLARE legacy CURSOR LOCAL STATIC FOR
    SELECT l.CompanyId,l.SupplierId FROM dbo.ACC_SupplierAccount l
    JOIN dbo.ACC_Account a ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
    WHERE a.Code=CONCAT(N'SUP-',l.SupplierId) ORDER BY l.CompanyId,l.SupplierId;
OPEN legacy;
FETCH NEXT FROM legacy INTO @Company,@Supplier;
WHILE @@FETCH_STATUS=0
BEGIN
    EXEC dbo.usp_SetNumericSupplierLedger @Company,@Supplier,@RenameLegacy=1;
    FETCH NEXT FROM legacy INTO @Company,@Supplier;
END;
CLOSE legacy;
DEALLOCATE legacy;
COMMIT;
GO
