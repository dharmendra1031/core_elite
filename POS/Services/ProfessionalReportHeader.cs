using System;using System.Data;using System.Linq;using System.Web;using Microsoft.Reporting.WebForms;
namespace POS.Services {
 public static class ProfessionalReportHeader {
  public static void Apply(LocalReport report,HttpSessionStateBase session){
   var parameters=report.GetParameters();if(!parameters.Any(x=>x.Name=="HeaderCompanyEnglish"))return;
   string store=Convert.ToString(session["StoreCode"]??session["Storeno"]);int pos;int.TryParse(Convert.ToString(session["Posno"]),out pos);
   foreach(var key in new[]{"StoreCode","StoreNo"}){var p=parameters.FirstOrDefault(x=>x.Name==key);if(p!=null&&p.Values.Count>0&&!string.IsNullOrWhiteSpace(p.Values[0]))store=p.Values[0].Trim();}
   foreach(ReportDataSource source in report.DataSources){var table=source.Value as DataTable;if(table==null||table.Rows.Count==0)continue;
    foreach(var key in new[]{"Store_No","Store_Code"})if(table.Columns.Contains(key)&&table.Rows[0][key]!=DBNull.Value){store=Convert.ToString(table.Rows[0][key]).Trim();break;}
    if(table.Columns.Contains("Ds_PosNo")){int candidate;if(int.TryParse(Convert.ToString(table.Rows[0]["Ds_PosNo"]),out candidate)&&candidate>0)pos=candidate;}
   }
   var branch=parameters.FirstOrDefault(x=>x.Name=="Branch");if(branch!=null&&branch.Values.Count>0){var text=branch.Values[0]??"";int delimiter=text.IndexOf(" — ",StringComparison.Ordinal);if(delimiter>0)store=text.Substring(0,delimiter).Trim();}
   var brand=CompanyBranding.Load(store,pos,false);
   report.SetParameters(new[]{new ReportParameter("HeaderCompanyEnglish",brand.NameEnglish),new ReportParameter("HeaderCompanyArabic",brand.NameArabic),new ReportParameter("HeaderAddressEnglish",brand.AddressEnglish),new ReportParameter("HeaderAddressArabic",brand.AddressArabic),new ReportParameter("HeaderPhone",brand.Phone)});
  }
 }
}
