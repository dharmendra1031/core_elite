using Microsoft.Reporting.WebForms;using POS.Models;using System;using System.Data;using System.Data.SqlClient;using System.Globalization;using System.Linq;using System.Web;using System.Web.Mvc;
public partial class ReportController {
 [HttpGet] public ActionResult PaymentWiseReport(){
  if(Session["UserName"]==null)return RedirectToAction("Index","Home");
  var model=new PaymentWiseReportViewModel();try{PreparePaymentWiseFilters(model);}catch(Exception ex){System.Diagnostics.Trace.TraceError("Payment filters: {0}",ex);ModelState.AddModelError("",InventoryReportText("Branches could not be loaded.","تعذر تحميل الفروع."));}return View(model);
 }
 [HttpPost,ValidateAntiForgeryToken]
 public ActionResult PaymentWiseReport([Bind(Exclude="DateFrom,DateTo")] PaymentWiseReportViewModel model,
 [Bind(Prefix="DateFrom")] string dateFromText=null,[Bind(Prefix="DateTo")] string dateToText=null){
  if(Session["UserName"]==null)return RedirectToAction("Index","Home");
  DateTime start,end;
  if(!TryParseInventoryReportDate(dateFromText,out start))ModelState.AddModelError("DateFrom",InventoryReportText("Enter a valid date (dd-MM-yyyy).","أدخل تاريخاً صحيحاً بصيغة dd-MM-yyyy."));else model.DateFrom=start.Date;
  if(!TryParseInventoryReportDate(dateToText,out end))ModelState.AddModelError("DateTo",InventoryReportText("Enter a valid date (dd-MM-yyyy).","أدخل تاريخاً صحيحاً بصيغة dd-MM-yyyy."));else model.DateTo=end.Date;
  if(model.DateFrom.Year<1753||model.DateTo.Year>9998||model.DateTo<model.DateFrom||model.DateTo>DateTime.Today)ModelState.AddModelError("DateTo",InventoryReportText("Select a valid date range up to today.","اختر فترة صحيحة حتى تاريخ اليوم."));
  if(model.PosNo<0||model.PosNo>32767)ModelState.AddModelError("PosNo",InventoryReportText("Select a valid POS (0 = all).","اختر نقطة بيع صحيحة (0 = الكل)."));
  if(model.ReportType!="summary"&&model.ReportType!="detail")ModelState.AddModelError("ReportType",InventoryReportText("Select Summary or Detail.","اختر ملخصاً أو تفصيلياً."));
  model.PaymentMode=(model.PaymentMode??"").Trim().ToUpperInvariant();
  if(!new[]{"","CASH","KNET","SPLIT","LINK"}.Contains(model.PaymentMode))ModelState.AddModelError("PaymentMode",InventoryReportText("Select a valid payment mode.","اختر طريقة دفع صحيحة."));
  try{
   PreparePaymentWiseFilters(model);string store,name,error;
   if(!TryResolveInventoryReportStore(model.StoreCode,out store,out name,out error))ModelState.AddModelError("StoreCode",error);
   if(!ModelState.IsValid)return View(model);
   var data=new DataTable();
   using(var con=new SqlConnection(strcon))using(var cmd=new SqlCommand(PaymentWiseSql+(model.ReportType=="summary"?SummarySelection:DetailSelection),con))using(var adapter=new SqlDataAdapter(cmd)){
    cmd.CommandTimeout=120;cmd.Parameters.Add("@Store",SqlDbType.NVarChar,20).Value=store;
    cmd.Parameters.Add("@From",SqlDbType.Date).Value=model.DateFrom;cmd.Parameters.Add("@Until",SqlDbType.Date).Value=model.DateTo.AddDays(1);
    cmd.Parameters.Add("@Pos",SqlDbType.Int).Value=model.PosNo;cmd.Parameters.Add("@Mode",SqlDbType.NVarChar,20).Value=model.PaymentMode;adapter.Fill(data);
   }
   using(var report=new LocalReport()){
    bool summary=model.ReportType=="summary";report.ReportPath=Server.MapPath(summary?"~/Reports/PaymentWiseSummary.rdlc":"~/Reports/PaymentWiseDetail.rdlc");
    report.DataSources.Add(new ReportDataSource("PaymentWiseData",data));
    var company = GetItemPurchaseCompany(store);
                report.SetParameters(new[]{new ReportParameter("CompanyName",company[0]),
                    new ReportParameter("CompanyLogo",company[2]),
                    new ReportParameter("CompanyLogoMime",company[3]),
                    new ReportParameter("CompanyAddress",company[1]),
                    new ReportParameter("Heading",InventoryReportText(summary?"Payment Wise Report - Summary":"Payment Wise Report - Detail",summary?"تقرير طرق الدفع - ملخص":"تقرير طرق الدفع - تفصيلي")),
    new ReportParameter("Branch",store+" — "+name),new ReportParameter("Period",model.DateFrom.ToString("dd-MM-yyyy",CultureInfo.InvariantCulture)+" — "+model.DateTo.ToString("dd-MM-yyyy",CultureInfo.InvariantCulture)),
    new ReportParameter("Selection",InventoryReportText("POS: ","نقطة البيع: ")+(model.PosNo==0?InventoryReportText("All","الكل"):model.PosNo.ToString())+" | "+InventoryReportText("Payment: ","الدفع: ")+PaymentReportMode(model.PaymentMode)),
    new ReportParameter("Arabic",IsInventoryReportArabic()?"true":"false"),new ReportParameter("GeneratedBy",Convert.ToString(Session["UserName"]))});
    POS.Services.ProfessionalReportHeader.Apply(report,Session);var pdf=report.Render("PDF");Response.Cache.SetCacheability(HttpCacheability.NoCache);Response.Cache.SetNoStore();Response.AddHeader("Content-Disposition","inline; filename=PaymentWise"+(summary?"Summary":"Detail")+".pdf");return File(pdf,"application/pdf");
   }
  }catch(Exception ex){System.Diagnostics.Trace.TraceError("Payment report: {0}",ex);ModelState.AddModelError("",InventoryReportText("Payment report could not be generated. Check database/report deployment.","تعذر إنشاء تقرير الدفع. تحقق من قاعدة البيانات وملفات التقرير."));return View(model);}
 }
    private string PaymentReportMode(string mode){
        switch(mode){case "CASH":return InventoryReportText("Cash","نقدي");case "KNET":return InventoryReportText("Knet","كي نت");case "SPLIT":return InventoryReportText("Split","دفع مختلط");case "LINK":return InventoryReportText("LINK","رابط");case "":return InventoryReportText("All","الكل");default:return mode;}
    }
    private void PreparePaymentWiseFilters(PaymentWiseReportViewModel model)
    {
        ViewBag.lang = GetSessionValue();
        model.IsAdmin = IsInventoryReportAdmin();
        if (!model.IsAdmin)
        {
            model.StoreCode = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            // Remove the submitted value so MVC cannot redisplay a forged branch selection.
            ModelState.Remove("StoreCode");
        }
        using (var connection = new SqlConnection(strcon))
        using (var command = new SqlCommand(@"SELECT Store_Code, Store_Name FROM dbo.POS_Stores_definition
            WHERE @Admin = 1 OR LTRIM(RTRIM(Store_Code)) = @Store ORDER BY Store_Name", connection))
        {
            command.Parameters.Add("@Admin", SqlDbType.Bit).Value = model.IsAdmin;
            command.Parameters.Add("@Store", SqlDbType.NVarChar, 20).Value = model.StoreCode ?? "";
            connection.Open();
            using (var reader = command.ExecuteReader())
            {
                model.Stores.Clear();
                while (reader.Read()) model.Stores.Add(new SelectListItem
                {
                    Value = Convert.ToString(reader[0]).Trim(),
                    Text = Convert.ToString(reader[0]).Trim() + " — " + Convert.ToString(reader[1])
                });
            }
        }
    }


 // Applied cash already excludes change. Read header only to avoid multiplying payments by item count.
 internal const string PaymentWiseSql=@";WITH Payments AS(
 SELECT M.id,M.Ds_InvoiceNo InvoiceNo,M.Ds_PosNo PosNo,ISNULL(M.Ds_Cashier,N'') Cashier,D.BusinessDate,
 CAST(ISNULL(M.Ds_Cash,0) AS decimal(18,3)) Cash,
 CAST(ISNULL(M.Ds_Knet,0) AS decimal(18,3)) Knet,CAST(ISNULL(M.Ds_Link,0) AS decimal(18,3)) Link,
 CAST(ISNULL(M.Ds_Visa,0)+ISNULL(M.Ds_Master,0)+ISNULL(M.Ds_AmEx,0)+ISNULL(M.Ds_Coupon,0) AS decimal(18,3)) Other,
 CAST(ISNULL(M.Ds_Amount,0) AS decimal(18,3)) Total,
 CASE WHEN UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N''))))=N'LINK' OR ISNULL(M.Ds_Link,0)<>0 THEN N'LINK'
 WHEN UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N''))))=N'SPLIT' OR (ISNULL(M.Ds_Cash,0)<>0 AND ISNULL(M.Ds_Knet,0)<>0) THEN N'SPLIT'
 WHEN UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N'')))) IN(N'CARD',N'KNET') OR ISNULL(M.Ds_Knet,0)<>0 THEN N'KNET'
 WHEN UPPER(LTRIM(RTRIM(ISNULL(M.Ds_PayMode,N''))))=N'CASH' OR ISNULL(M.Ds_Cash,0)<>0 THEN N'CASH'
 ELSE COALESCE(NULLIF(UPPER(LTRIM(RTRIM(M.Ds_PayMode))),N''),N'OTHER') END PaymentMode
 FROM dbo.POS_DayMast M CROSS APPLY(SELECT COALESCE(TRY_CONVERT(date,M.Ds_Date,23),TRY_CONVERT(date,M.Ds_Date,105),TRY_CONVERT(date,M.Ds_Date,103),TRY_CONVERT(date,CONVERT(varchar(8),M.Ds_DateNo),112)) BusinessDate) D
 WHERE LTRIM(RTRIM(M.Store_No))=@Store AND (@Pos=0 OR M.Ds_PosNo=@Pos) AND ISNULL(M.Ds_Cancel,0)=0 AND M.Ds_InvoiceNo IS NOT NULL
 AND D.BusinessDate>=@From AND D.BusinessDate<@Until
 ),Filtered AS(SELECT *,Total-Cash-Knet-Link-Other Difference FROM Payments WHERE @Mode=N'' OR PaymentMode=@Mode) ";
 internal const string SummarySelection=@"SELECT PaymentMode,COUNT(*) InvoiceCount,SUM(Cash) Cash,SUM(Knet) Knet,SUM(Link) Link,SUM(Other) Other,SUM(Total) Total,SUM(Difference) Difference FROM Filtered GROUP BY PaymentMode ORDER BY CASE PaymentMode WHEN N'CASH' THEN 1 WHEN N'KNET' THEN 2 WHEN N'SPLIT' THEN 3 WHEN N'LINK' THEN 4 ELSE 5 END,PaymentMode";
 internal const string DetailSelection=@"SELECT CONVERT(varchar(10),BusinessDate,105) InvoiceDate,InvoiceNo,PosNo,Cashier,PaymentMode,Cash,Knet,Link,Other,Total,Difference FROM Filtered ORDER BY BusinessDate,PosNo,InvoiceNo,id";
}
