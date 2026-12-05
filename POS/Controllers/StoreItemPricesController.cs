using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using POS.Models;

namespace POS.Controllers
{
    public class StoreItemPricesController : Controller
    {
        private const int PageSize = 25;
        private bool Arabic
        {
            get { return Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase); }
        }

        [HttpGet]
        public ActionResult Index(string store, string nameFilter, string codeFilter, string barcodeFilter, int page = 1)
        {
            nameFilter = SearchText(nameFilter);
            codeFilter = SearchText(codeFilter);
            barcodeFilter = SearchText(barcodeFilter);
            page = Math.Max(1, Math.Min(100000, page));

            using (var db = new POSDBMEntities())
            {
                var stores = db.POS_Stores_definition.AsNoTracking().Where(row => row.Store_Code != null)
                    .OrderBy(row => row.id).Select(row => new { row.Store_Code, row.Store_Name }).ToList()
                    .Where(row => !string.IsNullOrWhiteSpace(row.Store_Code))
                    .GroupBy(row => row.Store_Code.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(group => new SelectListItem { Value = group.Key, Text = group.First().Store_Name ?? group.Key })
                    .ToList();

                var selected = string.IsNullOrWhiteSpace(store)
                    ? stores.FirstOrDefault(row => string.Equals(row.Value,
                        Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? stores.FirstOrDefault()
                    : stores.FirstOrDefault(row => string.Equals(row.Value, store.Trim(), StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(store) && selected == null) return HttpNotFound();

                var offset = (page - 1) * PageSize;
                var model = new StoreItemPricesPage
                {
                    Store = selected?.Value, Stores = stores,
                    NameFilter = nameFilter, CodeFilter = codeFilter, BarcodeFilter = barcodeFilter,
                    Page = page, FirstRowNumber = offset + 1, Arabic = Arabic
                };
                if (selected != null)
                {
                    model.Rows = db.Database.SqlQuery<StoreItemPriceRow>(@"
SELECT SP.ItemId, SP.BarCode, SP.UnitID, I.Product_No, I.Product_NameEng, I.Product_NameArb,
       U.UOM AS UnitEn, U.UOM_AR AS UnitAr, SP.Packing,
       COALESCE(SP.SaleLast, P.SaleLast, 0) AS BasePrice, SP.SalePriceOverride
FROM dbo.POS_ItemPackingStore SP
JOIN dbo.POS_ITEM I ON I.id=SP.ItemId
LEFT JOIN dbo.POS_UOM U ON U.UOM_ID=SP.UnitID
OUTER APPLY (
    SELECT TOP (1) P.SaleLast FROM dbo.POS_ItemPacking P
    WHERE SP.SaleLast IS NULL AND P.Product_No=I.Product_No AND P.UnitID=SP.UnitID
      AND LTRIM(RTRIM(P.BarCode)) COLLATE DATABASE_DEFAULT=SP.BarCode
    ORDER BY P.Id
) P
WHERE SP.StoreCode=@store
  AND (@name=N'%%' OR I.Product_NameEng LIKE @name OR I.Product_NameArb LIKE @name)
  AND (@code=N'%%' OR I.Product_No LIKE @code)
  AND (@barcode=N'%%' OR SP.BarCode LIKE @barcode)
ORDER BY SP.ItemId DESC, SP.BarCode, SP.UnitID
OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;",
                        StoreParameter(selected.Value), FilterParameter("@name", nameFilter),
                        FilterParameter("@code", codeFilter), FilterParameter("@barcode", barcodeFilter),
                        new SqlParameter("@offset", offset), new SqlParameter("@size", PageSize + 1)).ToList();
                    model.HasNext = model.Rows.Count > PageSize;
                    if (model.HasNext) model.Rows.RemoveAt(PageSize);
                }
                return View(model);
            }
        }

        [HttpGet]
        public JsonResult SuggestNames(string store, string term)
        {
            store = (store ?? "").Trim();
            term = SearchText(term);
            if (store.Length == 0 || store.Length > 64 || term.Length < 2)
                return Json(new string[0], JsonRequestBehavior.AllowGet);

            using (var db = new POSDBMEntities())
            {
                var names = db.Database.SqlQuery<string>(@"
SELECT DISTINCT TOP (12) names.DisplayName
FROM dbo.POS_ITEM I
CROSS APPLY (VALUES (
    CASE WHEN @arabic=1
         THEN COALESCE(NULLIF(LTRIM(RTRIM(I.Product_NameArb)), N''), LTRIM(RTRIM(I.Product_NameEng)))
         ELSE COALESCE(NULLIF(LTRIM(RTRIM(I.Product_NameEng)), N''), LTRIM(RTRIM(I.Product_NameArb)))
    END
)) names(DisplayName)
WHERE NULLIF(names.DisplayName, N'') IS NOT NULL
  AND (I.Product_NameEng LIKE @name OR I.Product_NameArb LIKE @name)
  AND EXISTS (SELECT 1 FROM dbo.POS_ItemPackingStore SP WHERE SP.ItemId=I.id AND SP.StoreCode=@store)
ORDER BY names.DisplayName;",
                    StoreParameter(store), FilterParameter("@name", term), new SqlParameter("@arabic", Arabic)).ToList();
                return Json(names, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Save(string store, int itemId, string barcode, int unitId, string price,
            string nameFilter, string codeFilter, string barcodeFilter, int page = 1)
        {
            store = (store ?? "").Trim();
            barcode = (barcode ?? "").Trim();
            if (store.Length == 0 || store.Length > 64 || barcode.Length == 0 || barcode.Length > 20 || itemId <= 0 || !ModelState.IsValid)
                return new HttpStatusCodeResult(400);

            var filters = new
            {
                store, nameFilter = SearchText(nameFilter), codeFilter = SearchText(codeFilter),
                barcodeFilter = SearchText(barcodeFilter), page
            };
            decimal? overridePrice = null;
            if (!string.IsNullOrWhiteSpace(price))
            {
                decimal parsed;
                if (!decimal.TryParse(price.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out parsed) ||
                    parsed < 0 || parsed > 999999999999999.999m || decimal.Round(parsed, 3) != parsed)
                {
                    TempData["PriceError"] = Arabic ? "أدخل سعرًا صالحًا بحد أقصى ثلاث منازل عشرية." : "Enter a valid price with up to three decimal places.";
                    return RedirectToAction("Index", filters);
                }
                overridePrice = parsed;
            }

            using (var db = new POSDBMEntities())
            {
                var changed = db.Database.ExecuteSqlCommand(@"
UPDATE P SET SalePriceOverride=@price
FROM dbo.POS_ItemPackingStore P
WHERE P.StoreCode=@store AND P.ItemId=@item AND P.BarCode=@barcode AND P.UnitID=@unit
  AND EXISTS (SELECT 1 FROM dbo.POS_Stores_definition S WHERE LTRIM(RTRIM(S.Store_Code))=P.StoreCode);",
                    StoreParameter(store), new SqlParameter("@item", itemId),
                    new SqlParameter("@barcode", SqlDbType.NVarChar, 20) { Value = barcode },
                    new SqlParameter("@unit", unitId),
                    new SqlParameter("@price", SqlDbType.Decimal)
                    {
                        Precision = 18, Scale = 3, Value = (object)overridePrice ?? DBNull.Value
                    });
                if (changed == 0)
                    TempData["PriceError"] = Arabic ? "عبوة الصنف غير مخصصة لهذا المخزن." : "The item packing is no longer assigned to this store.";
                else
                    TempData["PriceSaved"] = Arabic ? "تم حفظ السعر." : "Store price saved.";
            }

            return RedirectToAction("Index", filters);
        }

        private static SqlParameter StoreParameter(string store)
        {
            return new SqlParameter("@store", SqlDbType.NVarChar, 64) { Value = store };
        }

        private static string SearchText(string search)
        {
            search = (search ?? "").Trim();
            return search.Length > 100 ? search.Substring(0, 100) : search;
        }

        private static SqlParameter FilterParameter(string name, string text)
        {
            return new SqlParameter(name, SqlDbType.NVarChar, 302)
            {
                Value = "%" + text.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%"
            };
        }
    }
}
