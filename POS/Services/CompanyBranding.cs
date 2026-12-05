using System;using System.Configuration;using System.Data;using System.Data.SqlClient;using System.Web;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.RegularExpressions;
namespace POS.Services {
 public sealed class CompanyBranding {
  public string NameEnglish {get;set;}="";public string NameArabic {get;set;}="";public string AddressEnglish {get;set;}="";public string AddressArabic {get;set;}="";public string Phone {get;set;}="";
  public string Name {get;set;}="";public string Address {get;set;}="";public string LogoDataUri {get;set;}="";
  public int LogoCompanyId {get;private set;}
  public string LogoVersion {get;private set;}
  public static CompanyBranding Load(string store,int pos,bool arabic,string connection=null){
   return Load(store,pos,arabic,connection,true);
  }
  private static CompanyBranding Load(string store,int pos,bool arabic,string connection,bool includeImage){
   var result=new CompanyBranding();
   using(var con=new SqlConnection(connection??ConfigurationManager.ConnectionStrings["POSReportDB"].ConnectionString))
   using(var cmd=new SqlCommand(@"SELECT TOP(1) id,CompanyName,CompanyNameArb,Address1,AddressArb1,Phone,"+
    (includeImage ? "Image1" : "CASE WHEN DATALENGTH(Image1)>4 THEN CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),Image1)),2) END AS LogoVersion")+@" FROM dbo.POS_AppCompany
    WHERE (@Store=N'' OR LTRIM(RTRIM(Store_Code))=@Store)
    ORDER BY CASE WHEN PosNo=@Pos THEN 0 ELSE 1 END,Store_Code,PosNo,id",con)){
    cmd.Parameters.Add("@Store",SqlDbType.NVarChar,50).Value=(store??"").Trim();cmd.Parameters.Add("@Pos",SqlDbType.Int).Value=pos;
    con.Open();using(var reader=cmd.ExecuteReader()){if(reader.Read()){
     string en=Convert.ToString(reader["CompanyName"]),ar=Convert.ToString(reader["CompanyNameArb"]);
     result.NameEnglish=en;result.NameArabic=ar;result.Phone=Convert.ToString(reader["Phone"]);
     result.Name=arabic?(string.IsNullOrWhiteSpace(ar)?en:ar):(string.IsNullOrWhiteSpace(en)?ar:en);
     en=Convert.ToString(reader["Address1"]);ar=Convert.ToString(reader["AddressArb1"]);result.AddressEnglish=en;result.AddressArabic=ar;result.Address=arabic?(string.IsNullOrWhiteSpace(ar)?en:ar):(string.IsNullOrWhiteSpace(en)?ar:en);
     if (includeImage) {
      var bytes=reader["Image1"] as byte[];
      if(bytes!=null&&bytes.Length>4) result.LogoDataUri="data:"+ImageContentType(bytes)+";base64,"+Convert.ToBase64String(bytes);
     } else {
      result.LogoCompanyId=Convert.ToInt32(reader["id"]);
      result.LogoVersion=Convert.ToString(reader["LogoVersion"]);
     }
    }}
   }return result;
  }
  public static CompanyBranding ForRequest(HttpContextBase context){
   const string key="POS.CompanyBranding";var existing=context.Items[key] as CompanyBranding;if(existing!=null)return existing;
   string store=Convert.ToString(context.Session["StoreCode"]??context.Session["Storeno"]);int pos;int.TryParse(Convert.ToString(context.Session["Posno"]),out pos);
   // Before login prefer the store/POS selected by the login page, otherwise deterministic tenant-local defaults.
   if(context.Session["UserName"]==null){store=Convert.ToString(context.Request.QueryString["store"]??store);}
   var result=new CompanyBranding();try{result=Load(store,pos,Convert.ToString(context.Session["lang"]??"en").StartsWith("ar",StringComparison.OrdinalIgnoreCase),null,false);}
   catch(Exception ex){System.Diagnostics.Trace.TraceError("Company branding lookup failed: {0}",ex.GetType().Name);}
   context.Items[key]=result;return result;
  }

  internal static Tuple<byte[], string> ReadWebLogo(int id, string version)
  {
   if (id <= 0 || version == null || !Regex.IsMatch(version, @"\A[0-9A-Fa-f]{64}\z")) return null;
   var key = "POS.WebLogo:" + id + ":" + version.ToUpperInvariant();
   var cached = HttpRuntime.Cache[key] as Tuple<byte[], string>;
   if (cached != null) return cached;

   byte[] bytes;
   using (var connection = new SqlConnection(ConfigurationManager.ConnectionStrings["POSReportDB"].ConnectionString))
   using (var command = new SqlCommand(@"SELECT Image1 FROM dbo.POS_AppCompany
       WHERE id=@id AND HASHBYTES('SHA2_256',CONVERT(varbinary(max),Image1))=CONVERT(varbinary(32),@version,2)", connection))
   {
    command.Parameters.Add("@id", SqlDbType.Int).Value = id;
    command.Parameters.Add("@version", SqlDbType.VarChar, 64).Value = version;
    connection.Open();
    bytes = command.ExecuteScalar() as byte[];
   }
   if (bytes == null || bytes.Length <= 4) return null;

   var logo = Tuple.Create(bytes, ImageContentType(bytes));
   try
   {
    using (var input = new MemoryStream(bytes))
    using (var image = Image.FromStream(input))
    {
     double scale = Math.Min(1, Math.Min(300.0 / image.Width, 120.0 / image.Height));
     if (scale < 1)
     {
      using (var thumbnail = new Bitmap(Math.Max(1, (int)Math.Round(image.Width * scale)),
                                        Math.Max(1, (int)Math.Round(image.Height * scale))))
      using (var graphics = Graphics.FromImage(thumbnail))
      using (var output = new MemoryStream())
      {
       graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
       graphics.DrawImage(image, 0, 0, thumbnail.Width, thumbnail.Height);
       thumbnail.Save(output, ImageFormat.Png);
       if (output.Length < bytes.Length) logo = Tuple.Create(output.ToArray(), "image/png");
      }
     }
    }
   }
   catch (ArgumentException)
   {
    // Keep the original image when GDI+ cannot decode it.
   }
   HttpRuntime.Cache.Insert(key, logo, null, DateTime.UtcNow.AddHours(1), System.Web.Caching.Cache.NoSlidingExpiration);
   return logo;
  }

  private static string ImageContentType(byte[] bytes)
  {
   return bytes[0] == 137 ? "image/png" : bytes[0] == 71 ? "image/gif" : "image/jpeg";
  }
 }
}
