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

internal static class VerifyItemSellingReports
{
    static string root, output, connectionString, sql;
    static int Main(string[] args)
    {
        try {
            root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
            output=args[0]; Directory.CreateDirectory(output);
            var config=new XmlDocument(); config.Load(Path.Combine(root,"Web.config"));
            connectionString=config.SelectSingleNode("/configuration/connectionStrings/add[@name='POSReportDB']").Attributes["connectionString"].Value;
            sql=Assembly.LoadFrom(Path.Combine(root,"bin/POS.dll")).GetType("ReportController").GetField("ItemSellingSql",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue().ToString();
            VerifyBranchAccess();
            foreach(var branch in new[]{"1","2"}) foreach(var slow in new[]{false,true}) {
                var data=Data(branch,slow,true,false,50,false);
                decimal previous=slow?decimal.MinValue:decimal.MaxValue;
                foreach(DataRow row in data.Rows) {
                    var qty=(decimal)row["NetQty"];
                    if(qty!=(decimal)row["SoldQty"]-(decimal)row["ReturnQty"]) throw new Exception("Net quantity mismatch");
                    if((slow&&qty<previous)||(!slow&&(qty>previous||qty<=0))) throw new Exception("Ranking mismatch");
                    previous=qty;
                }
                if(data.Rows.Count>50) throw new Exception("Limit ignored");
                Render(data,slow,false,(slow?"Slow":"Top")+"_Branch"+branch);
            }
            Render(Data("1",true,true,true,500,false),true,true,"Slow_Arabic_Multipage");
            Render(Data("1",false,true,true,500,false),false,true,"Top_Arabic");
            var empty=Data("1",false,false,false,50,true);
            if(empty.Rows.Count!=0) throw new Exception("Empty period mismatch");
            Render(empty,false,false,"Top_Empty");
            var unsold=Data("1",true,true,false,50,true);
            if(unsold.Rows.Count==0||unsold.Select("NetQty <> 0").Length>0) throw new Exception("Unsold mismatch");
            if(Data("1",true,false,false,50,true).Rows.Count!=0) throw new Exception("Unsold toggle ignored");
            Console.WriteLine("Empty period / unsold toggle: PASS");
            Console.WriteLine("PDF and PNG previews: "+output); return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    static void VerifyBranchAccess()
    {
        using(var controller=new ReportController()) {
            var context=new TestContext();
            controller.ControllerContext=new ControllerContext(context,new RouteData(),controller);
            if(!(controller.ItemSellingReport() is RedirectToRouteResult)) throw new Exception("Anonymous access allowed");
            context.Session["UserName"]="Verification";context.Session["usertype"]="Cashier";
            context.Session["StoreCode"]="1";
            var forged=new ItemSellingReportViewModel {StoreCode="2",IsAdmin=true,ReportType="invalid",ItemLimit=0};
            var result=(ViewResult)controller.ItemSellingReport(forged);
            var model=(ItemSellingReportViewModel)result.Model;
            if(model.StoreCode!="1"||model.IsAdmin||model.Stores.Count!=1||model.Stores[0].Value!="1") throw new Exception("Branch restriction failed");
            if(controller.ModelState.IsValid) throw new Exception("Invalid report type / limit accepted");
            context.Session["usertype"]="Admin";
            controller.ModelState.Clear();
            model=(ItemSellingReportViewModel)((ViewResult)controller.ItemSellingReport(new ItemSellingReportViewModel {StoreCode="2",ReportType="invalid"})).Model;
            if(!model.IsAdmin||model.StoreCode!="2"||model.Stores.Count<2) throw new Exception("Admin branch selection failed");
            controller.ModelState.Clear();
            controller.ItemSellingReport(new ItemSellingReportViewModel {StoreCode="2",DateFrom=new DateTime(2026,10,3),DateTo=new DateTime(2026,10,2)});
            if(controller.ModelState.IsValid) throw new Exception("Invalid date range accepted");
            Console.WriteLine("Anonymous redirect / forged branch / admin selection / invalid filters: PASS");
        }
    }
    sealed class TestSession:HttpSessionStateBase {
        readonly Dictionary<string,object> values=new Dictionary<string,object>();
        public override object this[string key] {get {return values.ContainsKey(key)?values[key]:null;} set {values[key]=value;}}
    }
    sealed class TestContext:HttpContextBase {
        readonly TestSession session=new TestSession();
        public override HttpSessionStateBase Session {get {return session;}}
        public override IPrincipal User {get {return new GenericPrincipal(new GenericIdentity("Verification"),new string[0]);}}
    }
    static DataTable Data(string branch,bool slow,bool unsold,bool arabic,int limit,bool empty)
    {
        using(var connection=new SqlConnection(connectionString)) using(var cmd=new SqlCommand(sql,connection)) using(var adapter=new SqlDataAdapter(cmd)) {
            cmd.Parameters.AddWithValue("@StoreCode",branch);cmd.Parameters.AddWithValue("@Slow",slow);
            cmd.Parameters.AddWithValue("@IncludeUnsold",unsold);cmd.Parameters.AddWithValue("@Arabic",arabic);cmd.Parameters.AddWithValue("@Limit",limit);
            cmd.Parameters.AddWithValue("@From",new DateTime(empty?2020:2026,1,1));cmd.Parameters.AddWithValue("@Until",new DateTime(empty?2020:2027,1,empty?2:1));
            var data=new DataTable();adapter.Fill(data);return data;
        }
    }
    static void Render(DataTable data,bool slow,bool arabic,string name)
    {
        using(var report=new LocalReport()) {
            report.ReportPath=Path.Combine(root,"Reports",slow?"SlowSellingItems.rdlc":"TopSellingItems.rdlc");
            report.DataSources.Add(new ReportDataSource("ItemSellingData",data));
            report.SetParameters(new[]{new ReportParameter("Heading",arabic?(slow?"الأصناف بطيئة البيع":"الأصناف الأكثر مبيعاً"):(slow?"Slow Selling Items":"Top Selling Items")),
                new ReportParameter("Branch",arabic?"1 — المخزن":"1 — Branch verification"),new ReportParameter("Period","01-01-2026 — 31-12-2026"),
                new ReportParameter("Selection","First 50 items · net quantity ranking"),new ReportParameter("Arabic",arabic?"true":"false"),new ReportParameter("GeneratedBy","Verification")});
            var pdf=report.Render("PDF");if(pdf.Length<1000)throw new Exception("PDF too small");File.WriteAllBytes(Path.Combine(output,name+".pdf"),pdf);
            if(name=="Top_Branch1"||name=="Slow_Arabic_Multipage"||name=="Top_Empty") {
                string mime,encoding,extension;string[] streams;Warning[] warnings;
                var png=report.Render("IMAGE","<DeviceInfo><OutputFormat>PNG</OutputFormat><StartPage>1</StartPage><EndPage>1</EndPage><DpiX>120</DpiX><DpiY>120</DpiY></DeviceInfo>",out mime,out encoding,out extension,out streams,out warnings);
                File.WriteAllBytes(Path.Combine(output,name+".png"),png);
            }
            Console.WriteLine(name+": PDF PASS ("+data.Rows.Count+" items, "+pdf.Length+" bytes)");
        }
    }
}
