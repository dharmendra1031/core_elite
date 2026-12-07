using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Web.Mvc;
using POS.Models;
using POS.Services;

namespace POS.Controllers
{
    public class PriceCheckerController : Controller
    {
        [HttpGet]
        [OutputCache(Duration = 0, NoStore = true, VaryByParam = "*")]
        public ActionResult Index(string q, int page = 1)
        {
            var store = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            if (store.Length == 0 || store.Length > 64)
                return new HttpStatusCodeResult(400, "A valid login store is required.");

            q = (q ?? "").Trim();
            if (q.Length > 255) q = q.Substring(0, 255);
            page = Math.Max(1, Math.Min(100000, page));
            var rows = new List<PriceCheckerRow>();
            if (q.Length > 0)
            {
                using (var db = new POSDBMEntities())
                {
                    rows = db.Database.SqlQuery<PriceCheckerRow>(@"
SELECT P.BarCode AS Barcode, I.Product_No AS ItemCode,
       I.Product_NameEng AS NameEn, I.Product_NameArb AS NameAr,
       U.UOM AS UnitEn, U.UOM_AR AS UnitAr,
       COALESCE(SP.Packing,P.Packing) AS Packing,
       COALESCE(SP.CostAvg,P.CostAvg) AS CostPrice,
       COALESCE(SP.SalePriceOverride,SP.SaleLast,P.SaleLast) AS SalePrice
FROM dbo.POS_ItemPacking P
JOIN dbo.POS_ITEM I ON I.Product_No=P.Product_No
" + StorePackingSql.Join + @"
LEFT JOIN dbo.POS_UOM U ON U.UOM_ID=P.UnitID
WHERE " + StorePackingSql.Available + @"
  AND (P.BarCode=@q OR I.Product_No=@q OR P.BarCode LIKE @pattern
       OR I.Product_No LIKE @pattern OR I.Product_NameEng LIKE @pattern
       OR I.Product_NameArb LIKE @pattern)
ORDER BY CASE WHEN P.BarCode=@q THEN 0 WHEN I.Product_No=@q THEN 1 ELSE 2 END,
         I.Product_NameEng,I.id,P.Id,U.id
OFFSET @offset ROWS FETCH NEXT 51 ROWS ONLY;",
                        StorePackingSql.StoreParameter(store),
                        new SqlParameter("@q", SqlDbType.NVarChar, 255) { Value = q },
                        new SqlParameter("@pattern", SqlDbType.NVarChar, 767) {
                            Value = "%" + q.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%" },
                        new SqlParameter("@offset", (page - 1) * 50)).ToList();
                }
            }
            ViewBag.HasNext = rows.Count > 50;
            if (rows.Count > 50) rows.RemoveAt(50);
            ViewBag.Query = q;
            ViewBag.Page = page;
            ViewBag.Store = store;
            ViewBag.Arabic = Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            ViewBag.lang = (bool)ViewBag.Arabic ? "arb" : "en";
            return View(rows);
        }
    }

    public class PriceCheckerRow
    {
        public string Barcode { get; set; }
        public string ItemCode { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public string UnitEn { get; set; }
        public string UnitAr { get; set; }
        public int? Packing { get; set; }
        public decimal? CostPrice { get; set; }
        public decimal? SalePrice { get; set; }
    }
}
