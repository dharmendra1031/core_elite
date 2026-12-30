using Microsoft.Reporting.WebForms;
using POS.Services;
using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Web;
using System.Web.Mvc;

public partial class ReportController
{
    [HttpGet]
    public ActionResult PrintAllItemsList()
    {
        if (Session["UserName"] == null)
            return RedirectToAction("Index", "Home");

        if (!ModuleAccess.Has(HttpContext, PosModule.Reports))
            return new HttpStatusCodeResult(403);

        Response.Cache.SetCacheability(HttpCacheability.NoCache);
        Response.Cache.SetNoStore();

        try
        {
            string loginStore = Convert.ToString(
                Session["StoreCode"] ?? Session["Storeno"]).Trim();
            if (string.IsNullOrWhiteSpace(loginStore) || loginStore.Length > 64)
                return InventoryReportError(InventoryReportText(
                    "Login store is missing. Please login again.",
                    "المتجر غير محدد. يرجى تسجيل الدخول مجدداً."));

            string storeCode, storeName, error;
            if (!TryResolveInventoryReportStore(loginStore, out storeCode,
                out storeName, out error))
                return InventoryReportError(error);

            var data = new DataTable();
            using (var connection = new SqlConnection(strcon))
            using (var adapter = new SqlDataAdapter(@"
                SELECT CAST(ROW_NUMBER() OVER (ORDER BY I.Product_No, P.BarCode, P.UnitID, I.id, P.Id) AS int) AS Sno,
                       LTRIM(RTRIM(I.Product_No)) AS ItemCode,
                       LTRIM(RTRIM(P.BarCode)) AS Barcode,
                       ISNULL(I.Product_NameEng, N'') AS NameEn,
                       ISNULL(I.Product_NameArb, N'') AS NameAr,
                       COALESCE(SP.CostAvg, P.CostAvg) AS CostPrice,
                       COALESCE(SP.SalePriceOverride, SP.SaleLast, P.SaleLast) AS SalePrice
                FROM dbo.POS_ItemPacking P
                INNER JOIN dbo.POS_ITEM I ON I.Product_No = P.Product_No
                " + StorePackingSql.Join + @"
                WHERE NULLIF(LTRIM(RTRIM(P.BarCode)), N'') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(I.Product_No)), N'') IS NOT NULL
                  AND " + StorePackingSql.Available + @"
                ORDER BY I.Product_No, P.BarCode, P.UnitID, I.id, P.Id;", connection))
            {
                adapter.SelectCommand.Parameters.Add(StorePackingSql.StoreParameter(storeCode));
                adapter.SelectCommand.CommandTimeout = 90;
                adapter.Fill(data);
            }

            var company = GetItemPurchaseCompany(storeCode);
            using (var report = new LocalReport())
            {
                report.ReportPath = Server.MapPath("~/Reports/PrintAllItemsList.rdlc");
                report.DataSources.Add(new ReportDataSource("AllItemsData", data));
                report.SetParameters(new[]
                {
                    new ReportParameter("CompanyName", company[0]),
                    new ReportParameter("CompanyAddress", company[1]),
                    new ReportParameter("CompanyLogo", company[2]),
                    new ReportParameter("CompanyLogoMime", company[3]),
                    new ReportParameter("Heading", InventoryReportText(
                        "Print all Items List", "قائمة جميع الأصناف")),
                    new ReportParameter("Branch", storeCode + " — " + storeName),
                    new ReportParameter("Period", DateTime.Now.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)),
                    new ReportParameter("Selection", data.Rows.Count.ToString(CultureInfo.InvariantCulture)),
                    new ReportParameter("Arabic", IsInventoryReportArabic() ? "true" : "false"),
                    new ReportParameter("GeneratedBy", Convert.ToString(Session["UserName"]))
                });
                ProfessionalReportHeader.Apply(report, Session);

                var pdf = report.Render("PDF");
                Response.AddHeader("Content-Disposition", "inline; filename=PrintAllItemsList.pdf");
                return File(pdf, "application/pdf");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Print all Items List: {0}", ex);
            return InventoryReportError(InventoryReportText(
                "The items list could not be generated. Please retry or contact your administrator.",
                "تعذر إنشاء قائمة الأصناف. يرجى المحاولة مجدداً أو الاتصال بالمسؤول."));
        }
    }
}
