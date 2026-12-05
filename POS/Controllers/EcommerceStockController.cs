using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Mvc;
using POS.Models;

namespace POS.Controllers
{
    // Server-to-server, read-only stock for every item in the configured store.
    public sealed class EcommerceStockController : Controller
    {
        public sealed class StockRow
        {
            public string item_code { get; set; }
            public string barcode { get; set; }
            public string name_eng { get; set; }
            public string name_arb { get; set; }
            public int? uom_id { get; set; }
            public decimal stock_qty { get; set; }
        }

        [HttpGet]
        public ActionResult Index()
        {
            NoCache();
            try
            {
                string secret = Setting("MVCERP_ECOM_STOCK_API_KEY");
                string supplied = Request.Headers["AS5678-WER5679-FRTY45678-Y65FGY6"];
                if (secret.Length < 32 || !FixedTimeMatch(secret, supplied))
                    return Error(401, "unauthorized");

                string store = Setting("MVCERP_ECOM_STOCK_STORE");
                if (string.IsNullOrWhiteSpace(store) || store.Length > 20)
                    return Error(503, "not_configured");

                using (var db = new POSDBMEntities())
                {
                    db.Database.CommandTimeout = 60;
                    int knownStore = db.Database.SqlQuery<int>(
                        "SELECT COUNT(1) FROM dbo.POS_Stores_definition WHERE LTRIM(RTRIM(Store_Code)) = @Store",
                        new SqlParameter("@Store", store)).FirstOrDefault();
                    if (knownStore != 1) return Error(503, "not_configured");

                    // Use packing barcodes/units, including packed items without movements.
                    // Prefer a store-specific item over a shared copy; never sum duplicate master rows.
                    const string sql = @"
;WITH Items AS (
 SELECT I.Product_No, P.BarCode, I.Product_NameEng, I.Product_NameArb, P.UnitID AS UOM_ID,
 ROW_NUMBER() OVER (
  PARTITION BY LTRIM(RTRIM(I.Product_No)),LTRIM(RTRIM(ISNULL(P.BarCode,N''))),P.UnitID
  ORDER BY CASE WHEN LTRIM(RTRIM(ISNULL(I.Store_No,N'')))=@Store THEN 0 ELSE 1 END,I.id,P.Id
 ) AS rn
 FROM dbo.POS_ITEM I
 INNER JOIN dbo.POS_ItemPacking P ON I.Product_No=P.Product_No
 WHERE LTRIM(RTRIM(ISNULL(I.Store_No,N''))) IN (@Store,N'',N'0')
), Stock AS (
 SELECT LTRIM(RTRIM(ItemCode)) Barcode,uomid,
 SUM(CONVERT(decimal(24,6),ISNULL(StockQty,0))) Qty
 FROM dbo.vw_InventoryAvailableByUom
 WHERE LTRIM(RTRIM(ISNULL(Store_Code,N'')))=@Store
 GROUP BY LTRIM(RTRIM(ItemCode)),uomid
)
SELECT LTRIM(RTRIM(ISNULL(I.Product_No,N''))) item_code,
 LTRIM(RTRIM(ISNULL(I.BarCode,N''))) barcode,
 ISNULL(I.Product_NameEng,N'') name_eng,ISNULL(I.Product_NameArb,N'') name_arb,
 I.UOM_ID uom_id,CONVERT(decimal(18,3),ISNULL(S.Qty,0)) stock_qty
FROM Items I LEFT JOIN Stock S ON S.Barcode=LTRIM(RTRIM(I.BarCode)) AND S.uomid=I.UOM_ID
WHERE I.rn=1
ORDER BY I.Product_No,I.BarCode,I.UOM_ID";
                    var items = db.Database.SqlQuery<StockRow>(sql,
                        new SqlParameter("@Store", SqlDbType.NVarChar, 20) { Value = store }).ToList();
                    return new JsonResult
                    {
                        Data = new { items = items },
                        JsonRequestBehavior = JsonRequestBehavior.AllowGet,
                        MaxJsonLength = int.MaxValue
                    };
                }
            }
            catch (Exception)
            {
                // Do not expose SQL errors, connection strings, filenames or server paths.
                return Error(503, "temporarily_unavailable");
            }
        }

        private static string Setting(string name)
        {
            // Preserve existing environment settings; use Web.config when absent or blank.
            string value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value))
                value = System.Configuration.ConfigurationManager.AppSettings[name];
            return (value ?? "").Trim();
        }

        private static bool FixedTimeMatch(string expected, string actual)
        {
            if (string.IsNullOrEmpty(actual) || actual.Length > 4096) return false;
            byte[] a, b;
            using (var sha = SHA256.Create())
            {
                a = sha.ComputeHash(Encoding.UTF8.GetBytes(expected));
                b = sha.ComputeHash(Encoding.UTF8.GetBytes(actual));
            }
            int difference = a.Length ^ b.Length;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        private void NoCache()
        {
            Response.Cache.SetCacheability(System.Web.HttpCacheability.NoCache);
            Response.Cache.SetNoStore();
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["X-Frame-Options"] = "DENY";
        }

        private ActionResult Error(int status, string code)
        {
            Response.StatusCode = status;
            Response.TrySkipIisCustomErrors = true;
            Response.SuppressFormsAuthenticationRedirect = true;
            return Json(new { error = code }, JsonRequestBehavior.AllowGet);
        }
    }
}
