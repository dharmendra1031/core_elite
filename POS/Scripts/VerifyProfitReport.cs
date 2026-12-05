using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Reflection;
using System.Xml;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using System.Security.Principal;
using System.Collections.Generic;
using POS.Models;
using Microsoft.Reporting.WebForms;

internal static class VerifyProfitReport
{
    static string root, connectionString, output, sql, searchSql;
    static int Main(string[] args)
    {
        try {
            root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..")); output=args[0]; Directory.CreateDirectory(output);
            var config=new XmlDocument(); config.Load(Path.Combine(root,"Web.config"));
            connectionString=config.SelectSingleNode("/configuration/connectionStrings/add[@name='POSReportDB']").Attributes["connectionString"].Value;
            var type=typeof(ReportController);
            sql=type.GetField("ProfitReportSql",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue().ToString();
            searchSql=type.GetField("PurchaseItemSearchSql",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue().ToString();
            AccessTests();
            SuccessfulGenerationTests();
            foreach(var branch in new[]{"1","2"}) {
                var data=Data(branch,"",false,false); foreach(DataRow row in data.Rows) { if(Convert.ToDecimal(row["GrossProfit"]) != Convert.ToDecimal(row["NetSales"])-Convert.ToDecimal(row["NetCost"])) throw new Exception("Profit calculation mismatch"); } Render(data,false,"Profit_Branch"+branch);
                if(data.Rows.Count>0) {
                    var barcode=data.Rows[0]["Barcode"].ToString(); var filtered=Data(branch,barcode,false,false);
                    foreach(DataRow row in filtered.Rows) if(row["Barcode"].ToString()!=barcode) throw new Exception("Item filter ignored");
                    if(filtered.Rows.Count==0) throw new Exception("Item filter lost data");
                }
                var search=Search(branch,"",false);
                if(search.Rows.Count>100) throw new Exception("Search limit ignored");
                if(search.Rows.Count>0) {
                    var barcode=search.Rows[0]["barcode"].ToString(); var exact=Search(branch,barcode,true);
                    if(exact.Rows.Count==0) throw new Exception("Exact barcode lookup failed");
                    foreach(DataRow row in exact.Rows) if(row["barcode"].ToString()!=barcode) throw new Exception("Exact lookup returned another item");
                }
                Console.WriteLine("Branch "+branch+" queries / item filter / item lookup: PASS");
            }
            Render(Data("1","",true,false),true,"Profit_Arabic");
            var empty=Data("1","",false,true); if(empty.Rows.Count!=0)throw new Exception("Empty date filter ignored"); Render(empty,false,"Profit_Empty");
            Console.WriteLine("PDF and PNG previews: "+output);return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    static DataTable Data(string branch,string barcode,bool arabic,bool empty)
    {
        using(var con=new SqlConnection(connectionString)) using(var cmd=new SqlCommand(sql,con)) using(var adapter=new SqlDataAdapter(cmd)) {
            cmd.Parameters.AddWithValue("@Store",branch);cmd.Parameters.AddWithValue("@Barcode",barcode);cmd.Parameters.AddWithValue("@Arabic",arabic);
            cmd.Parameters.AddWithValue("@From",new DateTime(empty?2020:2026,1,1));cmd.Parameters.AddWithValue("@Until",new DateTime(empty?2020:2027,1,empty?2:1));
            var data=new DataTable();adapter.Fill(data);return data;
        }
    }
    static DataTable Search(string branch,string barcode,bool exact)
    {
        using(var con=new SqlConnection(connectionString)) using(var cmd=new SqlCommand(searchSql,con)) using(var adapter=new SqlDataAdapter(cmd)) {
            cmd.Parameters.AddWithValue("@Store",branch);cmd.Parameters.AddWithValue("@Code",barcode);cmd.Parameters.AddWithValue("@Name","");cmd.Parameters.AddWithValue("@Exact",exact);cmd.Parameters.AddWithValue("@Arabic",false);
            var data=new DataTable();adapter.Fill(data);return data;
        }
    }
    static void Render(DataTable data,bool arabic,string name)
    {
        using(var report=new LocalReport()) {
            report.ReportPath=Path.Combine(root,"Reports/ProfitReport.rdlc");report.DataSources.Add(new ReportDataSource("ProfitData",data));
            report.SetParameters(new[]{new ReportParameter("Heading",arabic?"تقرير الأرباح":"Profit Report"),new ReportParameter("Branch",arabic?"1 — المخزن":"Branch verification"),new ReportParameter("Period","01-01-2026 — 31-12-2026"),new ReportParameter("Selection","All items - gross profit"),new ReportParameter("Arabic",arabic?"true":"false"),new ReportParameter("GeneratedBy","Verification")});
            var bytes=report.Render("PDF");if(bytes.Length<1000)throw new Exception("Invalid PDF");File.WriteAllBytes(Path.Combine(output,name+".pdf"),bytes);
            string mime,encoding,ext; string[] streams;Warning[] warnings;
            bytes=report.Render("IMAGE","<DeviceInfo><OutputFormat>PNG</OutputFormat><StartPage>1</StartPage><EndPage>1</EndPage><DpiX>120</DpiX><DpiY>120</DpiY></DeviceInfo>",out mime,out encoding,out ext,out streams,out warnings);
            File.WriteAllBytes(Path.Combine(output,name+".png"),bytes);Console.WriteLine(name+" PDF: PASS ("+data.Rows.Count+" item/package rows)");
        }
    }
    static void SuccessfulGenerationTests()
    {
        using (var controller = new ReportController()) {
            var context = new TestContext();
            controller.ControllerContext = new ControllerContext(context, new RouteData(), controller);
            context.Session["UserName"] = "Verification";
            context.Session["usertype"] = "Cashier";
            context.Session["StoreCode"] = "1";
            foreach (var language in new[] { "en", "arb" }) {
                controller.ModelState.Clear(); context.Session["lang"] = language;
                var result = controller.ProfitReport(new ProfitReportViewModel { StoreCode = "1" }, "01-09-2026", "04-10-2026") as FileContentResult;
                if (result == null || result.FileContents.Length < 1000) throw new Exception("Full controller report generation failed: " + language);
                File.WriteAllBytes(Path.Combine(output, "Controller_" + language + ".pdf"), result.FileContents);
            }
            Console.WriteLine("Full controller flow, company parameters and screenshot date range (English/Arabic): PASS");
        }
    }
    sealed class TestServer : HttpServerUtilityBase {
        public override string MapPath(string path) { return Path.Combine(root, path.TrimStart('~', '/').Replace('/', Path.DirectorySeparatorChar)); }
    }
    sealed class TestCache : HttpCachePolicyBase {
        public override void SetCacheability(HttpCacheability mode) { }
        public override void SetNoStore() { }
    }
    sealed class TestResponse : HttpResponseBase {
        readonly TestCache cache = new TestCache();
        public override HttpCachePolicyBase Cache { get { return cache; } }
        public override void AddHeader(string name, string value) { }
    }
    static void AccessTests()
    {
        using(var controller=new ReportController()) {
            var context=new TestContext();controller.ControllerContext=new ControllerContext(context,new RouteData(),controller);
            if(!(controller.ProfitReport() is RedirectToRouteResult)) throw new Exception("Anonymous report access allowed");
            var anonymous=(JsonResult)controller.SearchPurchaseReportItems("1","","",false);
            if((bool)anonymous.Data.GetType().GetProperty("success").GetValue(anonymous.Data,null))throw new Exception("Anonymous search allowed");
            context.Session["UserName"]="Verification";context.Session["usertype"]="Cashier";context.Session["StoreCode"]="1";
            var result=(ViewResult)controller.ProfitReport(new ProfitReportViewModel {StoreCode="2",IsAdmin=true},"31-02-2026","04-10-2026");
            var model=(ProfitReportViewModel)result.Model;
            if(model.StoreCode!="1"||model.IsAdmin||controller.ModelState.IsValid)throw new Exception("Branch/date validation failed");
            controller.ModelState.Clear();context.Session["usertype"]="Admin";
            result=(ViewResult)controller.ProfitReport(new ProfitReportViewModel {StoreCode="2"},"05-10-2026","04-10-2026");
            model=(ProfitReportViewModel)result.Model;
            if(!model.IsAdmin||model.StoreCode!="2"||controller.ModelState.IsValid)throw new Exception("Admin/date order validation failed");
            controller.ModelState.Clear();
            result=(ViewResult)controller.ProfitReport(new ProfitReportViewModel {StoreCode="1",Barcode="__NO_SUCH_ITEM__"},"01-01-2026","04-10-2026");
            if(controller.ModelState.IsValid)throw new Exception("Invalid item accepted");
            Console.WriteLine("Anonymous access / forged branch / admin selection / invalid dates and item: PASS");
        }
    }
    sealed class TestSession:HttpSessionStateBase {
        readonly Dictionary<string,object> values=new Dictionary<string,object>();
        public override object this[string key] { get{return values.ContainsKey(key)?values[key]:null;} set{values[key]=value;} }
    }
    sealed class TestContext:HttpContextBase {
        readonly TestSession session=new TestSession();
        public override HttpServerUtilityBase Server { get { return new TestServer(); } }
        public override HttpResponseBase Response { get { return new TestResponse(); } }
        public override HttpSessionStateBase Session{get{return session;}}
        public override IPrincipal User{get{return new GenericPrincipal(new GenericIdentity("Verification"),new string[0]);}}
    }
}
