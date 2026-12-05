-- MVCERP_SALMIYA: remove ONLY the three selected obsolete Sale movements.
-- Close POS/other stock writers before APPLY. Keep a current full database backup.
-- First run unchanged (@Apply=0). To delete the verified rows, change ONLY @Apply to 1.
-- Does not delete invoices, reset LastInv, clear carts, or modify inventory mappings.
USE [MVCERP_SALMIYA];
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME()<>N'MVCERP_SALMIYA'
 THROW 57600,'Wrong database. This script is for MVCERP_SALMIYA only.',1;
IF @@TRANCOUNT<>0
 THROW 57601,'Run this script in a new query window without an existing transaction.',1;

DECLARE @Apply bit=0; -- 0 = preview only; 1 = audit backup + targeted delete + commit
DECLARE @RunId uniqueidentifier=NEWID(),@LockedRows bigint,@Deleted int=0;
DECLARE @Before decimal(24,6),@After decimal(24,6),@RemovedDelta decimal(24,6);
DECLARE @BackupJson nvarchar(max),@PreservedJson nvarchar(max),@HeadersJson nvarchar(max),@LinesJson nvarchar(max);
DECLARE @Targets TABLE(ID decimal(18,0) PRIMARY KEY,InvoiceNo int);
INSERT @Targets(ID,InvoiceNo) VALUES(2,1),(3,2),(4,3);

BEGIN TRY
 BEGIN TRANSACTION;
 EXEC dbo.usp_InventoryBegin;
 -- Hold a consistent maintenance snapshot until this short transaction finishes.
 SELECT @LockedRows=COUNT_BIG(*) FROM dbo.POS_Stock WITH(TABLOCKX,HOLDLOCK);
 SELECT @LockedRows=COUNT_BIG(*) FROM dbo.POS_DayMast WITH(TABLOCKX,HOLDLOCK);
 SELECT @LockedRows=COUNT_BIG(*) FROM dbo.POS_DayTran WITH(TABLOCKX,HOLDLOCK);

 IF (SELECT COUNT(*) FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID)<>3
  THROW 57602,'Expected stock IDs 2,3,4 are missing. They may already be cleaned; nothing was changed.',1;
 IF EXISTS(
  SELECT 1 FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID
  WHERE ISNULL(S.Doctype,N'')<>N'Sale' OR ISNULL(S.InvoiceNo,-1)<>T.InvoiceNo
   OR ISNULL(S.Store_Code,N'')<>N'1' OR ISNULL(S.ItemCode,N'')<>N'0010010001001'
   OR ISNULL(S.uomid,-1)<>3 OR ISNULL(TRY_CONVERT(date,S.Tran_Date,23),'19000101')<>CONVERT(date,'20261027',112)
   OR ISNULL(CONVERT(decimal(18,6),S.StockQty),0)<>-1
   OR ISNULL(CONVERT(decimal(18,6),S.Sales),0)<>1
   OR ISNULL(S.InventoryProductNo,N'')<>N'0010010001'
   OR ISNULL(S.InventoryBaseUOM_ID,-1)<>3 OR ISNULL(S.InventoryFactor,0)<>1
   OR ISNULL(S.BaseQtyDelta,0)<>-1)
  THROW 57603,'A selected stock row differs from the reviewed screenshot. Nothing was changed.',1;

 -- These are the existing valid invoice movements; preserve all of them.
 IF (SELECT COUNT(*) FROM dbo.POS_Stock WHERE ID IN(1,5,6,7,8))<>5
  THROW 57604,'The preserved movement set changed. Reconcile before cleanup.',1;
 IF (SELECT COUNT(*) FROM dbo.POS_DayMast WHERE Store_No=N'1' AND Ds_PosNo=101 AND Ds_InvoiceNo IN(1,2,3,4))<>4
  THROW 57605,'Valid invoices 1-4 changed. Reconcile before cleanup.',1;
 IF (SELECT COUNT(*) FROM dbo.POS_DayTran WHERE Store_No=N'1' AND Ds_PosNo=101 AND Ds_InvoiceNo IN(1,2,3,4)
     AND Ds_BarCode=N'0010010001001' AND Ds_Qty=1)<>4
  THROW 57606,'Valid invoice lines changed. Reconcile before cleanup.',1;

 SELECT @Before=ISNULL(SUM(BaseQtyDelta),0) FROM dbo.POS_Stock
 WHERE Store_Code=N'1' AND InventoryProductNo=N'0010010001' AND InventoryBaseUOM_ID=3;
 IF @Before<>201
  THROW 57607,'Current product balance differs from the reviewed 201 PCS. Recheck before cleanup.',1;
 SELECT @RemovedDelta=SUM(S.BaseQtyDelta) FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID;
 SELECT @BackupJson=(SELECT S.* FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID ORDER BY S.ID FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @PreservedJson=(SELECT * FROM dbo.POS_Stock WHERE ID IN(1,5,6,7,8) ORDER BY ID FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @HeadersJson=(SELECT * FROM dbo.POS_DayMast ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);
 SELECT @LinesJson=(SELECT * FROM dbo.POS_DayTran ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);

 SELECT @Apply ApplyRequested,S.* FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID ORDER BY S.ID;
 SELECT @Before BeforeBaseQty,@RemovedDelta RemovedBaseQtyDelta,@Before-@RemovedDelta ExpectedAfterBaseQty;

 IF @Apply=1
 BEGIN
  IF OBJECT_ID(N'dbo.POS_StockCleanupAudit',N'U') IS NULL
   CREATE TABLE dbo.POS_StockCleanupAudit
   (
    RunId uniqueidentifier NOT NULL CONSTRAINT PK_POS_StockCleanupAudit PRIMARY KEY,
    DeletedAtUTC datetime2(0) NOT NULL,
    DatabaseName sysname NOT NULL,
    Reason nvarchar(500) NOT NULL,
    DeletedRowsJson nvarchar(max) NOT NULL,
    BeforeBaseQty decimal(24,6) NOT NULL,
    AfterBaseQty decimal(24,6) NOT NULL
   );
  INSERT dbo.POS_StockCleanupAudit(RunId,DeletedAtUTC,DatabaseName,Reason,DeletedRowsJson,BeforeBaseQty,AfterBaseQty)
  VALUES(@RunId,SYSUTCDATETIME(),DB_NAME(),N'Remove selected obsolete Sale stock IDs 2,3,4; preserve current invoices and stock IDs 1,5,6,7,8.',
         @BackupJson,@Before,@Before-@RemovedDelta);

  DELETE S FROM dbo.POS_Stock S JOIN @Targets T ON T.ID=S.ID;
  SET @Deleted=@@ROWCOUNT;
  IF @Deleted<>3 THROW 57608,'Unexpected delete count. Transaction rolled back.',1;
 END;

 EXEC dbo.usp_InventoryAssertChanged @Enforce=1;
 SELECT @After=ISNULL(SUM(BaseQtyDelta),0) FROM dbo.POS_Stock
 WHERE Store_Code=N'1' AND InventoryProductNo=N'0010010001' AND InventoryBaseUOM_ID=3;
 IF @After<>CASE WHEN @Apply=1 THEN @Before-@RemovedDelta ELSE @Before END
  THROW 57609,'Stock balance verification failed. Transaction rolled back.',1;
 IF @PreservedJson<>(SELECT * FROM dbo.POS_Stock WHERE ID IN(1,5,6,7,8) ORDER BY ID FOR JSON PATH,INCLUDE_NULL_VALUES)
  THROW 57610,'Preserved stock rows changed. Transaction rolled back.',1;
 IF @HeadersJson<>(SELECT * FROM dbo.POS_DayMast ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)
    OR @LinesJson<>(SELECT * FROM dbo.POS_DayTran ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)
  THROW 57611,'Invoice data changed. Transaction rolled back.',1;

 IF @Apply=1
 BEGIN
  COMMIT TRANSACTION;
  SELECT N'APPLIED' Result,@RunId AuditRunId,@Deleted DeletedStockRows,@Before BeforeBaseQty,@After AfterBaseQty;
 END
 ELSE
 BEGIN
  ROLLBACK TRANSACTION;
  SELECT N'PREVIEW ONLY - no data changed. Set @Apply=1 to apply.' Result,0 DeletedStockRows,@Before CurrentBaseQty,@Before-@RemovedDelta ExpectedAfterBaseQty;
 END;
 SELECT Store_Code,ItemCode,uomid,Product_No,FactorToBase,BaseStockQty,StockQty
 FROM dbo.vw_InventoryAvailableByUom WHERE Store_Code=N'1' AND Product_No=N'0010010001' ORDER BY uomid;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 EXEC sys.sp_set_session_context @key=N'InventoryTxnToken',@value=NULL;
 THROW;
END CATCH;
