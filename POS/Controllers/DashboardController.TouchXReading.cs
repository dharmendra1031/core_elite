using Microsoft.Reporting.WebForms;
using POS.Models;
using POS.Services;
using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;

namespace POS.Controllers
{
    public partial class DashboardController
    {
        [HttpGet]
        public ActionResult TouchXReading()
        {
            Response.Cache.SetNoStore();
            return View();
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult TouchXReading(string password)
        {
            Response.Cache.SetNoStore();
            string store = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            short pos;
            if (string.IsNullOrEmpty(store) || !short.TryParse(Convert.ToString(Session["Posno"]), out pos) || pos <= 0)
            {
                return TouchXReadingError("Sign in to a store and POS before generating an X-Reading.");
            }

            if (Session["TouchXReadingRetryUtc"] is DateTime retry && retry > DateTime.UtcNow)
            {
                return TouchXReadingError("Too many incorrect passwords. Try again in one minute.");
            }

            password = (password ?? "").Trim();
            POS_Users approver = null;
            if (password.Length > 0 && password.Length <= 100)
            {
                string encrypted = Cryptography.Encrypt(password);
                approver = db.POS_Users.AsNoTracking().Where(u => u.Location_ID == store && u.XPass == encrypted)
                    .OrderBy(u => u.id).AsEnumerable()
                    .FirstOrDefault(u => string.Equals(u.XPass, encrypted, StringComparison.Ordinal));
            }

            if (approver == null)
            {
                int failures = (Session["TouchXReadingFailures"] as int? ?? 0) + 1;
                if (failures >= 5)
                {
                    Session["TouchXReadingRetryUtc"] = DateTime.UtcNow.AddMinutes(1);
                    failures = 0;
                }
                Session["TouchXReadingFailures"] = failures;
                return TouchXReadingError("Incorrect X-Reading password.");
            }

            Session.Remove("TouchXReadingFailures");
            Session.Remove("TouchXReadingRetryUtc");
            var now = DateTime.Now;
            var rows = new DataTable();

            using (var tx = db.Database.BeginTransaction(IsolationLevel.Serializable))
            using (var command = (SqlCommand)db.Database.Connection.CreateCommand())
            {
                command.Transaction = (SqlTransaction)tx.UnderlyingTransaction;
                command.CommandText = TouchXReadingSql;
                command.Parameters.Add(new SqlParameter("@Store", store));
                command.Parameters.Add(new SqlParameter("@Pos", pos));
                command.Parameters.Add(new SqlParameter("@Date", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@DisplayDate", now.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@DateNo", int.Parse(now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@Time", now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@Approver", approver.UserName ?? ""));
                command.Parameters.Add(new SqlParameter("@Operator", Convert.ToString(Session["UserName"])));

                using (var adapter = new SqlDataAdapter(command))
                    adapter.Fill(rows);

                if (rows.Rows.Count == 0)
                {
                    return TouchXReadingError("No unclosed invoices were found for this POS shift.");
                }
                tx.Commit();
            }

            using (var report = new LocalReport())
            {
                report.ReportPath = Server.MapPath("~/Reports/TouchXReading.rdlc");
                report.DataSources.Add(new ReportDataSource("DataSet1", rows));
                report.SetParameters(new ReportParameter("ReportParameter1", ""));
                ProfessionalReportHeader.Apply(report, Session);
                Response.AddHeader("Content-Disposition", "inline; filename=X-Reading.pdf");
                // Match the 80 mm RDLC and avoid an A4-length blank tail for short readings.
                // Longer reports retain normal pagination rather than clipping cashier rows.
                double receiptHeightCm = Math.Min(29.7, 16.970 + 7.300 * rows.Rows.Count);
                string deviceInfo = "<DeviceInfo><PageWidth>8cm</PageWidth><PageHeight>"
                    + receiptHeightCm.ToString("0.###", CultureInfo.InvariantCulture)
                    + "cm</PageHeight></DeviceInfo>";
                return File(report.Render("PDF", deviceInfo), "application/pdf");
            }
        }

        private ActionResult TouchXReadingError(string message)
        {
            if (Request.IsAjaxRequest())
            {
                Response.StatusCode = 400;
                Response.TrySkipIisCustomErrors = true;
                return Json(new { message });
            }
            ModelState.AddModelError("", message);
            return View("TouchXReading");
        }

        private const string TouchXReadingSql = @"
SET NOCOUNT ON;
DECLARE @Shift int = (SELECT ISNULL(MAX(Ds_RecNo),0)+1 FROM dbo.POS_DaySummary WITH (UPDLOCK,HOLDLOCK) WHERE Store_No=@Store AND Ds_PosNo=@Pos);
SELECT ISNULL(Ds_Cashier,N'') AS Cashier, COUNT(Ds_InvoiceNo) AS InvoiceCount,
       MIN(Ds_InvoiceNo) AS InvoiceFrom, MAX(Ds_InvoiceNo) AS InvoiceTo,
       SUM(ISNULL(Ds_Cash,0)) AS Cash,
       SUM(ISNULL(Ds_Knet,0)) AS Knet, SUM(ISNULL(Ds_Visa,0)) AS Visa,
       SUM(ISNULL(Ds_Master,0)) AS Mastercard, SUM(ISNULL(Ds_AmEx,0)) AS Amex,
       SUM(ISNULL(Ds_Coupon,0)) AS Coupon, SUM(ISNULL(Ds_RetAmt,0)) AS Returns,
       SUM(ISNULL(Ds_Link,0)) AS LinkAmount, SUM(ISNULL(Ds_Amount,0)) AS NetSales,
       SUM(CASE WHEN Ds_PayMode='CREDIT' THEN ISNULL(Ds_Amount,0) ELSE 0 END) AS CreditSales,
       SUM(ISNULL(Ds_CostAmount,0)) AS Cost
INTO #TouchXTotals
FROM dbo.POS_DayMast
WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_ZFlag=0 AND ISNULL(Ds_Cancel,0)=0
GROUP BY ISNULL(Ds_Cashier,N'');

IF NOT EXISTS (SELECT 1 FROM #TouchXTotals) RETURN;

DECLARE @Reading int = (SELECT ISNULL(MAX(Ds_RecNo),0)+1 FROM dbo.POS_XReading WITH (UPDLOCK,HOLDLOCK)
                         WHERE Store_No=@Store AND Ds_PosNo=@Pos);
INSERT dbo.POS_SalesX
    (Ds_RecNo,Ds_PosNo,Ds_Date,Ds_DateNo,Ds_Time,Ds_Amount,Ds_Knet,Ds_Visa,Ds_Master,Ds_Am,
     Ds_Coupon,Ds_Ret,Ds_UserName,Ds_Count,Ds_AdminName,Store_No,Ds_CostAmount)
SELECT @Reading,@Pos,@Date,@DateNo,@Time,Cash,Knet,Visa,Mastercard,Amex,Coupon,Returns,Cashier,
       InvoiceCount,@Approver,@Store,Cost FROM #TouchXTotals;

INSERT dbo.POS_XReading
    (Ds_RecNo,Ds_PosNo,Ds_Date,Ds_DateNo,Ds_Time,Ds_Amount,Ds_InvFrom,Ds_InvTo,Ds_UserName,
     Ds_AmtKnet,Ds_AmtVisa,Ds_AmtMaster,Ds_AmtAm,Ds_Coupon,trass,Ds_Ret,Total_ZAmount,
     Ds_AdminName,Store_No,Ds_CostAmount)
SELECT @Reading,@Pos,@Date,@DateNo,@Time,SUM(Cash),MIN(InvoiceFrom),MAX(InvoiceTo),@Operator,
       SUM(Knet),SUM(Visa),SUM(Mastercard),SUM(Amex),SUM(Coupon),0,SUM(Returns),
       SUM(Cash+Knet+Visa+Mastercard+Amex+Coupon+LinkAmount),@Approver,@Store,SUM(Cost)
FROM #TouchXTotals;

SELECT @Shift AS ShiftNo,h.Ds_RecNo,h.Ds_PosNo,@DisplayDate AS Ds_Date,h.Ds_Time,h.Ds_Amount,h.Ds_InvFrom,h.Ds_InvTo,
       h.Ds_AmtKnet,h.Ds_AmtVisa,h.Ds_AmtMaster,h.Ds_AmtAm,h.Ds_Coupon,h.Ds_Ret,h.Ds_AdminName,
       h.Total_ZAmount, t.Knet AS Ds_Knet,t.Visa AS Ds_Visa,t.Mastercard AS Ds_Master,t.Amex AS Ds_Am,
       t.InvoiceCount AS Ds_Count,t.Cash AS SalesAmount,t.Coupon AS SalesCoupon,t.Returns AS SalesRet,
       t.Cashier AS Ds_UserName,t.LinkAmount,t.CreditSales,t.NetSales,
       c.CompanyNameArb,c.BranchNameArb,c.Image1,c.Image2
FROM dbo.POS_XReading h CROSS JOIN #TouchXTotals t
OUTER APPLY (SELECT TOP (1) CompanyNameArb,BranchNameArb,Image1,Image2
             FROM dbo.POS_AppCompany WHERE Store_Code=@Store AND PosNo=@Pos ORDER BY id) c
WHERE h.Store_No=@Store AND h.Ds_PosNo=@Pos AND h.Ds_RecNo=@Reading ORDER BY t.Cashier;";

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult TouchZReading(string password, int shift, bool reprint = false)
        {
            Response.Cache.SetNoStore();
            string store = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            short pos;
            if (Session["UserName"] == null || !ModuleAccess.Has(HttpContext, PosModule.Reports) || string.IsNullOrEmpty(store) || !short.TryParse(Convert.ToString(Session["Posno"]), out pos) || pos <= 0 || shift <= 0)
                return TouchXReadingError("Invalid store, POS or shift.");
            if (Session["TouchZRetryUtc"] is DateTime retry && retry > DateTime.UtcNow)
                return TouchXReadingError("Too many incorrect passwords. Try again in one minute.");
            password = password ?? "";
            POS_Users approver = null;
            if (password.Length > 0 && password.Length <= 100)
            {
                string encrypted = Cryptography.Encrypt(password);
                approver = db.POS_Users.AsNoTracking().Where(u => u.Location_ID == store && u.ZPass == encrypted).OrderBy(u => u.id).AsEnumerable().FirstOrDefault(u => string.Equals(u.ZPass, encrypted, StringComparison.Ordinal));
            }
            if (approver == null)
            {
                int failures = (Session["TouchZFailures"] as int? ?? 0) + 1;
                if (failures >= 5) { Session["TouchZRetryUtc"] = DateTime.UtcNow.AddMinutes(1); failures = 0; }
                Session["TouchZFailures"] = failures;
                return TouchXReadingError("Incorrect Z-Reading password.");
            }
            Session.Remove("TouchZFailures"); Session.Remove("TouchZRetryUtc");
            var now = DateTime.Now;
            var rows = new DataTable();
            byte[] pdf;
            using (var tx = db.Database.BeginTransaction(IsolationLevel.Serializable))
            using (var command = (SqlCommand)db.Database.Connection.CreateCommand())
            {
                command.Transaction = (SqlTransaction)tx.UnderlyingTransaction;
                command.CommandTimeout = 90;
                command.Parameters.Add(new SqlParameter("@Store", store));
                command.Parameters.Add(new SqlParameter("@Pos", pos));
                command.Parameters.Add(new SqlParameter("@RequestedShift", shift));
                command.Parameters.Add(new SqlParameter("@Date", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@DateNo", int.Parse(now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@Time", now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new SqlParameter("@Approver", approver.UserName ?? ""));
                if (!reprint)
                {
                    command.CommandText = TouchZCloseSql;
                    if (!object.Equals(command.ExecuteScalar(), 1))
                        return TouchXReadingError("Shift already closed, no eligible invoices, or an unfinished sale exists. Refresh POS or reprint the closed shift.");
                }
                command.CommandText = TouchZReadSql;
                using (var adapter = new SqlDataAdapter(command)) adapter.Fill(rows);
                if (rows.Rows.Count == 0) return TouchXReadingError("No saved Z-Reading found for this shift.");
                // Render before committing: a rendering failure rolls back a new closing.
                using (var report = new LocalReport())
                {
                    report.ReportPath = Server.MapPath("~/Reports/TouchZReading.rdlc");
                    report.DataSources.Add(new ReportDataSource("DataSet1", rows));
                    report.SetParameters(new ReportParameter("ReportParameter1", reprint ? "REPRINT" : ""));
                    ProfessionalReportHeader.Apply(report, Session);
                    double height = Math.Min(29.7, 18.32 + 7.3 * rows.Rows.Count);
                    pdf = report.Render("PDF", "<DeviceInfo><PageWidth>8cm</PageWidth><PageHeight>" + height.ToString("0.###", CultureInfo.InvariantCulture) + "cm</PageHeight></DeviceInfo>");
                }
                tx.Commit();
            }
            Response.AddHeader("X-Closed-Shift", shift.ToString(CultureInfo.InvariantCulture));
            return File(pdf, "application/pdf");
        }
        private const string TouchZCloseSql = @"SET NOCOUNT ON;
DECLARE @Shift int = (SELECT ISNULL(MAX(Ds_RecNo),0)+1 FROM dbo.POS_DaySummary WITH (UPDLOCK,HOLDLOCK) WHERE Store_No=@Store AND Ds_PosNo=@Pos);
IF @Shift<>@RequestedShift RETURN;
IF EXISTS (SELECT 1 FROM dbo.POS_TempDayTran WHERE Store_No=@Store AND Ds_PosNo=@Pos) RETURN;
SELECT ISNULL(Ds_Cashier,N'') AS Cashier, COUNT(Ds_InvoiceNo) AS InvoiceCount,
       MIN(Ds_InvoiceNo) AS InvoiceFrom, MAX(Ds_InvoiceNo) AS InvoiceTo,
       SUM(ISNULL(Ds_Cash,0)) AS Cash,
       SUM(ISNULL(Ds_Knet,0)) AS Knet, SUM(ISNULL(Ds_Visa,0)) AS Visa,
       SUM(ISNULL(Ds_Master,0)) AS Mastercard, SUM(ISNULL(Ds_AmEx,0)) AS Amex,
       SUM(ISNULL(Ds_Coupon,0)) AS Coupon, SUM(ISNULL(Ds_RetAmt,0)) AS Returns,
       SUM(ISNULL(Ds_Link,0)) AS LinkAmount, SUM(ISNULL(Ds_Amount,0)) AS NetSales,
       SUM(CASE WHEN Ds_PayMode='CREDIT' THEN ISNULL(Ds_Amount,0) ELSE 0 END) AS CreditSales,
       SUM(ISNULL(Ds_CostAmount,0)) AS Cost
INTO #TouchZTotals
FROM dbo.POS_DayMast
WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_ZFlag=0 AND ISNULL(Ds_Cancel,0)=0
GROUP BY ISNULL(Ds_Cashier,N'');

SELECT ISNULL(Cashier,N'') AS Cashier, SUM(Amount) AS Amount,
       SUM(OpeningBalanceApplied) AS OpeningBalanceAmount
INTO #TouchZDueCollections
FROM dbo.POS_CustomerPayment
WHERE StoreCode=@Store AND CollectionPosNo=@Pos AND CollectionShiftNo=@Shift AND ReversedUtc IS NULL
GROUP BY ISNULL(Cashier,N'');

DECLARE @DueCollectionAmount decimal(28,3) = (SELECT ISNULL(SUM(Amount),0) FROM #TouchZDueCollections);
DECLARE @OpeningBalanceCollectionAmount decimal(28,3) = (SELECT ISNULL(SUM(OpeningBalanceAmount),0) FROM #TouchZDueCollections);
DECLARE @InvoiceTender decimal(28,3) = (
    SELECT SUM(CONVERT(decimal(28,3),Cash)+CONVERT(decimal(28,3),Knet)+CONVERT(decimal(28,3),Visa)
        +CONVERT(decimal(28,3),Mastercard)+CONVERT(decimal(28,3),Amex)+CONVERT(decimal(28,3),Coupon)
        +CONVERT(decimal(28,3),LinkAmount))
    FROM #TouchZTotals);
IF NOT EXISTS (SELECT 1 FROM #TouchZTotals)
    INSERT #TouchZTotals (Cashier,InvoiceCount,InvoiceFrom,InvoiceTo,Cash,Knet,Visa,Mastercard,Amex,Coupon,Returns,LinkAmount,NetSales,CreditSales,Cost)
    SELECT Cashier,0,NULL,NULL,0,0,0,0,0,0,0,0,0,0,0 FROM #TouchZDueCollections;

IF NOT EXISTS (SELECT 1 FROM #TouchZTotals) RETURN;
INSERT dbo.POS_SalesManSales (Ds_RecNo,Ds_PosNo,Ds_Date,Ds_DateNo,Ds_Time,Ds_Amount,Ds_Knet,Ds_Visa,Ds_Master,Ds_Am,Ds_Coupon,Ds_Ret,Ds_UserName,Ds_CountTINV,Ds_CountSH,Ds_CountNonSH,Ds_AdminName,Store_No,Ds_CostAmount)
SELECT @Shift,@Pos,@Date,@DateNo,@Time,Cash,Knet,Visa,Mastercard,Amex,Coupon,Returns,Cashier,InvoiceCount,InvoiceCount,InvoiceCount,@Approver,@Store,Cost FROM #TouchZTotals;
INSERT dbo.POS_DaySummary (Ds_RecNo,Ds_PosNo,Ds_Date,Ds_DateNo,Ds_Time,Ds_Amount,Ds_InvFrom,Ds_InvTo,Ds_UserNo,Ds_AmtKnet,Ds_AmtVisa,Ds_AmtMaster,Ds_AmtAm,Ds_Coupon,Ds_Ret,Total_ZAmount,Store_No,Total_ZAmountCost,DueCollectionAmount,OpeningBalanceCollectionAmount)
SELECT @Shift,@Pos,@Date,@DateNo,@Time,SUM(Cash),MIN(InvoiceFrom),MAX(InvoiceTo),@Approver,SUM(Knet),SUM(Visa),SUM(Mastercard),SUM(Amex),SUM(Coupon),SUM(Returns),ISNULL(@InvoiceTender,0)+@DueCollectionAmount,@Store,SUM(Cost),@DueCollectionAmount,@OpeningBalanceCollectionAmount FROM #TouchZTotals;
INSERT dbo.POS_CountInvCancel (Inv,Cashier,Admuser,RecNo,Inv_Amt,TotalAmt,Store_No,Ds_PosNo)
SELECT Ds_InvoiceNo,Ds_Cashier,AdmUser,@Shift,SUM(ISNULL(Ds_Total,0)),SUM(SUM(ISNULL(Ds_Total,0))) OVER(PARTITION BY Ds_Cashier),@Store,@Pos FROM dbo.POS_TempDayTranDel WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_Zno=@Shift AND CTYPE='Invoice Cancel' GROUP BY Ds_InvoiceNo,Ds_Cashier,AdmUser;
INSERT dbo.pos_CountCashdrawer (visit_id,EmpName,RecNo,Store_No,Ds_PosNo)
SELECT COUNT(Visit_id),EmpName,@Shift,@Store,@Pos FROM dbo.POS_CashdrawerDetails WHERE Store_No=@Store AND POS_No=CONVERT(nvarchar(50),@Pos) AND RecNo=@Shift GROUP BY EmpName;
UPDATE dbo.POS_DayMast SET Ds_ZFlag=1,Ds_Shift=@Shift,Ds_ZNo=@Shift WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_ZFlag=0;
UPDATE dbo.POS_DayTran SET Ds_Zflag=1,Ds_Zno=@Shift WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_Zflag=0;
SELECT CAST(1 AS int);
";
        private const string TouchZReadSql = @"SET NOCOUNT ON;
;WITH Extra AS (SELECT ISNULL(Ds_Cashier,N'') Cashier,SUM(ISNULL(Ds_Link,0)) LinkAmount,SUM(ISNULL(Ds_Amount,0)) NetSales,SUM(CASE WHEN Ds_PayMode='CREDIT' THEN ISNULL(Ds_Amount,0) ELSE 0 END) CreditSales FROM dbo.POS_DayMast WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_ZFlag=1 AND Ds_ZNo=@RequestedShift AND ISNULL(Ds_Cancel,0)=0 GROUP BY ISNULL(Ds_Cashier,N'')), Cashiers AS (SELECT ISNULL(Ds_UserName,N'') Cashier,SUM(ISNULL(Ds_CountTINV,0)) InvoiceCount,SUM(ISNULL(Ds_Amount,0)) Cash,SUM(ISNULL(Ds_Knet,0)) Knet,SUM(ISNULL(Ds_Visa,0)) Visa,SUM(ISNULL(Ds_Master,0)) Mastercard,SUM(ISNULL(Ds_Am,0)) Amex,SUM(ISNULL(Ds_Coupon,0)) Coupon,SUM(ISNULL(Ds_Ret,0)) Returns FROM dbo.POS_SalesManSales WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_RecNo=@RequestedShift GROUP BY ISNULL(Ds_UserName,N''))
SELECT h.Ds_RecNo AS ShiftNo,h.Ds_RecNo,h.Ds_PosNo,COALESCE(CONVERT(varchar(10),TRY_CONVERT(date,h.Ds_Date,23),105),h.Ds_Date) Ds_Date,h.Ds_Time,ISNULL(h.Ds_Amount,0) Ds_Amount,h.Ds_InvFrom,h.Ds_InvTo,ISNULL(h.Ds_AmtKnet,0) Ds_AmtKnet,ISNULL(h.Ds_AmtVisa,0) Ds_AmtVisa,ISNULL(h.Ds_AmtMaster,0) Ds_AmtMaster,ISNULL(h.Ds_AmtAm,0) Ds_AmtAm,ISNULL(h.Ds_Coupon,0) Ds_Coupon,ISNULL(h.Ds_Ret,0) Ds_Ret,h.Ds_UserNo Ds_AdminName,ISNULL(h.Total_ZAmount,0) Total_ZAmount,t.Knet Ds_Knet,t.Visa Ds_Visa,t.Mastercard Ds_Master,t.Amex Ds_Am,t.InvoiceCount Ds_Count,t.Cash SalesAmount,t.Coupon SalesCoupon,t.Returns SalesRet,t.Cashier Ds_UserName,ISNULL(e.LinkAmount,0) LinkAmount,ISNULL(e.CreditSales,0) CreditSales,ISNULL(e.NetSales,0) NetSales,c.CompanyNameArb,c.BranchNameArb,c.Image1,c.Image2,
(SELECT COUNT(*) FROM dbo.POS_CountInvCancel WHERE Store_No=TRY_CONVERT(int,@Store) AND Ds_PosNo=@Pos AND RecNo=@RequestedShift) CancelCount,
(SELECT ISNULL(SUM(visit_id),0) FROM dbo.pos_CountCashdrawer WHERE Store_No=TRY_CONVERT(int,@Store) AND Ds_PosNo=@Pos AND RecNo=@RequestedShift) DrawerCount,
(SELECT ISNULL(SUM(Total_ZAmount),0) FROM dbo.POS_DaySummary WHERE Store_No=@Store AND Ds_PosNo=@Pos AND Ds_RecNo<@RequestedShift) PreviousTotal,
ISNULL(h.DueCollectionAmount,0) - ISNULL(h.OpeningBalanceCollectionAmount,0) AS DueCollectionAmount,
ISNULL(h.OpeningBalanceCollectionAmount,0) AS OpeningBalanceCollectionAmount
FROM dbo.POS_DaySummary h CROSS JOIN Cashiers t LEFT JOIN Extra e ON e.Cashier=t.Cashier OUTER APPLY (SELECT TOP(1) CompanyNameArb,BranchNameArb,Image1,Image2 FROM dbo.POS_AppCompany WHERE Store_Code=@Store AND PosNo=@Pos ORDER BY id) c WHERE h.Store_No=@Store AND h.Ds_PosNo=@Pos AND h.Ds_RecNo=@RequestedShift ORDER BY t.Cashier;
";
    }
}
