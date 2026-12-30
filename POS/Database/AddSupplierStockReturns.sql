-- Apply to each POS database before deploying supplier-wide returns.
-- SQL Server captures these settings when compiling the function and procedure.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.POS_PurchaseHD',N'SupplierStockReturn') IS NULL
    ALTER TABLE dbo.POS_PurchaseHD ADD SupplierStockReturn bit NOT NULL
        CONSTRAINT DF_POS_PurchaseHD_SupplierStockReturn DEFAULT (0);
GO
CREATE OR ALTER FUNCTION dbo.SupplierReturnOpeningQuantity
(
    @StoreCode nvarchar(20), @Barcode nvarchar(64), @Uom int, @Date date, @ExcludeReturn int
)
RETURNS TABLE
AS RETURN
(
    SELECT OpeningQty = ISNULL((
        SELECT SUM(CONVERT(decimal(18,3),s.StockQty))
        FROM dbo.POS_Stock s
        WHERE s.Store_Code=@StoreCode AND s.ItemCode=@Barcode AND s.uomid=@Uom
          AND s.Doctype=N'Inventory' AND s.StockQty>0
          AND TRY_CONVERT(date,s.Tran_Date,23)<=@Date
    ),0) - ISNULL((
        SELECT SUM(CONVERT(decimal(18,3),p.Ds_RetQty))
        FROM dbo.POS_Purchase p
        JOIN dbo.POS_PurchaseHD h ON h.Store_Code=p.Store_Code AND h.Doc_Type=p.Doc_Type AND h.Ds_TransNo=p.Ds_TransNo
        WHERE p.Store_Code=@StoreCode AND p.Ds_BarCode=@Barcode AND p.UOM_ID=@Uom
          AND p.Doc_Type=N'Purchase Return' AND p.Ds_PreInvoiceNo=-1 AND h.SupplierStockReturn=1
          AND (@ExcludeReturn IS NULL OR p.Ds_TransNo<>@ExcludeReturn)
    ),0)
);
GO
CREATE OR ALTER PROCEDURE dbo.SP_SaveSupplierStockReturn
(
    @StoreCode       NVARCHAR(20),
    @StoreName       NVARCHAR(150) = NULL,
    @TransType       NVARCHAR(10),
    @Ds_TransNo      INT = NULL,
    @Ds_InvoiceNo    NVARCHAR(20),
    @SourcePurchaseTransNo INT,
    @SUPP_CODE       NVARCHAR(50),
    @SUPP_NAME       NVARCHAR(200),
    @InvType         NVARCHAR(20) = NULL,
    @NetTotal        DECIMAL(18,3) = 0,
    @Ds_Date         DATE,
    @UserName        NVARCHAR(100),
    @DiscAmt         DECIMAL(18,3) = 0,
    @DiscPer         DECIMAL(18,3) = 0,
    @FreeAmt         DECIMAL(18,3) = 0,
    @FreePer         DECIMAL(18,3) = 0,
    @NetTotalSale    DECIMAL(18,3) = 0,
    @Detail          dbo.POS_PurchaseReturnItemType READONLY
)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    SET @StoreCode = LTRIM(RTRIM(ISNULL(@StoreCode, N'')));
    SET @SUPP_CODE = LTRIM(RTRIM(ISNULL(@SUPP_CODE, N'')));
    SET @SUPP_NAME = LTRIM(RTRIM(ISNULL(@SUPP_NAME, N'')));
    SET @Ds_InvoiceNo = LTRIM(RTRIM(ISNULL(@Ds_InvoiceNo, N'')));
    SET @TransType = UPPER(LTRIM(RTRIM(ISNULL(@TransType, N'NEW'))));
    SET @TransType = CASE WHEN @TransType = N'EDIT' THEN N'EDIT' ELSE N'NEW' END;
    SET @Ds_Date = ISNULL(@Ds_Date, CONVERT(date, GETDATE()));
    SET @UserName = NULLIF(LTRIM(RTRIM(ISNULL(@UserName, N''))), N'');

    IF @StoreCode = N''
        THROW 52002, 'Store Code is required.', 1;

    SELECT @StoreName = Store_Name
    FROM dbo.POS_Stores_definition
    WHERE Store_Code = @StoreCode;

    IF NULLIF(LTRIM(RTRIM(ISNULL(@StoreName, N''))), N'') IS NULL
        THROW 52003, 'Invalid Store Code.', 1;

    IF @SUPP_CODE = N'' OR NOT EXISTS (SELECT 1 FROM dbo.POS_Suppliers WHERE SUPP_CODE = @SUPP_CODE)
        THROW 52004, 'Invalid Supplier Code.', 1;

    IF @SourcePurchaseTransNo <> 0
        THROW 52016, 'Supplier stock returns do not take a source transaction number.', 1;

    IF @Ds_Date > CONVERT(date, GETDATE())
        THROW 52006, 'Future date is not allowed.', 1;

    IF NOT EXISTS (SELECT 1 FROM @Detail)
        THROW 52007, 'No Purchase Return item found.', 1;

    IF EXISTS
    (
        SELECT 1 FROM @Detail
        WHERE NULLIF(LTRIM(RTRIM(ISNULL(Ds_BarCode,N''))),N'') IS NULL
           OR NULLIF(LTRIM(RTRIM(ISNULL(Ds_ProdID,N''))),N'') IS NULL
           OR ISNULL(UOM_ID,0) <= 0
           OR ISNULL(Ds_Qty,0) <= 0
           OR ISNULL(RetQty,0) <= 0
           OR RetQty > Ds_Qty
    )
        THROW 52008, 'Every row requires Product, Barcode, UOM, available Purchase Qty and valid Return Qty.', 1;

    IF EXISTS
    (
        SELECT LTRIM(RTRIM(Ds_BarCode)), UOM_ID
        FROM @Detail
        GROUP BY LTRIM(RTRIM(Ds_BarCode)), UOM_ID
        HAVING COUNT(*) > 1
    )
        THROW 52009, 'Duplicate Item/UOM is not allowed.', 1;

    DECLARE @Now DATETIME = GETDATE();
    DECLARE @Time NVARCHAR(10) = CONVERT(NVARCHAR(5), @Now, 108);
    DECLARE @DateText NVARCHAR(15) = CONVERT(NVARCHAR(10), @Ds_Date, 120);
    DECLARE @DateNo INT = CONVERT(INT, CONVERT(CHAR(8), @Ds_Date, 112));
    DECLARE @FinalTransNo INT;
    DECLARE @SourcePurchaseInvoiceNo NVARCHAR(20);
    DECLARE @OldReturnID INT;

    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @OpeningLockResult int, @OpeningLock nvarchar(255)=N'SupplierStockReturn:'+@StoreCode;
        EXEC @OpeningLockResult=sys.sp_getapplock @Resource=@OpeningLock,@LockMode=N'Exclusive',
            @LockOwner=N'Transaction',@LockTimeout=15000;
        IF @OpeningLockResult<0
            THROW 52020, 'Another supplier stock return is being saved. Please retry.', 1;
        EXEC dbo.usp_InventoryBegin;
        DECLARE @InventoryToken uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'InventoryTxnToken'));

        SET @SourcePurchaseInvoiceNo = @Ds_InvoiceNo;

    SELECT
        ROW_NUMBER() OVER (ORDER BY MIN(ISNULL(D.Sno,0)), LTRIM(RTRIM(D.Ds_BarCode)), D.UOM_ID) AS Sno,
        MAX(ISNULL(D.Product_CostPrice,0)) AS Product_CostPrice,
        MAX(ISNULL(D.Ds_Rate,0)) AS Ds_Rate,
        MAX(ISNULL(D.Ds_Qty,0)) AS AvailableQtySent,
        SUM(ISNULL(D.RetQty,0)) AS RetQty,
        MAX(ISNULL(D.TotalSale,0)) AS TotalSaleSent,
        LTRIM(RTRIM(D.Ds_BarCode)) AS Ds_BarCode,
        MAX(LTRIM(RTRIM(D.Ds_ProdID))) AS Ds_ProdID,
        MAX(NULLIF(LTRIM(RTRIM(D.group_code)),N'')) AS group_code,
        MAX(NULLIF(LTRIM(RTRIM(D.Ds_PName)),N'')) AS Ds_PName,
        D.UOM_ID
    INTO #Lines
    FROM @Detail D
    GROUP BY LTRIM(RTRIM(D.Ds_BarCode)), D.UOM_ID;

    IF @TransType = N'EDIT'
    BEGIN
        IF ISNULL(@Ds_TransNo,0) <= 0
            THROW 52012, 'Return Transaction No. is required for edit.', 1;

        SELECT @OldReturnID = ID
        FROM dbo.POS_PurchaseHD WITH (UPDLOCK, HOLDLOCK)
        WHERE Doc_Type = N'Purchase Return'
          AND Store_Code = @StoreCode
          AND Ds_TransNo = @Ds_TransNo AND SupplierStockReturn = 1 AND SUPP_CODE = @SUPP_CODE;

        IF @OldReturnID IS NULL
            THROW 52013, 'Purchase Return transaction was not found in the selected Store.', 1;

        SET @FinalTransNo = @Ds_TransNo;
    END

        IF @TransType = N'NEW'
        BEGIN
            SELECT @FinalTransNo = ISNULL(MAX(Ds_TransNo),1000) + 1
            FROM dbo.POS_PurchaseHD WITH (UPDLOCK, HOLDLOCK)
            WHERE Doc_Type = N'Purchase Return'
              AND Store_Code = @StoreCode;
        END


        -- Allocate oldest purchases first. Keep the actual cost and source transaction on each allocation.
        ;WITH Sources AS
        (
            SELECT L.Sno, P.Ds_TransNo, P.ID AS PurchaseLineId, P.Ds_DateNo AS DateNo,
                   P.Ds_Qty AS PurchasedQty, P.Product_CostPrice AS Cost, P.Ds_Rate AS Rate,
                   P.Packing, CONVERT(nvarchar(20),H.Ds_InvoiceNo) AS InvoiceNo,
                   ISNULL(SUM(P.Ds_Qty) OVER (PARTITION BY L.Sno,P.Ds_TransNo ORDER BY P.ID
                     ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING),0) AS EarlierInvoiceQty
            FROM #Lines L
            JOIN dbo.POS_Purchase P WITH (UPDLOCK,HOLDLOCK) ON P.Store_Code=@StoreCode
              AND P.SUPP_CODE=@SUPP_CODE AND P.Doc_Type=N'Purchase' AND P.Ds_DateNo<=@DateNo
              AND P.Ds_BarCode=L.Ds_BarCode AND P.UOM_ID=L.UOM_ID AND P.Ds_ProdID=L.Ds_ProdID AND P.Ds_Qty>0
            JOIN dbo.POS_PurchaseHD H ON H.Store_Code=P.Store_Code AND H.Doc_Type=P.Doc_Type
              AND H.Ds_TransNo=P.Ds_TransNo AND H.SUPP_CODE=P.SUPP_CODE
        ),
        Remaining AS
        (
            SELECT S.*, L.RetQty, S.PurchasedQty -
                   CASE WHEN ISNULL(R.Qty,0)>S.EarlierInvoiceQty THEN R.Qty-S.EarlierInvoiceQty ELSE 0 END AS Available
            FROM Sources S JOIN #Lines L ON L.Sno=S.Sno
            OUTER APPLY (
                SELECT SUM(R.Ds_RetQty) AS Qty FROM dbo.POS_Purchase R WITH (UPDLOCK,HOLDLOCK)
                WHERE R.Store_Code=@StoreCode AND R.SUPP_CODE=@SUPP_CODE AND R.Doc_Type=N'Purchase Return'
                  AND (@TransType<>N'EDIT' OR R.Ds_TransNo<>@FinalTransNo)
                  AND R.Ds_BarCode=L.Ds_BarCode AND R.UOM_ID=L.UOM_ID
                  AND (R.Ds_PreInvoiceNo=S.Ds_TransNo OR (ISNULL(R.Ds_PreInvoiceNo,0)=0 AND R.Ds_InvoiceNo=S.InvoiceNo))
            ) R
        ),
        Ordered AS
        (
            SELECT *, ISNULL(SUM(Available) OVER (PARTITION BY Sno ORDER BY DateNo,Ds_TransNo,PurchaseLineId
                ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING),0) AS AllocatedBefore
            FROM Remaining WHERE Available>0
        )
        SELECT Sno,Ds_TransNo,PurchaseLineId,Available,Cost,Rate,Packing,
               CASE WHEN RetQty-AllocatedBefore<Available THEN RetQty-AllocatedBefore ELSE Available END AS Qty
        INTO #Allocation
        FROM Ordered WHERE RetQty>AllocatedBefore;

        -- Opening stock has no source invoice. Use the latest eligible supplier invoice price
        -- and mark the allocation separately so it never reduces that invoice's return balance.
        INSERT #Allocation (Sno,Ds_TransNo,PurchaseLineId,Available,Cost,Rate,Packing,Qty)
        SELECT L.Sno,-1,P.ID,O.OpeningQty,P.Product_CostPrice,P.Ds_Rate,P.Packing,
               L.RetQty-ISNULL(A.Qty,0)
        FROM #Lines L
        OUTER APPLY (SELECT SUM(Qty) AS Qty FROM #Allocation WHERE Sno=L.Sno) A
        CROSS APPLY dbo.SupplierReturnOpeningQuantity(@StoreCode,L.Ds_BarCode,L.UOM_ID,@Ds_Date,
            CASE WHEN @TransType=N'EDIT' THEN @FinalTransNo END) O
        CROSS APPLY (
            SELECT TOP (1) P.ID,P.Product_CostPrice,P.Ds_Rate,P.Packing
            FROM dbo.POS_Purchase P WITH (UPDLOCK,HOLDLOCK)
            WHERE P.Store_Code=@StoreCode AND P.SUPP_CODE=@SUPP_CODE AND P.Doc_Type=N'Purchase'
              AND P.Ds_BarCode=L.Ds_BarCode AND P.UOM_ID=L.UOM_ID AND P.Ds_ProdID=L.Ds_ProdID
              AND P.Ds_DateNo<=@DateNo AND P.Ds_Qty>0 AND P.Product_CostPrice IS NOT NULL
            ORDER BY P.Ds_DateNo DESC,P.Ds_TransNo DESC,P.ID DESC
        ) P
        WHERE L.RetQty>ISNULL(A.Qty,0) AND L.RetQty-ISNULL(A.Qty,0)<=O.OpeningQty;

        IF EXISTS (SELECT 1 FROM #Lines L OUTER APPLY
            (SELECT SUM(A.Qty) AS Qty FROM #Allocation A WHERE A.Sno=L.Sno) A WHERE ISNULL(A.Qty,0)<>L.RetQty)
            THROW 52014, 'Return quantity exceeds the eligible supplier purchases and opening stock, or an invoice cost is unavailable.', 1;

        IF EXISTS (SELECT 1 FROM #Lines L
            LEFT JOIN dbo.POS_InventoryUnitMap M ON M.Barcode=L.Ds_BarCode AND M.UOM_ID=L.UOM_ID AND M.Product_No=L.Ds_ProdID
            LEFT JOIN dbo.POS_InventoryBaseUnit B ON B.Product_No=M.Product_No
            WHERE B.Product_No IS NULL OR ISNULL(M.FactorToBase,0)<=0)
            THROW 52019, 'Invalid inventory conversion for Purchase Return.', 1;

        /* Current store stock. During edit add back this voucher's old quantity. */
        SELECT
            S.ItemCode,
            S.uomid,
            SUM(ISNULL(S.StockQty,0)) AS StockBalance
        INTO #Stock
        FROM dbo.vw_InventoryAvailableByUom S WITH (UPDLOCK, HOLDLOCK)
        WHERE S.Store_Code = @StoreCode
        GROUP BY S.ItemCode, S.uomid;

        SELECT
            P.Ds_BarCode,
            P.UOM_ID,
            SUM(ISNULL(P.Ds_RetQty,0)) AS OldReturnQty
        INTO #OldReturn
        FROM dbo.POS_Purchase P
        WHERE @TransType = N'EDIT'
          AND P.Doc_Type = N'Purchase Return'
          AND P.Store_Code = @StoreCode
          AND P.Ds_TransNo = @FinalTransNo
        GROUP BY P.Ds_BarCode, P.UOM_ID;

        IF EXISTS
        (
            SELECT 1
            FROM #Lines L
            LEFT JOIN #Stock S
              ON S.ItemCode = L.Ds_BarCode
             AND ISNULL(S.uomid,0) = ISNULL(L.UOM_ID,0)
            LEFT JOIN #OldReturn O
              ON O.Ds_BarCode = L.Ds_BarCode
             AND ISNULL(O.UOM_ID,0) = ISNULL(L.UOM_ID,0)
            WHERE L.RetQty > ISNULL(S.StockBalance,0) + ISNULL(O.OldReturnQty,0)
        )
            THROW 52015, 'Return Qty is greater than the available Store Stock.', 1;

        IF @TransType = N'EDIT'
        BEGIN
            /* Log all common source/log columns without depending on optional legacy columns. */
            DECLARE @HdColumns NVARCHAR(MAX), @DtlColumns NVARCHAR(MAX), @Sql NVARCHAR(MAX);
            DECLARE @HdAuditColumns NVARCHAR(200)=N'', @HdAuditValues NVARCHAR(200)=N'';
            DECLARE @DtlAuditColumns NVARCHAR(200)=N'', @DtlAuditValues NVARCHAR(200)=N'';

            IF COL_LENGTH('dbo.POS_PurchaseHD_LOG','EditBy') IS NOT NULL
            BEGIN
                SET @HdAuditColumns += N',[EditBy]';
                SET @HdAuditValues += N',@PUser';
            END
            IF COL_LENGTH('dbo.POS_PurchaseHD_LOG','EditDate') IS NOT NULL
            BEGIN
                SET @HdAuditColumns += N',[EditDate]';
                SET @HdAuditValues += N',@PNow';
            END
            IF COL_LENGTH('dbo.POS_Purchase_LOG','EditBy') IS NOT NULL
            BEGIN
                SET @DtlAuditColumns += N',[EditBy]';
                SET @DtlAuditValues += N',@PUser';
            END
            IF COL_LENGTH('dbo.POS_Purchase_LOG','EditDate') IS NOT NULL
            BEGIN
                SET @DtlAuditColumns += N',[EditDate]';
                SET @DtlAuditValues += N',@PNow';
            END

            SELECT @HdColumns = STUFF((
                SELECT N',' + QUOTENAME(C.name)
                FROM sys.columns C
                INNER JOIN sys.columns L
                  ON L.object_id = OBJECT_ID(N'dbo.POS_PurchaseHD_LOG')
                 AND L.name = C.name
                 AND L.is_identity = 0 AND L.is_computed = 0
                WHERE C.object_id = OBJECT_ID(N'dbo.POS_PurchaseHD')
                  AND C.is_identity = 0 AND C.is_computed = 0
                  AND C.name NOT IN (N'EditBy',N'EditDate')
                ORDER BY C.column_id
                FOR XML PATH(''), TYPE).value('.','nvarchar(max)'),1,1,N'');

            IF NULLIF(@HdColumns,N'') IS NOT NULL
            BEGIN
                SET @Sql = N'INSERT INTO dbo.POS_PurchaseHD_LOG(' + @HdColumns + @HdAuditColumns + N') SELECT ' + @HdColumns + @HdAuditValues +
                           N' FROM dbo.POS_PurchaseHD WHERE Doc_Type=N''Purchase Return'' AND Store_Code=@PStore AND Ds_TransNo=@PTrans;';
                EXEC sys.sp_executesql @Sql,
                    N'@PStore nvarchar(20), @PTrans int, @PUser nvarchar(100), @PNow datetime',
                    @PStore=@StoreCode, @PTrans=@FinalTransNo, @PUser=@UserName, @PNow=@Now;
            END

            SELECT @DtlColumns = STUFF((
                SELECT N',' + QUOTENAME(C.name)
                FROM sys.columns C
                INNER JOIN sys.columns L
                  ON L.object_id = OBJECT_ID(N'dbo.POS_Purchase_LOG')
                 AND L.name = C.name
                 AND L.is_identity = 0 AND L.is_computed = 0
                WHERE C.object_id = OBJECT_ID(N'dbo.POS_Purchase')
                  AND C.is_identity = 0 AND C.is_computed = 0
                  AND C.name NOT IN (N'EditBy',N'EditDate')
                ORDER BY C.column_id
                FOR XML PATH(''), TYPE).value('.','nvarchar(max)'),1,1,N'');

            IF NULLIF(@DtlColumns,N'') IS NOT NULL
            BEGIN
                SET @Sql = N'INSERT INTO dbo.POS_Purchase_LOG(' + @DtlColumns + @DtlAuditColumns + N') SELECT ' + @DtlColumns + @DtlAuditValues +
                           N' FROM dbo.POS_Purchase WHERE Doc_Type=N''Purchase Return'' AND Store_Code=@PStore AND Ds_TransNo=@PTrans;';
                EXEC sys.sp_executesql @Sql,
                    N'@PStore nvarchar(20), @PTrans int, @PUser nvarchar(100), @PNow datetime',
                    @PStore=@StoreCode, @PTrans=@FinalTransNo, @PUser=@UserName, @PNow=@Now;
            END

            INSERT dbo.POS_InventoryChangedScope(Token,Store_Code,Product_No)
            SELECT DISTINCT @InventoryToken,Store_Code,InventoryProductNo
            FROM dbo.POS_Stock WHERE Store_Code=@StoreCode AND Doctype=N'Purchase Return' AND InvoiceNo=@FinalTransNo;

            DELETE FROM dbo.POS_Stock
            WHERE Store_Code = @StoreCode
              AND Doctype = N'Purchase Return'
              AND InvoiceNo = @FinalTransNo;

            DELETE FROM dbo.POS_Purchase
            WHERE Doc_Type = N'Purchase Return'
              AND Store_Code = @StoreCode
              AND Ds_TransNo = @FinalTransNo;

            DELETE FROM dbo.POS_PurchaseHD
            WHERE Doc_Type = N'Purchase Return'
              AND Store_Code = @StoreCode
              AND Ds_TransNo = @FinalTransNo;
        END

        SELECT @NetTotal=SUM(ROUND(Qty*ISNULL(Cost,0),3)),
               @NetTotalSale=SUM(ROUND(Qty*ISNULL(Rate,0),3))
        FROM #Allocation;

        INSERT dbo.POS_PurchaseHD
        (Ds_InvoiceNo,Ds_TransNo,Ds_Date,Ds_Time,Ds_DateNo,Ds_Cashier,Transfer_State,
         SUPP_CODE,SUPP_NAME,Doc_Type,NetTotal,CreatedAt,DiscAmt,DiscPer,FreeAmt,FreePer,NetTotalSale,InvType,Store_Code,SupplierStockReturn)
        VALUES
        (@SourcePurchaseInvoiceNo,@FinalTransNo,@DateText,@Time,@DateNo,@UserName,0,@SUPP_CODE,@SUPP_NAME,
         N'Purchase Return',@NetTotal,@Now,0,0,0,0,@NetTotalSale,@InvType,@StoreCode,1);

        INSERT dbo.POS_Purchase
        (Sno,Ds_InvoiceNo,Ds_TransNo,Ds_Date,Ds_Time,Ds_DateNo,Ds_Rate,Ds_Qty,Ds_Total,Ds_Cashier,
         Ds_BarCode,Ds_ProdID,Transfer_State,group_code,Ds_PName,Store_No,Store_Code,UOM_ID,Packing,
         SUPP_CODE,SUPP_NAME,Product_CostPrice,Ds_RetFlag,Doc_Type,NetTotal,Ds_RetQty,Ds_PreInvoiceNo,
         CreatedAt,TotalSale,freeqty,costforCal)
        SELECT ROW_NUMBER() OVER(ORDER BY L.Sno,A.Ds_TransNo,A.PurchaseLineId),@SourcePurchaseInvoiceNo,@FinalTransNo,
               @DateText,@Time,@DateNo,ISNULL(A.Rate,0),A.Available,ROUND(A.Qty*ISNULL(A.Cost,0),3),@UserName,
               L.Ds_BarCode,L.Ds_ProdID,0,L.group_code,L.Ds_PName,@StoreCode,@StoreCode,L.UOM_ID,
               COALESCE(A.Packing,CONVERT(nvarchar(20),L.UOM_ID)),@SUPP_CODE,@SUPP_NAME,ISNULL(A.Cost,0),
               1,N'Purchase Return',ROUND(A.Qty*ISNULL(A.Cost,0),3),A.Qty,A.Ds_TransNo,@Now,
               ROUND(A.Qty*ISNULL(A.Rate,0),3),0,ISNULL(A.Cost,0)
        FROM #Allocation A JOIN #Lines L ON L.Sno=A.Sno;

        INSERT INTO dbo.POS_Stock
        (
            Doctype, ItemCode, InvoiceNo, Tran_Date, uomid,
            PurchaseReturn, StockQty, Inventory, Store_Code, Store_Name,
            InventoryProductNo, InventoryBaseUOM_ID, InventoryFactor, BaseQtyDelta
        )
        SELECT
            N'Purchase Return', L.Ds_BarCode, @FinalTransNo,
            CONVERT(NVARCHAR(10), @Ds_Date, 23), L.UOM_ID,
            L.RetQty, -L.RetQty, -L.RetQty, @StoreCode, @StoreName,
            M.Product_No,B.BaseUOM_ID,M.FactorToBase,
            CONVERT(decimal(24,6),-L.RetQty*M.FactorToBase)
        FROM #Lines L
        JOIN dbo.POS_InventoryUnitMap M ON M.Barcode=L.Ds_BarCode AND M.UOM_ID=L.UOM_ID AND M.Product_No=L.Ds_ProdID
        JOIN dbo.POS_InventoryBaseUnit B ON B.Product_No=M.Product_No;

        INSERT dbo.POS_InventoryChangedScope(Token,Store_Code,Product_No)
        SELECT DISTINCT @InventoryToken,@StoreCode,M.Product_No
        FROM #Lines L JOIN dbo.POS_InventoryUnitMap M ON M.Barcode=L.Ds_BarCode AND M.UOM_ID=L.UOM_ID
        WHERE NOT EXISTS (SELECT 1 FROM dbo.POS_InventoryChangedScope C WHERE C.Token=@InventoryToken AND C.Store_Code=@StoreCode AND C.Product_No=M.Product_No);

        EXEC dbo.usp_AssignInventoryFinancialYear @StoreCode=@StoreCode,@DocumentType=N'Purchase Return',@TransactionNo=@FinalTransNo;
        EXEC dbo.usp_InventoryAssertChanged @Enforce=1;
        COMMIT TRANSACTION;

        SELECT
            1 AS Success,
            CASE WHEN @TransType=N'EDIT' THEN N'Purchase Return updated successfully.' ELSE N'Purchase Return saved successfully.' END AS Message,
            @FinalTransNo AS TranNo;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        SELECT 0 AS Success, ERROR_MESSAGE() AS Message, CAST(NULL AS INT) AS TranNo;
    END CATCH
END
GO

