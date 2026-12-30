using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Web.Mvc;

namespace POS.Controllers
{
    public sealed class CurrentStockController : Controller
    {
        private bool Arabic => Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        private string StoreCode => Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();

        [HttpGet]
        public ActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public ActionResult Lookup(string barcode)
        {
            Response.Cache.SetNoStore();
            string store = StoreCode;
            barcode = (barcode ?? "").Trim();
            if (store.Length == 0 || store.Length > 100)
                return new HttpStatusCodeResult(403);
            if (barcode.Length == 0 || barcode.Length > 100)
                return new HttpStatusCodeResult(400);

            DateTime today = DateTime.Today;
            var items = new List<object>();
            using (var connection = new SqlConnection(ConfigurationManager.ConnectionStrings["POSReportDB"].ConnectionString))
            using (var command = new SqlCommand("dbo.usp_WholeStockReportBaseUnit", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.Parameters.Add("@Language", SqlDbType.NVarChar, 10).Value = Arabic ? "arb" : "eng";
                command.Parameters.Add("@StoreCode", SqlDbType.NVarChar, 100).Value = store;
                command.Parameters.Add("@ItemCode", SqlDbType.NVarChar, 100).Value = barcode;
                command.Parameters.Add("@ReportType", SqlDbType.NVarChar, 10).Value = "SUMMARY";
                command.Parameters.Add("@DateFrom", SqlDbType.Date).Value = today;
                command.Parameters.Add("@DateTo", SqlDbType.Date).Value = today;

                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        items.Add(new
                        {
                            code = Convert.ToString(reader["ItemCode"]),
                            name = Convert.ToString(reader["ItemName"]),
                            unit = Convert.ToString(reader["BaseUOM"]),
                            quantity = reader["CloseQuantity"] == DBNull.Value ? null :
                                Convert.ToDecimal(reader["CloseQuantity"]).ToString("0.000###", CultureInfo.InvariantCulture)
                        });
                    }
                }
            }

            return Json(new
            {
                barcode,
                date = today.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
                items
            }, JsonRequestBehavior.AllowGet);
        }
    }
}
