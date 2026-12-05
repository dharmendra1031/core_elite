using Microsoft.Reporting.WebForms;
using POS.Services;
using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Web;
using System.Web.Mvc;

public partial class ReportController
{
    [HttpGet]
    public ActionResult DayClosingReceipt()
    {
        if (Session["UserName"] == null) return RedirectToAction("Index", "Home");
        ViewBag.lang = GetSessionValue();
        ViewBag.IsAdmin = IsInventoryReportAdmin();
        var isAdmin = IsInventoryReportAdmin();
        var storeCode = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"] ?? "").Trim();
        var stores = new List<SelectListItem>();
        using (var connection = new SqlConnection(strcon))
        using (var command = new SqlCommand(@"SELECT Store_Code, Store_Name FROM dbo.POS_Stores_definition
            WHERE @Admin=1 OR LTRIM(RTRIM(Store_Code))=@Store ORDER BY Store_Name", connection))
        {
            command.Parameters.Add("@Admin", SqlDbType.Bit).Value = isAdmin;
            command.Parameters.Add("@Store", SqlDbType.NVarChar, 20).Value = storeCode;
            connection.Open();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read()) stores.Add(new SelectListItem {
                    Value = Convert.ToString(reader[0]).Trim(),
                    Text = Convert.ToString(reader[1]).Trim()
                });
            }
        }
        if (isAdmin && stores.Count > 0 && !stores.Exists(x => x.Value == storeCode))
            storeCode = stores[0].Value;
        ViewBag.Stores = stores;
        ViewBag.StoreCode = storeCode;
        ViewBag.Today = DateTime.Today.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public ActionResult DayClosingReceipt(string storeCode, string reportDate, int posNo = 0, string reportType = "receipt")
    {
        if (Session["UserName"] == null) return RedirectToAction("Index", "Home");
        if (!string.Equals(reportType, "receipt", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(reportType, "a4", StringComparison.OrdinalIgnoreCase))
            return new HttpStatusCodeResult(400, "Invalid report type.");
        DateTime day;
        if (!DateTime.TryParseExact(reportDate, "dd-MM-yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out day) || day.Year < 1753 || day.Date > DateTime.Today || posNo < 0 || posNo > 32767)
            return new HttpStatusCodeResult(400, "Invalid report date or POS number.");
        string store, storeName, error;
        if (!TryResolveInventoryReportStore(storeCode, out store, out storeName, out error))
            return new HttpStatusCodeResult(400, "Invalid store selection.");
        var data = new DataTable();
        using (var connection = new SqlConnection(strcon))
        using (var command = new SqlCommand(DayClosingReceiptSql, connection))
        using (var adapter = new SqlDataAdapter(command))
        {
            command.CommandTimeout = 60;
            command.Parameters.Add("@Store", SqlDbType.NVarChar, 20).Value = store;
            command.Parameters.Add("@Day", SqlDbType.Date).Value = day.Date;
            command.Parameters.Add("@Pos", SqlDbType.Int).Value = posNo;
            adapter.Fill(data);
        }
        var details = new DataTable();
        if (string.Equals(reportType, "a4", StringComparison.OrdinalIgnoreCase))
        {
            using (var connection = new SqlConnection(strcon))
            using (var command = new SqlCommand(DayClosingDetailsSql, connection))
            using (var adapter = new SqlDataAdapter(command))
            {
                command.CommandTimeout = 60;
                command.Parameters.Add("@Store", SqlDbType.NVarChar, 20).Value = store;
                command.Parameters.Add("@Day", SqlDbType.Date).Value = day.Date;
                command.Parameters.Add("@Pos", SqlDbType.Int).Value = posNo;
                adapter.Fill(details);
            }
        }
        var company = CompanyBranding.Load(store, posNo == 0 ? 0 : posNo, false, strcon);
        using (var report = new LocalReport())
        {
            report.ReportPath = Server.MapPath(string.Equals(reportType, "a4", StringComparison.OrdinalIgnoreCase)
                ? "~/Reports/DayClosingA4.rdlc"
                : "~/Reports/DayClosingReceipt80mm.rdlc");
            report.DataSources.Add(new ReportDataSource("DayClosingData", data));
            if (string.Equals(reportType, "a4", StringComparison.OrdinalIgnoreCase))
                report.DataSources.Add(new ReportDataSource("DayClosingDetails", details));
            report.SetParameters(new[] {
                new ReportParameter("CompanyEnglish", company.NameEnglish ?? ""),
                new ReportParameter("CompanyArabic", company.NameArabic ?? ""),
                new ReportParameter("CompanySubtitle", company.AddressEnglish ?? ""),
                new ReportParameter("CompanyAddressArabic", company.AddressArabic ?? ""),
                new ReportParameter("CompanyPhone", company.Phone ?? ""),
                new ReportParameter("ReportDate", day.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)),
                new ReportParameter("StoreName", storeName ?? ""),
                new ReportParameter("PosLabel", posNo == 0 ? "All" : posNo.ToString(CultureInfo.InvariantCulture))
            });
            if (string.Equals(reportType, "receipt", StringComparison.OrdinalIgnoreCase))
            {
                // Render the EXISTING receipt RDLC as printable PNG pages.
                // Chrome does not reliably execute embedded PDF JavaScript inside a hidden iframe.
                var pages = new List<MemoryStream>();
                var deviceInfo = @"<DeviceInfo><OutputFormat>PNG</OutputFormat><DpiX>203</DpiX><DpiY>203</DpiY></DeviceInfo>";
                Warning[] warnings;
                report.Render("IMAGE", deviceInfo,
                    (name, extension, encoding, mimeType, willSeek) =>
                    {
                        var stream = new MemoryStream();
                        pages.Add(stream);
                        return stream;
                    }, out warnings);
                if (pages.Count == 0)
                    return new HttpStatusCodeResult(500, "Receipt report returned no printable pages.");
                var html = new System.Text.StringBuilder();
                html.Append(@"<!doctype html><html><head><meta charset='utf-8'><title>Day Closing Receipt</title>");
                html.Append(@"<style>@page{size:80mm 297mm;margin:0}html,body{margin:0;padding:0;background:white} .receipt-page{width:80mm;max-width:100%;display:block;margin:0 auto;page-break-after:always} .receipt-page:last-of-type{page-break-after:auto} .receipt-page img{display:block;width:100%;height:auto} .tools{padding:10px;text-align:center;font:14px Arial} @media print{.tools{display:none} .receipt-page{margin:0}}</style></head><body>");
                html.Append(@"<div class='tools'><button type='button' onclick='window.print()'>Print Receipt</button></div>");
                foreach (var page in pages)
                {
                    html.Append("<div class='receipt-page'><img alt='Day Closing Receipt' src='data:image/png;base64,");
                    html.Append(Convert.ToBase64String(page.ToArray()));
                    html.Append("'></div>");
                    page.Dispose();
                }
                html.Append(@"<script>(function(){function notify(status){try{parent.postMessage({source:'mvcDayClosingReceipt',status:status},location.origin)}catch(e){}} window.addEventListener('load',function(){notify('ready');setTimeout(function(){try{window.focus();window.print()}catch(e){notify('print-error')}},250)});window.addEventListener('afterprint',function(){notify('printed')});window.addEventListener('error',function(){notify('print-error')});})();</script></body></html>");
                Response.Cache.SetCacheability(HttpCacheability.NoCache);
                Response.Cache.SetNoStore();
                return Content(html.ToString(), "text/html", System.Text.Encoding.UTF8);
            }
            byte[] pdf = report.Render("PDF");
            Response.Cache.SetCacheability(HttpCacheability.NoCache);
            Response.Cache.SetNoStore();
            Response.AddHeader("Content-Disposition", "inline; filename=DayClosingA4.pdf");
            return File(pdf, "application/pdf");
        }
    }

    // One invoice header per payment. Never join header to item rows in payment aggregates.
    private const string DayClosingReceiptSql = @"
;WITH H AS (
 SELECT M.id,M.Ds_PosNo,M.Ds_InvoiceNo,
  CAST(ISNULL(M.Ds_Amount,0) AS decimal(18,3)) Amount,
  CAST(ISNULL(M.DiscAmt,0) AS decimal(18,3)) Discount,
  CAST(ISNULL(M.Ds_Cash,0) AS decimal(18,3)) Cash,
  CAST(ISNULL(M.Ds_Knet,0) AS decimal(18,3)) Knet,
  CAST(ISNULL(M.Ds_Link,0) AS decimal(18,3)) LinkAmt,
  CAST(ISNULL(M.Ds_Visa,0)+ISNULL(M.Ds_Master,0)+ISNULL(M.Ds_AmEx,0)+ISNULL(M.Ds_Coupon,0) AS decimal(18,3)) OtherRecorded,
  UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N'')))) PayMode,
  UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode2,N'')))) PayMode2
 FROM dbo.POS_DayMast M
 CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,M.Ds_Date,23),TRY_CONVERT(date,M.Ds_Date,105),TRY_CONVERT(date,M.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),M.Ds_DateNo),112)) BusinessDate) D
 WHERE LTRIM(RTRIM(M.Store_No))=@Store AND (@Pos=0 OR M.Ds_PosNo=@Pos)
 AND ISNULL(M.Ds_Cancel,0)=0 AND M.Ds_InvoiceNo IS NOT NULL AND D.BusinessDate=@Day
), P AS (
 SELECT *,CAST(Amount-Cash-Knet-LinkAmt-OtherRecorded AS decimal(18,3)) Residual FROM H
), A AS (
 SELECT
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN Amount ELSE 0 END),0) AS decimal(18,3)) TotalSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN Cash ELSE 0 END),0) AS decimal(18,3)) CashSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN Knet ELSE 0 END),0) AS decimal(18,3)) KnetSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN LinkAmt ELSE 0 END),0) AS decimal(18,3)) LinkSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 AND PayMode=N'WAMD' THEN Residual ELSE 0 END),0) AS decimal(18,3)) WamdSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN OtherRecorded+CASE WHEN PayMode=N'WAMD' THEN 0 ELSE Residual END ELSE 0 END),0) AS decimal(18,3)) OtherSales,
  CAST(ISNULL(SUM(CASE WHEN Amount>0 THEN Discount ELSE 0 END),0) AS decimal(18,3)) TotalDiscount,
  CAST(ISNULL(SUM(CASE WHEN Amount<0 THEN -Amount ELSE 0 END),0) AS decimal(18,3)) SalesReturn,
  CAST(ISNULL(SUM(Cash),0) AS decimal(18,3)) CashPayments,
  CAST(ISNULL(SUM(Knet),0) AS decimal(18,3)) KnetPayments,
  CAST(ISNULL(SUM(LinkAmt),0) AS decimal(18,3)) LinkPayments,
  CAST(ISNULL(SUM(CASE WHEN PayMode=N'WAMD' THEN Residual ELSE 0 END),0) AS decimal(18,3)) WamdPayments,
  CAST(ISNULL(SUM(OtherRecorded+CASE WHEN PayMode=N'WAMD' THEN 0 ELSE Residual END),0) AS decimal(18,3)) OtherPayments,
  CAST(ISNULL(SUM(Amount),0) AS decimal(18,3)) TotalPayments,
  COUNT(CASE WHEN Amount>0 THEN 1 END) TotalInvoices
 FROM P
), T AS (
 SELECT
  CAST(ISNULL(SUM(CASE WHEN H.Amount>0 AND ISNULL(D.Ds_Total,0)>=0 THEN ABS(ISNULL(D.Ds_Qty,0)) ELSE 0 END),0) AS decimal(18,3)) TotalSalesItems,
  CAST(ISNULL(SUM(CASE WHEN H.Amount<0 OR ISNULL(D.Ds_Total,0)<0 THEN ABS(ISNULL(D.Ds_Qty,0)) ELSE 0 END),0) AS decimal(18,3)) TotalReturnItems
 FROM H INNER JOIN dbo.POS_DayTran D ON D.Store_No=@Store AND D.Ds_PosNo=H.Ds_PosNo AND D.Ds_InvoiceNo=H.Ds_InvoiceNo
)
SELECT A.*,T.TotalSalesItems,T.TotalReturnItems FROM A CROSS JOIN T";
    // One detail row per saved invoice header. Items are aggregated separately to avoid duplicating payments.
    private const string DayClosingDetailsSql = @"
;WITH H AS (
 SELECT M.id, M.Ds_PosNo, M.Ds_InvoiceNo, ISNULL(M.Ds_Time,N'') InvoiceTime,
  ISNULL(M.Ds_Cashier,N'') Cashier,
  CAST(ISNULL(M.Ds_Amount,0) AS decimal(18,3)) Amount,
  CAST(ISNULL(M.DiscAmt,0) AS decimal(18,3)) Discount,
  CAST(ISNULL(M.Ds_Cash,0) AS decimal(18,3)) Cash,
  CAST(ISNULL(M.Ds_Knet,0) AS decimal(18,3)) Knet,
  CAST(ISNULL(M.Ds_Link,0) AS decimal(18,3)) LinkAmt,
  CAST(ISNULL(M.Ds_Visa,0)+ISNULL(M.Ds_Master,0)+ISNULL(M.Ds_AmEx,0)+ISNULL(M.Ds_Coupon,0) AS decimal(18,3)) OtherRecorded,
  UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N'')))) PayMode
 FROM dbo.POS_DayMast M
 CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,M.Ds_Date,23),TRY_CONVERT(date,M.Ds_Date,105),TRY_CONVERT(date,M.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),M.Ds_DateNo),112)) BusinessDate) X
 WHERE LTRIM(RTRIM(M.Store_No))=@Store AND (@Pos=0 OR M.Ds_PosNo=@Pos)
  AND ISNULL(M.Ds_Cancel,0)=0 AND M.Ds_InvoiceNo IS NOT NULL AND X.BusinessDate=@Day
), Q AS (
 SELECT D.Store_No,D.Ds_PosNo,D.Ds_InvoiceNo,
  CAST(SUM(CASE WHEN ISNULL(D.Ds_Total,0)>=0 AND ISNULL(D.Ds_RetFlag,0)=0 THEN ABS(ISNULL(D.Ds_Qty,0)) ELSE 0 END) AS decimal(18,3)) SoldQty,
  CAST(SUM(CASE WHEN ISNULL(D.Ds_Total,0)<0 OR ISNULL(D.Ds_RetFlag,0)<>0 THEN ABS(ISNULL(D.Ds_Qty,0)) ELSE 0 END) AS decimal(18,3)) ReturnQty
 FROM dbo.POS_DayTran D
 CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,D.Ds_Date,23),TRY_CONVERT(date,D.Ds_Date,105),TRY_CONVERT(date,D.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),D.Ds_DateNo),112)) BusinessDate) X
 WHERE LTRIM(RTRIM(D.Store_No))=@Store AND (@Pos=0 OR D.Ds_PosNo=@Pos) AND X.BusinessDate=@Day
 GROUP BY D.Store_No,D.Ds_PosNo,D.Ds_InvoiceNo
)
SELECT H.Ds_InvoiceNo InvoiceNo,H.InvoiceTime,H.Ds_PosNo PosNo,H.Cashier,
 CAST(CASE WHEN H.Amount>0 THEN H.Amount ELSE 0 END AS decimal(18,3)) SalesAmount,
 CAST(CASE WHEN H.Amount>0 THEN H.Discount ELSE 0 END AS decimal(18,3)) DiscountAmount,
 CAST(CASE WHEN H.Amount<0 THEN -H.Amount ELSE 0 END AS decimal(18,3)) ReturnAmount,
 H.Cash CashAmount,H.Knet KnetAmount,H.LinkAmt LinkAmount,
 CAST(CASE WHEN H.PayMode=N'WAMD' THEN H.Amount-H.Cash-H.Knet-H.LinkAmt-H.OtherRecorded ELSE 0 END AS decimal(18,3)) WamdAmount,
 CAST(H.OtherRecorded+CASE WHEN H.PayMode=N'WAMD' THEN 0 ELSE H.Amount-H.Cash-H.Knet-H.LinkAmt-H.OtherRecorded END AS decimal(18,3)) OtherAmount,
 CAST(CASE WHEN H.Amount>0 THEN ISNULL(Q.SoldQty,0) ELSE 0 END AS decimal(18,3)) SoldQty,
 CAST(CASE WHEN H.Amount<0 THEN ISNULL(Q.ReturnQty,0)+ISNULL(Q.SoldQty,0) ELSE ISNULL(Q.ReturnQty,0) END AS decimal(18,3)) ReturnQty,
 CASE WHEN H.Amount<0 THEN N'RETURN' ELSE N'SALE' END InvoiceType
FROM H LEFT JOIN Q ON LTRIM(RTRIM(Q.Store_No))=@Store AND Q.Ds_PosNo=H.Ds_PosNo AND Q.Ds_InvoiceNo=H.Ds_InvoiceNo
ORDER BY H.Ds_PosNo,H.Ds_InvoiceNo,H.id";

}
