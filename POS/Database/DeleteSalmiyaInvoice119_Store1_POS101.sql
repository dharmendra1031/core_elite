-- Targeted invoice removal. Take a database backup and run during a maintenance window.
-- Default is PREVIEW ONLY. Review the result sets, then set @Apply=1 and rerun.
-- Deletes only this sale header, its lines and verified stock movements.
-- LastInv, carts, held invoices, item master, reprint history and reading history are retained.
-- Closed/cancelled/returned/customer-linked invoices require separate reconciliation and are blocked.
USE [MVCERP_SALMIYA];
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'MVCERP_SALMIYA' THROW 57900,'Wrong database. Select MVCERP_SALMIYA.',1;
IF @@TRANCOUNT<>0 THROW 57901,'Use a fresh query window without an open transaction.',1;
DECLARE @Apply bit=0; -- 0 = preview; 1 = backup audit + delete + verify + commit
DECLARE @Store nvarchar(50)=N'1',@Pos int=101,@Invoice int=119;
DECLARE @Run uniqueidentifier=NEWID(),@HeaderId int,@Date date,@Locked bigint;
DECLARE @Headers nvarchar(max),@Lines nvarchar(max),@Stock nvarchar(max),@Balances nvarchar(max);
DECLARE @LineCount int,@StockCount int,@Deleted int;
DECLARE @Targets TABLE(ID decimal(18,0) PRIMARY KEY);
DECLARE @Affected TABLE(ProductNo nvarchar(100),BaseUom int,Removed decimal(24,6),BeforeQty decimal(24,6),
 PRIMARY KEY(ProductNo,BaseUom));
BEGIN TRY
 BEGIN TRANSACTION;
 EXEC dbo.usp_InventoryBegin;
 SELECT @Locked=COUNT_BIG(*) FROM dbo.POS_Stock WITH(TABLOCKX,HOLDLOCK);
 SELECT @Locked=COUNT_BIG(*) FROM dbo.POS_DayMast WITH(TABLOCKX,HOLDLOCK);
 SELECT @Locked=COUNT_BIG(*) FROM dbo.POS_DayTran WITH(TABLOCKX,HOLDLOCK);
 IF (SELECT COUNT(*) FROM dbo.POS_DayMast WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice)<>1
  THROW 57902,'Expected exactly one matching invoice header. It may already be deleted. Nothing changed.',1;
 SELECT @HeaderId=id,@Date=COALESCE(TRY_CONVERT(date,Ds_Date,23),TRY_CONVERT(date,Ds_Date,105),
   TRY_CONVERT(date,Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),Ds_DateNo),112))
 FROM dbo.POS_DayMast WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice;
 SELECT N'TARGET INVOICE' Section,* FROM dbo.POS_DayMast WHERE id=@HeaderId;
 SELECT N'TARGET LINES' Section,* FROM dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice;
 IF @Date IS NULL THROW 57903,'Invoice date cannot be resolved. Nothing changed.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_DayMast WHERE Store_No=@Store AND Ds_InvoiceNo=@Invoice AND id<>@HeaderId)
  THROW 57904,'Invoice number also exists under another POS/header in this store; stock has no POS key. Reconcile stock IDs manually.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_DayMast WHERE id=@HeaderId AND
   (ISNULL(Ds_Cancel,0)<>0 OR ISNULL(Ds_ZFlag,0)<>0 OR ISNULL(Ds_CustCode,0)<>0))
  THROW 57905,'Cancelled, Z-posted or customer-linked invoice: use a reconciled reversal instead of this delete script.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_DayMast WHERE Store_No=@Store AND Pre_PosNo=@Pos AND Pre_InvoiceNo=@Invoice)
  THROW 57906,'A return references this invoice. Reconcile the return before removing the original.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_XReading WHERE Store_No=@Store AND Ds_PosNo=@Pos AND @Invoice BETWEEN Ds_InvFrom AND Ds_InvTo)
  OR EXISTS(SELECT 1 FROM dbo.POS_DaySummary WHERE Store_No=@Store AND Ds_PosNo=@Pos AND @Invoice BETWEEN Ds_InvFrom AND Ds_InvTo)
  THROW 57907,'This invoice is included in a saved X/Z reading. Reconcile the reading before removal.',1;
 SELECT @LineCount=COUNT(*) FROM dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice;
 IF @LineCount=0 THROW 57908,'Invoice lines are missing. Reconcile before cleanup.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice
   AND (ISNULL(Ds_Qty,0)<=0 OR ISNULL(Ds_Rate,0)<0 OR ISNULL(Ds_RetFlag,0)<>0 OR ISNULL(Ds_Zflag,0)<>0))
  THROW 57909,'Non-sale/cancelled/zero-quantity lines found. Nothing changed.',1;
 IF EXISTS(SELECT 1 FROM dbo.POS_Stock WHERE Store_Code=@Store AND InvoiceNo=@Invoice AND Doctype=N'Sale Return')
  THROW 57910,'Same-number sale-return stock exists; its ownership must be reconciled first.',1;
 INSERT @Targets(ID) SELECT ID FROM dbo.POS_Stock WHERE Store_Code=@Store AND InvoiceNo=@Invoice AND Doctype=N'Sale';
 SELECT @StockCount=COUNT(*) FROM @Targets;
 IF EXISTS(SELECT 1 FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID WHERE
   ISNULL(TRY_CONVERT(date,S.Tran_Date,23),'19000101')<>@Date OR S.InventoryProductNo IS NULL
   OR S.InventoryBaseUOM_ID IS NULL OR ISNULL(S.InventoryFactor,0)<=0 OR ISNULL(S.BaseQtyDelta,0)>=0
   OR ISNULL(S.Sales,0)<=0 OR ISNULL(S.SalesReturn,0)<>0 OR ISNULL(S.StockQty,0)<>-S.Sales
   OR ABS(CONVERT(decimal(24,6),S.BaseQtyDelta)+CONVERT(decimal(24,6),S.Sales)*S.InventoryFactor)>0.000001)
  THROW 57911,'A stock movement has an unexpected date/direction/inventory snapshot. Nothing changed.',1;
 -- Compare the complete candidate movement set to invoice barcode/UOM quantities in both directions.
 ;WITH L AS(
  SELECT LTRIM(RTRIM(Ds_BarCode)) Barcode,UOM_ID Uom,SUM(CONVERT(decimal(24,6),Ds_Qty)) Qty
  FROM dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice AND ISNULL(Ds_ProdID,N'')<>N'0'
  GROUP BY LTRIM(RTRIM(Ds_BarCode)),UOM_ID
 ),S AS(
  SELECT LTRIM(RTRIM(X.ItemCode)) Barcode,X.uomid Uom,SUM(CONVERT(decimal(24,6),X.Sales)) Qty
  FROM dbo.POS_Stock X JOIN @Targets T ON T.ID=X.ID GROUP BY LTRIM(RTRIM(X.ItemCode)),X.uomid
 )
 SELECT COALESCE(L.Barcode,S.Barcode) Barcode,COALESCE(L.Uom,S.Uom) Uom,L.Qty InvoiceQty,S.Qty StockQty INTO #MovementMatch
 FROM L FULL JOIN S ON S.Barcode=L.Barcode AND S.Uom=L.Uom;
 IF EXISTS(SELECT 1 FROM #MovementMatch WHERE InvoiceQty IS NULL OR StockQty IS NULL OR InvoiceQty<>StockQty)
  THROW 57912,'Stock movements do not exactly match invoice items/UOM/quantities. Do not delete by invoice number alone.',1;
 INSERT @Affected(ProductNo,BaseUom,Removed)
 SELECT S.InventoryProductNo,S.InventoryBaseUOM_ID,SUM(CONVERT(decimal(24,6),S.BaseQtyDelta))
 FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID GROUP BY S.InventoryProductNo,S.InventoryBaseUOM_ID;
 UPDATE A SET BeforeQty=ISNULL(B.Qty,0) FROM @Affected A OUTER APPLY(
  SELECT SUM(CONVERT(decimal(24,6),BaseQtyDelta)) Qty FROM dbo.POS_Stock
  WHERE Store_Code=@Store AND InventoryProductNo=A.ProductNo AND InventoryBaseUOM_ID=A.BaseUom) B;
 SELECT @Headers=(SELECT * FROM dbo.POS_DayMast WHERE id=@HeaderId FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @Lines=(SELECT * FROM dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @Stock=(SELECT S.* FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID ORDER BY S.ID FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @Balances=(SELECT ProductNo,BaseUom,BeforeQty,Removed,BeforeQty-Removed ExpectedAfterQty FROM @Affected FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT N'TARGET STOCK' Section,S.* FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID ORDER BY S.ID;
 SELECT * FROM #MovementMatch;
 SELECT ProductNo,BaseUom,BeforeQty,Removed RemovedBaseQtyDelta,BeforeQty-Removed ExpectedAfterQty FROM @Affected;
 IF @Apply=1
 BEGIN
  IF OBJECT_ID(N'dbo.POS_InvoiceDeleteAudit',N'U') IS NULL
   CREATE TABLE dbo.POS_InvoiceDeleteAudit(
    RunId uniqueidentifier NOT NULL PRIMARY KEY,DeletedAtUTC datetime2(0) NOT NULL,DatabaseName sysname NOT NULL,
    StoreCode nvarchar(50) NOT NULL,PosNo int NOT NULL,InvoiceNo int NOT NULL,
    HeaderJson nvarchar(max) NOT NULL,LinesJson nvarchar(max) NOT NULL,StockJson nvarchar(max) NOT NULL,BalancesJson nvarchar(max) NOT NULL);
  INSERT dbo.POS_InvoiceDeleteAudit VALUES(@Run,SYSUTCDATETIME(),DB_NAME(),@Store,@Pos,@Invoice,@Headers,@Lines,@Stock,@Balances);
  DELETE S FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID;
  IF @@ROWCOUNT<>@StockCount THROW 57913,'Unexpected stock delete count. Rolling back.',1;
  DELETE dbo.POS_DayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice;
  IF @@ROWCOUNT<>@LineCount THROW 57914,'Unexpected invoice-line delete count. Rolling back.',1;
  DELETE dbo.POS_DayMast WHERE id=@HeaderId AND Store_No=@Store AND Ds_PosNo=@Pos AND Ds_InvoiceNo=@Invoice;
  IF @@ROWCOUNT<>1 THROW 57915,'Unexpected header delete count. Rolling back.',1;
 END;
 EXEC dbo.usp_InventoryAssertChanged @Enforce=1;
 IF EXISTS(SELECT 1 FROM @Affected A OUTER APPLY(
  SELECT ISNULL(SUM(CONVERT(decimal(24,6),BaseQtyDelta)),0) Qty FROM dbo.POS_Stock
  WHERE Store_Code=@Store AND InventoryProductNo=A.ProductNo AND InventoryBaseUOM_ID=A.BaseUom) B
  WHERE B.Qty<>A.BeforeQty-CASE WHEN @Apply=1 THEN A.Removed ELSE 0 END)
  THROW 57916,'Stock balance verification failed. Rolling back.',1;
 DROP TABLE #MovementMatch;
 IF @Apply=1
 BEGIN
  COMMIT TRANSACTION;
  SELECT N'APPLIED' Result,@Run AuditRunId,@Invoice InvoiceNo,@Store StoreCode,@Pos PosNo,@LineCount DeletedLines,@StockCount DeletedStockRows;
 END
 ELSE
 BEGIN
  ROLLBACK TRANSACTION;
  SELECT N'PREVIEW ONLY - no rows deleted. Review results, then set @Apply=1.' Result;
 END;
 EXEC sys.sp_set_session_context @key=N'InventoryTxnToken',@value=NULL;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 IF OBJECT_ID(N'tempdb..#MovementMatch') IS NOT NULL DROP TABLE #MovementMatch;
 EXEC sys.sp_set_session_context @key=N'InventoryTxnToken',@value=NULL;
 THROW;
END CATCH;
