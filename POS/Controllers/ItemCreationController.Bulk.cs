using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Mvc;
using POS.Models;
using POS.Services;

namespace RestroWeb.Controllers
{
    public partial class ItemCreationController
    {
        private const string BulkPending = "ItemCreation.Bulk.Pending";
        private const string BulkToken = "ItemCreation.Bulk.Token";
        private const string BulkOwner = "ItemCreation.Bulk.Owner";
        private const string BulkReport = "ItemCreation.Bulk.Report";
        private const string BulkReportOwner = "ItemCreation.Bulk.Report.Owner";
        private const string WorkbookMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        public sealed class BulkResult
        {
            public int Row { get; set; }
            public string Rows { get; set; }
            public string ProductNo { get; set; }
            public string Name { get; set; }
            public int Packs { get; set; }
            public string Status { get; set; }
            public string Message { get; set; }
            internal ItemCreateViewModel Item;
        }
        public sealed class BulkPage
        {
            public bool Arabic { get; set; }
            public bool AutoSubGroup { get; set; }
            public string Store { get; set; }
            public string Token { get; set; }
            public string Error { get; set; }
            public bool Imported { get; set; }
            public List<BulkResult> Results { get; set; } = new List<BulkResult>();
            public bool CanImport { get { return !Imported && !string.IsNullOrEmpty(Token) && Results.Count > 0 && Results.All(x => x.Status == "Valid"); } }
        }
        private string BulkIdentity()
        {
            return Convert.ToString(Session[ModuleAccess.UserSessionKey]) + "|" + Convert.ToString(Session["UserName"]) + "|" + ItemLoginStore + "|" + Convert.ToString(Session["Posno"]);
        }
        private void ClearBulkPending()
        {
            Session.Remove(BulkPending); Session.Remove(BulkToken); Session.Remove(BulkOwner);
        }
        private BulkPage BulkModel()
        {
            var lang=GetSessionValue(); setlang(lang);
            return new BulkPage { Arabic=lang.StartsWith("ar",StringComparison.OrdinalIgnoreCase), AutoSubGroup=IsSubGroupAuto(db), Store=ItemLoginStore };
        }
        [HttpGet]
        public ActionResult Bulk()
        {
            ClearBulkPending(); Session.Remove(BulkReport); Session.Remove(BulkReportOwner);
            return View("Bulk",BulkModel());
        }
        [HttpGet]
        public ActionResult BulkTemplate()
        {
            bool auto=IsSubGroupAuto(db);
            var groups=db.POS_GROUP.AsNoTracking().OrderBy(x=>x.GROUP_CODE).ToList();
            var subgroups=db.POS_SubGroup.AsNoTracking().OrderBy(x=>x.SubGroupCode).ToList();
            var units=db.POS_UOM.AsNoTracking().OrderBy(x=>x.id).ToList();
            var countries=GetCountryOptions();
            var notes=new List<string[]> { new[]{"Field / topic","Instructions"},
                new[]{"Items","Enter data in Items sheet only. Do not rename the headers. Example sheet is not imported."},
                new[]{"Product_No","Leave blank to generate item code (one packing row per item), or enter a unique item code, digits only, up to 20. Keep as Text."},
                new[]{"BarCode","Required: packing barcode, digits only, maximum 13 as on the current form. Keep as Text."},
                new[]{"Multiple packs","Repeat Product_No and the same item fields for each packing (maximum three rows per item). Use a different barcode/unit pair."},
                new[]{"GroupCode","Use GroupCode from Groups sheet."},
                new[]{"SubGroupCode",auto?"Automatic mode: leave blank; system resolves default subgroup.":"Manual mode: required; use a SubGroupCode belonging to GroupCode."},
                new[]{"CountryId","Optional; use Countries sheet."},new[]{"UnitID","Use Units sheet. Inventory supports successive CTN/PKT/PCS mappings; PCS packing = 1."},
                new[]{"Packing","Positive integer; same packing convention as existing Item Creation."},new[]{"Cost / ProfitPercent / SalePrice","Required; Cost and ProfitPercent allow up to 3 decimals. SalePrice is truncated to 3 decimals without rounding. Excel displays prices to 3 decimals; extra digits are ignored during import for SalePrice only. Use a decimal point. No formulas."},
                new[]{"Store","All items assigned to your login store: "+ItemLoginStore},new[]{"Limits","500 packing rows, .xlsx only, maximum 3 MB. Validate before importing."},
                new[]{"Example","Example values are illustrative; choose actual codes and unique barcodes."}};
            return File(BulkItemWorkbook.Write(
                new BulkItemWorkbook.Sheet{Name="Items",ItemInput=true,Rows=new List<string[]>{BulkItemWorkbook.Headers}},
                new BulkItemWorkbook.Sheet{Name="Example",ItemInput=true,Rows=new List<string[]>{BulkItemWorkbook.Headers,new[]{"0090010001","Sample Grocery Item","صنف تجريبي","1",auto?"":"1","","0090010001001","3","1","0.250","10.000","0.275"}}},
                new BulkItemWorkbook.Sheet{Name="Instructions",Rows=notes},
                new BulkItemWorkbook.Sheet{Name="Groups",Rows=new[]{new[]{"GroupCode","English","Arabic"}}.Concat(groups.Select(x=>new[]{Convert.ToString(x.GROUP_CODE),x.GROUP_NAME_ENG,x.GROUP_NAME_Arb})).ToList()},
                new BulkItemWorkbook.Sheet{Name="SubGroups",Rows=new[]{new[]{"GroupCode","SubGroupCode","English","Arabic"}}.Concat(subgroups.Select(x=>new[]{x.GroupCode,Convert.ToString(x.SubGroupCode),x.SubGroupName,x.SubGroupNamearb})).ToList()},
                new BulkItemWorkbook.Sheet{Name="Units",Rows=new[]{new[]{"UnitID","English","Arabic"}}.Concat(units.Select(x=>new[]{Convert.ToString(x.id),x.UOM,x.UOM_AR})).ToList()},
                new BulkItemWorkbook.Sheet{Name="Countries",Rows=new[]{new[]{"CountryId","Name"}}.Concat(countries.Select(x=>new[]{x.Value,x.Text})).ToList()}
            ),WorkbookMime,"Bulk_Item_Template.xlsx");
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult BulkPreview(HttpPostedFileBase excel)
        {
            ClearBulkPending(); Session.Remove(BulkReport); Session.Remove(BulkReportOwner);
            var page=BulkModel();
            Server.ScriptTimeout = Math.Max(Server.ScriptTimeout, 600);
            try
            {
                if (excel==null || !string.Equals(Path.GetExtension(excel.FileName),".xlsx",StringComparison.OrdinalIgnoreCase) || excel.ContentLength<=0 || excel.ContentLength>BulkItemWorkbook.MaxBytes)
                    throw new InvalidDataException("Select an .xlsx file up to 3 MB.");
                byte[] bytes;
                using(var ms=new MemoryStream()){excel.InputStream.CopyTo(ms);bytes=ms.ToArray();}
                page.Results=ParseBulk(bytes,page.AutoSubGroup);
                if(page.Results.Count>0 && page.Results.All(x=>x.Status=="Valid"))
                {
                    page.Token=Guid.NewGuid().ToString("N"); Session[BulkToken]=page.Token; Session[BulkPending]=bytes; Session[BulkOwner]=BulkIdentity();
                }
                SetBulkReport(page.Results);
            }
            catch(InvalidDataException ex){page.Error=ex.Message;}
            catch(Exception ex){System.Diagnostics.Trace.TraceError("Bulk preview: "+ex);page.Error="Unable to validate the workbook. Check the file or contact the administrator.";}
            return View("Bulk",page);
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult BulkImport(string token)
        {
            var page=BulkModel();
            var bytes=Session[BulkPending] as byte[];
            if(bytes==null || string.IsNullOrEmpty(token) || !string.Equals(token,Session[BulkToken] as string,StringComparison.Ordinal) || !string.Equals(BulkIdentity(),Session[BulkOwner] as string,StringComparison.Ordinal))
            {page.Error="Preview expired or store changed. Validate the workbook again.";return View("Bulk",page);}
            ClearBulkPending(); // one-time token, ASP.NET session lock serializes requests
            Server.ScriptTimeout = Math.Max(Server.ScriptTimeout, 600);
            try
            {
                page.Results=ParseBulk(bytes,page.AutoSubGroup);
                if(page.Results.Any(x=>x.Status!="Valid"))
                {page.Error="Validation changed. No items were imported; correct the reported rows and upload again.";SetBulkReport(page.Results);return View("Bulk",page);}
                page.Imported=true;
                // Reserve explicitly provided product numbers first; generated numbers then see them.
                foreach(var row in page.Results.OrderBy(x=>string.IsNullOrWhiteSpace(x.Item.Item.BarCode)?1:0))
                {
                    // A new EF context for every item prevents failed tracked changes leaking into the next item.
                    db.Dispose(); db=new POSDBMEntities(); ModelState.Clear();
                    try
                    {
                        var result=SaveItem(row.Item,true);
                        var data=result.Data; var type=data.GetType();
                        bool ok=(bool)type.GetProperty("success").GetValue(data,null);
                        row.Status=ok?"Imported":"Failed";
                        if(ok) row.ProductNo=row.Item.Item.BarCode;
                        row.Message=ok?"Item saved successfully.":Convert.ToString(type.GetProperty("message").GetValue(data,null));
                    }
                    catch(Exception ex)
                    {System.Diagnostics.Trace.TraceError("Bulk save: "+ex);row.Status="Failed";row.Message="Item save failed. Check the item and retry only failed rows.";}
                }
                SetBulkReport(page.Results);
            }
            catch(Exception ex){System.Diagnostics.Trace.TraceError("Bulk import: "+ex);page.Error="Import interrupted. Check the item list before retrying; previously committed items are not rolled back.";foreach(var r in page.Results.Where(x=>x.Status=="Valid")){r.Status="Not imported";r.Message="Import interrupted before item was confirmed.";}SetBulkReport(page.Results);}
            return View("Bulk",page);
        }
        private void SetBulkReport(List<BulkResult> results)
        {
            Session[BulkReportOwner]=BulkIdentity();
            Session[BulkReport]=BulkItemWorkbook.Write(new BulkItemWorkbook.Sheet{Name="Results",Rows=new[]{new[]{"Excel rows","Product_No","Item name","Packing rows","Status","Message"}}.Concat(results.Select(x=>new[]{x.Rows,x.ProductNo,x.Name,x.Packs.ToString(),x.Status,x.Message})).ToList()});
        }
        [HttpGet]
        public ActionResult BulkResultDownload()
        {
            var report=Session[BulkReport] as byte[];
            if(report==null || !string.Equals(BulkIdentity(), Session[BulkReportOwner] as string, StringComparison.Ordinal))return HttpNotFound();
            return File(report,WorkbookMime,"Bulk_Item_Result.xlsx");
        }
        private static int PositiveInt(string value,string label)
        {
            int n;if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out n)||n<=0)throw new InvalidDataException(label+" must be a positive integer.");return n;
        }
        private static decimal DecimalValue(string value,string label)
        {
            decimal n;
            if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n))
                throw new InvalidDataException(label + " must be a valid decimal number.");
            if (label == "SalePrice")
            {
                if (n < 0m) throw new InvalidDataException("SalePrice cannot be negative.");
                n = n - (n % 0.001m);
                if (n >= 1000000000000000m) throw new InvalidDataException("SalePrice exceeds the supported range.");
                return n;
            }
            if (n <= -1000000000000000m || n >= 1000000000000000m || decimal.Round(n, 3) != n)
                throw new InvalidDataException(label + " must have at most 3 decimal places.");
            return n;
        }
        private List<BulkResult> ParseBulk(byte[] bytes,bool auto)
        {
            var rows=BulkItemWorkbook.Read(bytes);
            var results=new List<BulkResult>();
            foreach(var group in rows.GroupBy(x=>string.IsNullOrWhiteSpace(x.Cells[0]) ? "auto-row:"+x.Number : x.Cells[0],StringComparer.OrdinalIgnoreCase))
            {
                var list=group.ToList();var first=list[0].Cells;
                var result=new BulkResult{Row=list[0].Number,Rows=string.Join(", ",list.Select(x=>x.Number)),ProductNo=string.IsNullOrWhiteSpace(first[0])?"(Auto)":first[0],Name=first[1],Packs=list.Count,Status="Valid",Message="Ready for import"};
                results.Add(result);
                try
                {
                    if(!string.IsNullOrWhiteSpace(first[0]) && !Regex.IsMatch(first[0],@"^[0-9]{1,20}$"))throw new InvalidDataException("Product_No must be blank for automatic numbering or 1–20 digits stored as text.");
                    if(string.IsNullOrWhiteSpace(first[1])||string.IsNullOrWhiteSpace(first[2])||first[1].Length>255||first[2].Length>255)throw new InvalidDataException("English and Arabic names are required (maximum 255 characters).");
                    if(list.Count>3)throw new InvalidDataException("Maximum three packing rows per item, as in the existing form.");
                    if(list.Any(x=>!x.Cells.Take(6).SequenceEqual(first.Take(6),StringComparer.Ordinal)))throw new InvalidDataException("All repeated product rows must have identical item master fields.");
                    int groupCode=PositiveInt(first[3],"GroupCode");
                    int? subgroup=auto? (int?)null:PositiveInt(first[4],"SubGroupCode");
                    int? country=string.IsNullOrWhiteSpace(first[5])?(int?)null:PositiveInt(first[5],"CountryId");
                    var item=new ItemCreateViewModel{IsEditMode="false",StoreCodes=new[]{ItemLoginStore},Item=new POS_ITEM{BarCode=first[0],Product_NameEng=first[1],Product_NameArb=first[2],Product_Group=groupCode.ToString(CultureInfo.InvariantCulture),SubGroupCode=subgroup,CountryId=country}};
                    foreach(var source in list)
                    {
                        var c=source.Cells;
                        if(!Regex.IsMatch(c[6],@"^[0-9]{1,13}$"))throw new InvalidDataException("Row "+source.Number+": BarCode must be 1–13 digits stored as text.");
                        int unit=PositiveInt(c[7],"UnitID"),packing=PositiveInt(c[8],"Packing");
                        decimal cost=DecimalValue(c[9],"Cost"),profit=DecimalValue(c[10],"ProfitPercent"),price=DecimalValue(c[11],"SalePrice");
                        if(cost<0||price<0)throw new InvalidDataException("Cost and SalePrice cannot be negative.");
                        item.PackingList.Add(new POS_ItemPacking{BarCode=c[6],UnitID=unit,Packing=packing,Cost=cost,UnitPer=profit,Price=price});
                    }
                    result.Item=item;
                    var error=ValidateBulkItem(item,auto);
                    if(error!=null)throw new InvalidDataException(error);
                }
                catch(InvalidDataException ex){result.Status="Invalid";result.Message=ex.Message;}
            }
            // Existing save prohibits cross-language name collisions and barcode reuse across products.
            var candidates=results.Where(x=>x.Item!=null).ToList();
            foreach(var r in candidates)
            {
                var names=new[]{r.Item.Item.Product_NameEng,r.Item.Item.Product_NameArb};
                var barcodes=r.Item.PackingList.Select(x=>x.BarCode).ToArray();
                if(candidates.Any(x=>x!=r && (new[]{x.Item.Item.Product_NameEng,x.Item.Item.Product_NameArb}.Intersect(names,StringComparer.OrdinalIgnoreCase).Any() || x.Item.PackingList.Any(p=>barcodes.Contains(p.BarCode,StringComparer.OrdinalIgnoreCase)))))
                {r.Status="Duplicate";r.Message="Item name or packing barcode is repeated across products in the workbook.";}
            }
            return results;
        }
        // Read-only on preview; executed again under existing transaction lock on save.
        private string ValidateBulkItem(ItemCreateViewModel model,bool auto)
        {
            var item=model.Item;int group=int.Parse(item.Product_Group,CultureInfo.InvariantCulture);
            string code=item.BarCode,eng=item.Product_NameEng.Trim().ToLower(),arb=item.Product_NameArb.Trim().ToLower();
            string store=ItemLoginStore;
            if(string.IsNullOrEmpty(store)||!db.POS_Stores_definition.Any(x=>x.Store_Code!=null && x.Store_Code.Trim()==store))return "Login store is invalid.";
            if(!db.POS_GROUP.Any(x=>x.GROUP_CODE==group))return "GroupCode does not exist.";
            if(!auto && (!item.SubGroupCode.HasValue||!db.POS_SubGroup.Any(x=>x.SubGroupCode==item.SubGroupCode && x.GroupCode==item.Product_Group)))return "SubGroupCode does not belong to GroupCode.";
            if(item.CountryId.HasValue && db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.POS_Country WHERE CountryId=@p0",item.CountryId.Value).Single()!=1)return "CountryId does not exist.";
            if(!string.IsNullOrWhiteSpace(code) && db.POS_ITEM.Any(x=>x.Product_No==code||x.BarCode==code))return "Product number already exists.";
            if(db.POS_ITEM.Any(x=>(x.Product_NameEng??"").Trim().ToLower()==eng||(x.Product_NameEng??"").Trim().ToLower()==arb||(x.Product_NameArb??"").Trim().ToLower()==eng||(x.Product_NameArb??"").Trim().ToLower()==arb))return "Item name already exists.";
            var packs=model.PackingList;var codes=packs.Select(x=>x.BarCode).Distinct().ToList();
            if(db.POS_ItemPacking.Any(x=>codes.Contains(x.BarCode)))return "Packing barcode already exists.";
            if(packs.GroupBy(x=>new{x.BarCode,x.UnitID}).Any(x=>x.Count()>1))return "Barcode/unit combination occurs more than once.";
            var ids=packs.Select(x=>x.UnitID).Distinct().ToList();
            if(ids.Any(x=>x<1||x>3)||db.POS_UOM.Count(x=>ids.Contains(x.id))!=ids.Count)return "Invalid UnitID. Inventory supports CTN(1), PKT(2), PCS(3).";
            if(packs.Any(x=>x.UnitID==3 && x.Packing!=1))return "PCS packing must equal 1.";
            var packetRatios=packs.Where(x=>x.UnitID==2).Select(x=>x.Packing.Value).Distinct().ToList();
            if(packs.Any(x=>x.UnitID==1) && packetRatios.Count>1)return "PKT packing ratios must agree when CTN is configured.";
            if(packs.Any(x=>x.UnitID==1 && (decimal)x.Packing.Value*(packetRatios.Count==1?packetRatios[0]:1)>999999999999m))return "CTN to PCS conversion exceeds inventory precision.";
            if(db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.POS_UOM WHERE UOM_ID=3 AND UPPER(LTRIM(RTRIM(UOM)))=N'PCS'").Single()==0)return "PCS UOM3 is missing or renamed.";
            return null;
        }
    }
}
