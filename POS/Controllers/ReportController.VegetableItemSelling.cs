using Microsoft.Reporting.WebForms;
using POS.Services;
using POS.Models;
using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Web;
using System.Web.Mvc;

public partial class ReportController
{
    [HttpGet]
    public ActionResult VegetableItemSellingReport()
    {
        if (Session["UserName"] == null) return RedirectToAction("Index", "Home");
        var model = new ItemSellingReportViewModel();
        try
        {
            model.StoreCode = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            PrepareItemSellingFilters(model);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Vegetable report filters: {0}", ex);
            ModelState.AddModelError("", InventoryReportText("Stores could not be loaded.", "تعذر تحميل المتاجر."));
        }
        return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public ActionResult VegetableItemSellingReport(string storeCode, string dateFrom, string dateTo,
        int? posNo, int? invoiceNo, string barcode)
    {
        if (Session["UserName"] == null) return RedirectToAction("Index", "Home");
        if (!ModuleAccess.Has(HttpContext, PosModule.Reports)) return new HttpStatusCodeResult(403);
        DateTime from, to;
        if (!ModelState.IsValid || !TryParseInventoryReportDate(dateFrom, out from) ||
            !TryParseInventoryReportDate(dateTo, out to) || from > to || to.Year > 9998 ||
            (posNo.HasValue && posNo.Value <= 0) || (invoiceNo.HasValue && invoiceNo.Value <= 0))
            return InventoryReportError(InventoryReportText("Enter valid filters and date range.", "أدخل نطاق تاريخ ومرشحات صحيحة."));
        barcode = (barcode ?? "").Trim();
        if (barcode.Length > 20) return new HttpStatusCodeResult(400);
        try
        {
            string branch, branchName, error;
            if (!TryResolveInventoryReportStore(storeCode, out branch, out branchName, out error))
                return InventoryReportError(error);

            var data = new DataTable();
            using (var connection = new SqlConnection(strcon))
            using (var command = new SqlCommand(VegetableItemSellingSql, connection))
            using (var adapter = new SqlDataAdapter(command))
            {
                command.Parameters.Add("@Store", SqlDbType.NVarChar, 20).Value = branch;
                command.Parameters.Add("@From", SqlDbType.Date).Value = from.Date;
                command.Parameters.Add("@Until", SqlDbType.Date).Value = to.Date.AddDays(1);
                command.Parameters.Add("@Pos", SqlDbType.Int).Value = (object)posNo ?? DBNull.Value;
                command.Parameters.Add("@Invoice", SqlDbType.Int).Value = (object)invoiceNo ?? DBNull.Value;
                command.Parameters.Add("@Barcode", SqlDbType.NVarChar, 20).Value = barcode;
                command.CommandTimeout = 120;
                adapter.Fill(data);
            }
            var company = GetItemPurchaseCompany(branch);
            using (var report = new LocalReport())
            {
                report.ReportPath = Server.MapPath("~/Reports/VegetableItemSellingReport.rdlc");
                report.DataSources.Add(new ReportDataSource("VegetableSalesData", data));
                report.SetParameters(new[]
                {
                    new ReportParameter("CompanyName", company[0]),
                    new ReportParameter("CompanyAddress", company[1]),
                    new ReportParameter("CompanyLogo", company[2]),
                    new ReportParameter("CompanyLogoMime", company[3]),
                    new ReportParameter("Heading", InventoryReportText("Vegetable item selling report", "تقرير مبيعات أصناف الميزان")),
                    new ReportParameter("Branch", branch + " — " + branchName),
                    new ReportParameter("Period", from.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) + " — " + to.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)),
                    new ReportParameter("Selection", data.Rows.Count.ToString(CultureInfo.InvariantCulture)),
                    new ReportParameter("Arabic", IsInventoryReportArabic() ? "true" : "false"),
                    new ReportParameter("GeneratedBy", Convert.ToString(Session["UserName"]))
                });
                ProfessionalReportHeader.Apply(report, Session);
                var pdf = report.Render("PDF");
                Response.Cache.SetCacheability(HttpCacheability.NoCache);
                Response.Cache.SetNoStore();
                Response.AddHeader("Content-Disposition", "inline; filename=VegetableItemSellingReport.pdf");
                return File(pdf, "application/pdf");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Vegetable item selling report: {0}", ex);
            return InventoryReportError(InventoryReportText("The report could not be generated. Please retry.", "تعذر إنشاء التقرير. يرجى المحاولة مجدداً."));
        }
    }

    // Scale labels are decoded to their short numeric item barcode before saving.
    // This identifies scale-compatible items, not proof of a historical scan event.
    internal const string VegetableItemSellingSql = @"
SELECT CAST(ROW_NUMBER() OVER (ORDER BY D.BusinessDate,T.Ds_PosNo,T.Ds_InvoiceNo,T.Sno,T.id) AS int) Sno,
       T.Ds_InvoiceNo AS InvoiceNo, CONVERT(varchar(10),D.BusinessDate,105) SaleDate,
       CAST(T.Ds_PosNo AS int) PosNo, LTRIM(RTRIM(T.Ds_ProdID)) ItemCode,
       B.Barcode, ISNULL(T.Ds_PnameEng,N'') NameEn, ISNULL(T.Ds_PName,N'') NameAr,
       CAST(T.Ds_Qty AS decimal(18,3)) Qty, T.Ds_Rate Rate, T.Ds_Total Amount
FROM dbo.POS_DayTran T
CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,T.Ds_Date,23),TRY_CONVERT(date,T.Ds_Date,105),
    TRY_CONVERT(date,T.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),T.Ds_DateNo),112)) BusinessDate) D
CROSS APPLY (SELECT LTRIM(RTRIM(T.Ds_BarCode)) Barcode) B
WHERE LTRIM(RTRIM(T.Store_No))=@Store
  AND D.BusinessDate>=@From AND D.BusinessDate<@Until
  AND (@Pos IS NULL OR T.Ds_PosNo=@Pos)
  AND (@Invoice IS NULL OR T.Ds_InvoiceNo=@Invoice)
  AND (@Barcode=N'' OR B.Barcode=@Barcode)
  AND NULLIF(LTRIM(RTRIM(T.Ds_ProdID)),N'') IS NOT NULL AND LTRIM(RTRIM(T.Ds_ProdID))<>N'0'
  AND T.Ds_Qty>0 AND T.Ds_Rate>=0 AND T.Ds_Total>=0 AND ISNULL(T.Ds_RetFlag,0)=0
  AND B.Barcode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%'
  AND EXISTS (SELECT 1 FROM dbo.POS_AppSetup A
      WHERE LTRIM(RTRIM(A.store_code))=@Store AND A.PosNo=T.Ds_PosNo
        AND A.Prefix BETWEEN 0 AND 99 AND A.BARCODE_TYPE_CODE IN (4,5)
        AND LEN(B.Barcode)=A.BARCODE_TYPE_CODE)
  AND EXISTS (SELECT 1 FROM dbo.POS_DayMast H
      WHERE H.Store_No=T.Store_No AND H.Ds_PosNo=T.Ds_PosNo
        AND H.Ds_InvoiceNo=T.Ds_InvoiceNo AND ISNULL(H.Ds_Cancel,0)=0
        AND COALESCE(TRY_CONVERT(date,H.Ds_Date,23),TRY_CONVERT(date,H.Ds_Date,105),
          TRY_CONVERT(date,H.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),H.Ds_DateNo),112))=D.BusinessDate)
ORDER BY D.BusinessDate,T.Ds_PosNo,T.Ds_InvoiceNo,T.Sno,T.id;";
}
