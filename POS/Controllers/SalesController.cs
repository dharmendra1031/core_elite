using iTextSharp.text.pdf;
using Microsoft.Reporting.WebForms;
using POS.Models;
using POS.Repository;
using POS.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Web.Mvc;
using Warning = Microsoft.Reporting.WebForms.Warning;

namespace POS.Controllers
{
    public class SalesController : Controller
    {
        public GenericUnitOfWork _unitOfWork = new GenericUnitOfWork();
        private readonly POSDBMEntities db;

        private const string TouchCategoryCacheKey = "MVC_Elite:TouchCategoryLabels:v1";
        private static readonly object TouchCategoryCacheLock = new object();

        private sealed class TouchCategoryLabel
        {
            public int? GROUP_CODE { get; set; }
            public string GROUP_NAME_ENG { get; set; }
            public string GROUP_NAME_Arb { get; set; }
        }

        private List<TouchCategoryLabel> GetTouchCategoryLabels()
        {
            var cache = System.Web.HttpRuntime.Cache;
            lock (TouchCategoryCacheLock)
            {
                var labels = cache[TouchCategoryCacheKey] as List<TouchCategoryLabel>;
                if (labels != null) return labels;

                labels = db.POS_GROUP.AsNoTracking()
                    .Where(group => group.GROUP_CODE.HasValue)
                    .Select(group => new TouchCategoryLabel
                    {
                        GROUP_CODE = group.GROUP_CODE,
                        GROUP_NAME_ENG = group.GROUP_NAME_ENG,
                        GROUP_NAME_Arb = group.GROUP_NAME_Arb
                    }).ToList();

                cache.Insert(TouchCategoryCacheKey, labels, null,
                    DateTime.UtcNow.AddSeconds(15),
                    System.Web.Caching.Cache.NoSlidingExpiration);
                return labels;
            }
        }

        internal static void InvalidateTouchCategoryLabels()
        {
            lock (TouchCategoryCacheLock)
            {
                System.Web.HttpRuntime.Cache.Remove(TouchCategoryCacheKey);
            }
        }

        public SalesController()
        {
            db = new POSDBMEntities();
        }


        public bool setSession(string sessionvalue)
        {
            Session["lang"] = sessionvalue.ToString();
            ViewBag.lang = Session["lang"];
            return true;
        }
       
        
        public ActionResult Index()
        {
            return RedirectToAction("TouchPOS");
        }

        private bool IsFullDiscountAllowed(string storeNo, short posNo)
        {
            string flag = db.Database.SqlQuery<string>(
                @"SELECT TOP (1) ISNULL(AllowFullDiscount,N'N') FROM dbo.POS_AppSetup
                  WHERE LTRIM(RTRIM(store_code))=@StoreNo AND PosNo=@PosNo",
                new SqlParameter("@StoreNo", (storeNo ?? "").Trim()),
                new SqlParameter("@PosNo", posNo)).FirstOrDefault();
            return string.Equals((flag ?? "N").Trim(), "Y", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsItemDiscountAllowed(string storeNo, short posNo)
        {
            var flag = db.Database.SqlQuery<string>(@"SELECT TOP (1) PerItemDiscountInGrid
                FROM dbo.POS_AppSetup WHERE LTRIM(RTRIM(store_code))=@Store AND PosNo=@Pos",
                new SqlParameter("@Store", storeNo.Trim()), new SqlParameter("@Pos", posNo)).FirstOrDefault();
            return string.Equals((flag ?? "N").Trim(), "Y", StringComparison.OrdinalIgnoreCase);
        }

        private TouchDiscountSettings GetTouchDiscountSettings(string storeNo, short posNo)
        {
            return db.Database.SqlQuery<TouchDiscountSettings>(
                @"SELECT TOP (1) ISNULL(AllowFullDiscount,N'N') AS AllowFullDiscount,
                         ISNULL(PerItemDiscountInGrid,N'N') AS PerItemDiscountInGrid
                  FROM dbo.POS_AppSetup
                  WHERE LTRIM(RTRIM(store_code))=@StoreNo AND PosNo=@PosNo",
                new SqlParameter("@StoreNo", (storeNo ?? "").Trim()),
                new SqlParameter("@PosNo", posNo)).FirstOrDefault()
                ?? new TouchDiscountSettings();
        }

        private static bool IsDiscountEnabled(string flag)
        {
            return string.Equals((flag ?? "N").Trim(), "Y", StringComparison.OrdinalIgnoreCase);
        }

        public sealed class TouchDiscountSettings
        {
            public string AllowFullDiscount { get; set; }
            public string PerItemDiscountInGrid { get; set; }
        }

        // Amount is a discount on the entire row; percentage follows quantity changes.
        internal static decimal CalculateItemDiscount(decimal gross, string mode, decimal value)
        {
            gross = Math.Round(gross, 3);
            if (value < 0 || (mode != "A" && mode != "P"))
                throw new ArgumentException("Invalid item discount.");
            if (mode == "P" && value > 100)
                throw new ArgumentException("Item discount percentage cannot exceed 100%.");
            if (gross <= 0) return 0;
            return Math.Min(gross, Math.Round(mode == "P" ? gross * value / 100m : value, 3));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public JsonResult ChangeItemDiscount(int sno, string mode, decimal value)
        {
            if (Session["UserName"] == null) return Json(new { success=false, message="Session expired. Please login again." });
            string store = GetStoreNo(); short pos = GetPosNo();
            mode = (mode ?? "").ToUpperInvariant();
            value = Math.Round(value, 3);
            if (!ModelState.IsValid || value < 0 || (mode != "A" && mode != "P"))
                return CartJson(false, "Enter a valid item discount.");
            if (value > 0 && !IsItemDiscountAllowed(store, pos))
                return CartJson(false, "Per item discount is disabled in Company Info.");
            using (var transaction = db.Database.BeginTransaction(IsolationLevel.Serializable))
            {
                var item = db.POS_TempDayTran.FirstOrDefault(x => x.Store_No == store && x.Ds_PosNo == pos && x.Sno == sno);
                if (item == null) return CartJson(false, "Item not found. Reload the cart.");
                decimal gross = Math.Round(ToDecimal(item.Ds_Rate) * ToDecimal(item.Ds_Qty), 3);
                if (gross <= 0 || (mode == "P" && value > 100) || (mode == "A" && value > gross))
                    return CartJson(false, "Discount must be between zero and the row amount (100%).");
                item.ItemDiscountMode = mode;
                item.ItemDiscountValue = value;
                item.ItemDiscountAmount = CalculateItemDiscount(gross, mode, value);
                item.Ds_Total = gross - item.ItemDiscountAmount;
                db.SaveChanges(); transaction.Commit();
            }
            return CartJson(true, "");
        }

        public ActionResult TouchPOS()
        {
            if (Session["UserName"] == null)
                return RedirectToAction("Index", "Home");

            string lang = GetSessionValue();
            SetLanguage(lang);

            string storeNo = GetStoreNo();
            short posNo = GetPosNo();
            bool isArabic = IsArabicLanguage();

            ViewBag.lang = lang;
            ViewBag.PageName = "Sales";
            ViewBag.Currency = isArabic ? "د.ك" : "KD";
            ViewBag.VatPercent = 2;
            ViewBag.StoreNo = storeNo;
            var discountSettings = GetTouchDiscountSettings(storeNo, posNo);
            ViewBag.AllowFullDiscount = IsDiscountEnabled(discountSettings.AllowFullDiscount);
            ViewBag.PerItemDiscountInGrid = IsDiscountEnabled(discountSettings.PerItemDiscountInGrid);
            ViewBag.PosNo = posNo;
            ViewBag.CreditSalesEnabled = ModuleAccess.Has(HttpContext,PosModule.TouchPos) && CreditSalesEnabled(storeNo);
            ViewBag.UserName = GetUserName();
            ViewBag.InvoiceNo = GetInvoiceNo(storeNo, posNo);
            ViewBag.ShiftNo = GetShiftNo(storeNo, posNo);

            int gridTotal;
            var items = GetItemList(null, false, 1, 48, out gridTotal, null, true);
            ViewBag.GridTotal = gridTotal;
            ViewBag.ItemGroups = GetTouchCategoryLabels()
                .GroupBy(group => group.GROUP_CODE.Value)
                .Select(group =>
                {
                    var names = group.First();
                    var code = group.Key.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var preferred = isArabic ? names.GROUP_NAME_Arb : names.GROUP_NAME_ENG;
                    var alternate = isArabic ? names.GROUP_NAME_ENG : names.GROUP_NAME_Arb;
                    return new SelectListItem
                    {
                        Value = code,
                        Text = !string.IsNullOrWhiteSpace(preferred) ? preferred :
                            !string.IsNullOrWhiteSpace(alternate) ? alternate : code
                    };
                })
                .OrderBy(group => group.Text)
                .ToList();

            return View(items);
        }

        [HttpGet]
        public ActionResult ProductGrid(string search = null, int page = 1, int? group = null)
        {
            Response.Cache.SetNoStore();
            if (Session["UserName"] == null || !ModuleAccess.Has(HttpContext, PosModule.TouchPos))
                return new HttpStatusCodeResult(403);
            const int pageSize = 48;
            page = Math.Max(1, page);
            int total;
            var rows = GetItemList(search, false, page, pageSize, out total, group, true);
            bool arabic = IsArabicLanguage();
            return Json(new
            {
                page = page,
                totalPages = (int)Math.Ceiling(total / (double)pageSize),
                items = rows.Select(x => new
                {
                    barcode = x.BarCode,
                    productNo = x.Product_No,
                    name = arabic && !string.IsNullOrWhiteSpace(x.Product_NameArb)
                        ? x.Product_NameArb : (!string.IsNullOrWhiteSpace(x.Product_NameEng)
                            ? x.Product_NameEng : x.Product_NameArb),
                    price = x.Product_SalePrice.ToString("0.000", CultureInfo.InvariantCulture),
                    image = x.HasItemImage ? Url.Action("Index", "TouchProductImage", new { id = x.ImageItemId })
                        : Url.Content("~/Content/noimage.png")
                }).ToList()
            }, JsonRequestBehavior.AllowGet);
        }

        [HttpGet]
        public ActionResult ExactProductCode(string code)
        {
            Response.Cache.SetNoStore();
            if (Session["UserName"] == null || !ModuleAccess.Has(HttpContext, PosModule.TouchPos))
                return new HttpStatusCodeResult(403);
            code = (code ?? "").Trim();
            if (code.Length == 0) return Json(new { exists = false }, JsonRequestBehavior.AllowGet);
            var found = db.Database.SqlQuery<int>(@"
                SELECT TOP (1) 1 FROM POS_ItemPacking P
                INNER JOIN POS_ITEM I ON P.Product_No = I.Product_No
                " + StorePackingSql.Join + @"
                WHERE ISNULL(P.BarCode, '') <> '' AND ISNULL(P.Product_No, '') <> ''
                  AND ISNULL(I.Product_No, '') <> '' AND " + StorePackingSql.Available + @"
                  AND (LOWER(LTRIM(RTRIM(P.BarCode))) = LOWER(@Code)
                    OR LOWER(LTRIM(RTRIM(P.Product_No))) = LOWER(@Code))",
                StorePackingSql.StoreParameter(GetStoreNo()), new SqlParameter("@Code", code)).FirstOrDefault();
            return Json(new { exists = found == 1 }, JsonRequestBehavior.AllowGet);
        }

        [HttpGet]
        public JsonResult GetTouchInfo()
        {
            string storeNo = GetStoreNo();
            short posNo = GetPosNo();
            var discountSettings = GetTouchDiscountSettings(storeNo, posNo);

            return Json(new
            {
                storeNo = storeNo,
                posNo = posNo,
                userName = GetUserName(),
                invoiceNo = GetInvoiceNo(storeNo, posNo),
                shiftNo = GetShiftNo(storeNo, posNo),
                allowFullDiscount = IsDiscountEnabled(discountSettings.AllowFullDiscount),
                perItemDiscountInGrid = IsDiscountEnabled(discountSettings.PerItemDiscountInGrid),
                lang = GetSessionValue()
            }, JsonRequestBehavior.AllowGet);
        }

        [HttpGet]
        public JsonResult GetTempCart()
        {
            return CartJson(true, "");
        }

        //[HttpGet]
        //public JsonResult ItemSearch(string search)
        //{
        //    // return Json(GetItemList(search), JsonRequestBehavior.AllowGet);
        //}

        [HttpGet]
        public JsonResult ItemSearch(string search, int page = 1)
        {
            const int pageSize = 10;

            if (page < 1)
            {
                page = 1;
            }

            int totalItems;
            var pageItems = GetItemList(search, false, page, pageSize, out totalItems);

            var items = pageItems
                .Select(x => new
                {
                    x.Product_SalePrice,
                    x.BarCode,
                    x.Product_No,
                    x.Product_NameEng,
                    x.Product_NameArb,
                    x.UOM,
                    x.UOM_AR,
                    x.Packing
                })
                .ToList();

            return Json(new
            {
                items = items,
                currentPage = page,
                totalPages = totalItems == 0
                    ? 0
                    : (int)Math.Ceiling(
                        totalItems / (double)pageSize
                    )
            }, JsonRequestBehavior.AllowGet);
        }

        [HttpGet]
        public JsonResult BindCustomerNo(string custNo)
        {
            var result = new TouchCustomerViewModel();

            if (string.IsNullOrWhiteSpace(custNo))
                return Json(result, JsonRequestBehavior.AllowGet);

            string code = custNo.Trim();
            int customerId = 0;
            bool hasCustomerId = int.TryParse(code, out customerId) && customerId > 0;

            var customer = hasCustomerId
                ? _unitOfWork.GetRepositoryInstance<POS_ShareHolder>()
                    .GetListParameter(x => x.Custno == customerId || x.MobileNo == code)
                    .FirstOrDefault()
                : _unitOfWork.GetRepositoryInstance<POS_ShareHolder>()
                    .GetListParameter(x => x.MobileNo == code)
                    .FirstOrDefault();

            if (customer != null)
            {
                result.found = true;
                result.Customerno = Convert.ToString(customer.Custno);
                result.Customername = customer.CustomerName ?? "";
                result.MobileNo = customer.MobileNo ?? "";
                result.amt = ToDecimal(customer.Purchaseamt);
            }

            return Json(result, JsonRequestBehavior.AllowGet);
        }



        [HttpPost]
        public JsonResult AddItemToTemp(TouchAddItemRequest model)
        {
            if (Session["UserName"] == null)
                return CartJson(false, "Session expired. Please login again.");

            if (model == null || string.IsNullOrWhiteSpace(model.Barcode))
                return CartJson(false, "Enter barcode");

            string code = model.Barcode.Trim();
            decimal qty = model.Quantity <= 0 ? 1 : model.Quantity;
            string storeNo = GetStoreNo();
            short posNo = GetPosNo();
            string cashier = GetUserName();
            int invoiceNo = GetInvoiceNo(storeNo, posNo);
            int shiftNo = GetShiftNo(storeNo, posNo);
            int custCode = ParseCustomerCode(model.CustomerNo);

            var result = db.Database.SqlQuery<TouchPackingLookup>(@"
                SELECT TOP (1) P.BarCode, P.Product_No, P.UnitID, COALESCE(SP.Packing, P.Packing) AS Packing,
                    I.Product_NameEng, I.Product_NameArb, I.Product_Group,
                    I.SUPP_CODE, I.SUPP_NAME, I.SUPP_NAME_ENG, P.SaleLast AS BaseSaleLast,
                    COALESCE(SP.SalePriceOverride, SP.SaleLast, P.SaleLast) AS SaleLast,
                    COALESCE(SP.CostAvg, P.CostAvg) AS CostAvg
                FROM dbo.POS_ItemPacking P
                JOIN dbo.POS_ITEM I ON P.Product_No=I.Product_No
                " + StorePackingSql.Join + @"
                WHERE (P.BarCode=@code OR P.Product_No=@code)
                  AND " + StorePackingSql.Available + @"
                ORDER BY CASE WHEN P.BarCode=@code THEN 0 ELSE 1 END, P.Id, I.id;",
                new SqlParameter("@code", code), StorePackingSql.StoreParameter(storeNo)).FirstOrDefault();

            //if (result == null)
            //    return CartJson(false, "Item Not Found");

            // Vegetable / weighing scale barcode fallback
            if (result == null)
            {
                // Validate weighing scale barcode
                if (code.Length != 13 ||
                    code.Any(c => c < '0' || c > '9'))
                {
                    return CartJson(false, "Item Not Found");
                }

                // Get barcode settings for current Store and POS
                var barcodeSetup = _unitOfWork
                    .GetRepositoryInstance<POS_AppSetup>()
                    .GetListParameter(x =>
                        x.PosNo == posNo &&
                        x.store_code == storeNo.Trim())
                    .FirstOrDefault();

                if (barcodeSetup == null)
                    return CartJson(false, "Item Not Found");

                int prefix = Convert.ToInt32(barcodeSetup.Prefix);
                int barcodeType = Convert.ToInt32(
                    barcodeSetup.BARCODE_TYPE_CODE);

                // Validate configured prefix
                if (Convert.ToInt32(code.Substring(0, 2)) != prefix)
                    return CartJson(false, "Item Not Found");

                string itemBarcode;

                // Extract actual vegetable barcode
                if (barcodeType == 4)
                {
                    itemBarcode = code.Substring(3, 4);
                }
                else if (barcodeType == 5)
                {
                    itemBarcode = code.Substring(2, 5);
                }
                else
                {
                    return CartJson(false, "Invalid Barcode Type");
                }

                // Fetch vegetable item using extracted barcode
                result = db.Database.SqlQuery<TouchPackingLookup>(@"
        SELECT TOP (1)
            P.BarCode,
            P.Product_No,
            P.UnitID,
            COALESCE(SP.Packing, P.Packing) AS Packing,
            I.Product_NameEng,
            I.Product_NameArb,
            I.Product_Group,
            I.SUPP_CODE,
            I.SUPP_NAME,
            I.SUPP_NAME_ENG,
            P.SaleLast AS BaseSaleLast,
            COALESCE(
                SP.SalePriceOverride,
                SP.SaleLast,
                P.SaleLast
            ) AS SaleLast,
            COALESCE(
                SP.CostAvg,
                P.CostAvg
            ) AS CostAvg
        FROM dbo.POS_ItemPacking P
        JOIN dbo.POS_ITEM I
            ON P.Product_No = I.Product_No
        " + StorePackingSql.Join + @"
        WHERE P.BarCode = @code
          AND " + StorePackingSql.Available + @"
        ORDER BY P.Id, I.id;",
                    new SqlParameter("@code", itemBarcode),
                    StorePackingSql.StoreParameter(storeNo)
                ).FirstOrDefault();

                if (result == null)
                    return CartJson(false, "Item Not Found");

                decimal salePrice = ToDecimal(result.SaleLast);

                if (salePrice <= 0)
                    return CartJson(false, "Invalid Item Sale Price");

                // Extract total price from weighing scale barcode
                decimal barcodeAmount =
                    decimal.Parse(
                        code.Substring(7, 5),
                        CultureInfo.InvariantCulture
                    ) / 1000m;

                if (barcodeAmount <= 0)
                    return CartJson(false, "Invalid Barcode Amount");

                // Calculate actual vegetable quantity
                qty = Math.Round(barcodeAmount / salePrice, 3);

                if (qty <= 0)
                    return CartJson(false, "Invalid Item Quantity");

                // Prevent charging a different amount due to quantity rounding
                if (Math.Round(qty * salePrice, 3) != barcodeAmount)
                    return CartJson(false, "Barcode Amount Mismatch");

                // Use original item barcode for existing stock and cart logic
                code = result.BarCode;
            }

            try
            {
                var setup = _unitOfWork.GetRepositoryInstance<POS_AppSetup>()
                    .GetListParameter(x => x.PosNo == posNo && x.store_code == storeNo.Trim())
                    .FirstOrDefault();

                if (setup != null && !string.IsNullOrWhiteSpace(setup.Stock) && setup.Stock.ToUpper() == "Y")
                {
                    decimal stockQty = db.Database.SqlQuery<decimal>(@"
                        SELECT CAST(ISNULL(SUM(ISNULL(StockQty, 0)), 0) AS DECIMAL(18,3))
                        FROM dbo.vw_InventoryAvailableByUom
                        WHERE LTRIM(RTRIM(ISNULL(Store_Code, ''))) = @StoreNo
                          AND LTRIM(RTRIM(ISNULL(ItemCode, ''))) = @ItemCode
                          AND ISNULL(uomid, 0) = @UomId",
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@ItemCode", result.BarCode ?? code),
                        new SqlParameter("@UomId", result.UnitID)
                    ).FirstOrDefault();

                    decimal gridQty = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                        .GetListParameter(s => s.Store_No == storeNo.Trim() && s.Ds_PosNo == posNo && s.Ds_BarCode == result.BarCode)
                        .ToList()
                        .Sum(s => ToDecimal(s.Ds_Qty));

                    if (stockQty < qty + gridQty)
                        return CartJson(false, "Not Enough Stock");
                }
            }
            catch
            {
                return CartJson(
                        false,
                        "Stock could not be verified. Please try again."
                    );
            }

            decimal rate = ToDecimal(result.SaleLast);
            decimal cost = ToDecimal(result.CostAvg);
            decimal total = Math.Round(rate * qty, 3);
            decimal totalCost = Math.Round(cost * qty, 3);

            int? max = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
                .Max(u => (int?)u.Sno);



            // 1. Check karein ki kya yeh item pehle se cart/temp table mein hai
            var existingItem = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo && x.Ds_BarCode == (result.BarCode ?? code))
                .FirstOrDefault();

            if (existingItem != null)
            {
                _unitOfWork.GetRepositoryInstance<POS_TempDayTran>().UpdateByWhereClause(
             x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo && x.Ds_BarCode == (result.BarCode ?? code),
             item =>
             {
                 decimal newQty = ToDecimal(item.Ds_Qty) + qty;
                 item.Ds_Qty = Convert.ToDouble(newQty);
                 // Keep the original cart rate for a discounted row when the barcode is scanned again.
                 if (item.ItemDiscountMode == null) item.Ds_Rate = rate;
                 decimal lineGross = Math.Round(ToDecimal(item.Ds_Rate) * newQty, 3);
                 item.ItemDiscountAmount = CalculateItemDiscount(lineGross, item.ItemDiscountMode ?? "A", item.ItemDiscountValue ?? 0);
                 if (item.ItemDiscountMode == "A") item.ItemDiscountValue = item.ItemDiscountAmount;
                 item.Ds_Total = lineGross - item.ItemDiscountAmount;
                 item.Ds_Cost = Math.Round(cost * newQty, 3);
                 item.Product_CostPrice = Math.Round(cost * newQty, 3);
                 item.Ds_InvoiceNo = invoiceNo;
                 item.Ds_Cashier = cashier;
                 item.Ds_Zno = shiftNo;
             }
                 );
            }
            else
            {

                // 3. Agar naya item hai, toh Max Sno nikal kar Insert karein
                //int? max = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                //    .GetListParameter(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
                //    .Max(u => (int?)u.Sno);

                var listitem = new POS_TempDayTran();
                listitem.Sno = (max ?? 0) + 1;
                listitem.Ds_Qty = Convert.ToDouble(qty);
                listitem.Ds_PName = result.Product_NameArb ?? "";
                listitem.Ds_PnameEng = result.Product_NameEng ?? "";
                listitem.Ds_ProdID = result.Product_No ?? "";
                listitem.Ds_BarCode = result.BarCode ?? code;
                listitem.Ds_Rate = rate;
                listitem.Ds_Total = total;
                listitem.Ds_CustCode = custCode;
                listitem.Ds_Cost = totalCost;
                listitem.Product_CostPrice = totalCost;
                listitem.Ds_InvoiceNo = invoiceNo;
                listitem.Ds_PosNo = posNo;
                listitem.Ds_Cashier = cashier;
                listitem.Transfer_State = 0;
                listitem.group_code = result.Product_Group;
                listitem.Ds_Zno = shiftNo;
                listitem.Ds_Zflag = 0;
                listitem.tran_tr = 0;
                listitem.Store_No = storeNo.Trim();
                listitem.UOM_ID = result.UnitID;
                listitem.Packing = result.Packing == null ? "" : result.Packing.ToString();
                listitem.SUPP_CODE = result.SUPP_CODE ?? "";
                listitem.SUPP_NAME = !string.IsNullOrWhiteSpace(result.SUPP_NAME) ? result.SUPP_NAME : (result.SUPP_NAME_ENG ?? "");

                _unitOfWork.GetRepositoryInstance<POS_TempDayTran>().Insert(listitem);
            }


            return CartJson(true, "");

            //var listitem = new POS_TempDayTran();
            //listitem.Sno = (max ?? 0) + 1;
            //listitem.Ds_Qty = Convert.ToDouble(qty);
            //listitem.Ds_PName = result.Product_NameArb ?? "";
            //listitem.Ds_PnameEng = result.Product_NameEng ?? "";
            //listitem.Ds_ProdID = result.Product_No ?? "";
            //listitem.Ds_BarCode = result.BarCode ?? code;
            //listitem.Ds_Rate = rate;
            //listitem.Ds_Total = total;
            //listitem.Ds_CustCode = custCode;
            //listitem.Ds_Cost = totalCost;
            //listitem.Product_CostPrice = totalCost;
            //listitem.Ds_InvoiceNo = invoiceNo;
            //listitem.Ds_PosNo = posNo;
            //listitem.Ds_Cashier = cashier;
            //listitem.Transfer_State = 0;
            //listitem.group_code = result.Product_Group;
            //listitem.Ds_Zno = shiftNo;
            //listitem.Ds_Zflag = 0;
            //listitem.tran_tr = 0;
            //listitem.Store_No = storeNo.Trim();
            //listitem.UOM_ID = result.UnitID;
            //listitem.Packing = result.Packing == null ? "" : result.Packing.ToString();
            //listitem.SUPP_CODE = result.SUPP_CODE ?? "";
            //listitem.SUPP_NAME = !string.IsNullOrWhiteSpace(result.SUPP_NAME) ? result.SUPP_NAME : (result.SUPP_NAME_ENG ?? "");

            //_unitOfWork.GetRepositoryInstance<POS_TempDayTran>().Insert(listitem);
            //return CartJson(true, "");
        }

        [HttpPost]
        public JsonResult ChangeTempQty(int sno, decimal step)
        {
            string storeNo = GetStoreNo();
            short posNo = GetPosNo();

            var item = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x => x.Store_No == storeNo && x.Ds_PosNo == posNo && x.Sno == sno)
                .FirstOrDefault();

            if (item == null)
                return CartJson(false, "Item Not Found");

            decimal oldQty = ToDecimal(item.Ds_Qty);
            decimal newQty = oldQty + step;

            if (newQty <= 0)
                return RemoveTempItem(sno);

            if (step > 0)
            {
                decimal availableStock =
                    db.Database.SqlQuery<decimal>(@"
            SELECT CAST(
                ISNULL(SUM(ISNULL(StockQty, 0)), 0)
                AS DECIMAL(18,3)
            )
            FROM dbo.vw_InventoryAvailableByUom
            WHERE LTRIM(RTRIM(ISNULL(Store_Code, ''))) = @StoreNo
              AND LTRIM(RTRIM(ISNULL(ItemCode, ''))) = @ItemCode
              AND ISNULL(uomid, 0) = @UomId",
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter(
                            "@ItemCode",
                            (item.Ds_BarCode ?? "").Trim()
                        ),
                        new SqlParameter(
                            "@UomId",
                            item.UOM_ID ?? 0
                        )
                    ).FirstOrDefault();

                if (availableStock < newQty)
                {
                    return CartJson(
                        false,
                        "Not Enough Stock. Available: " +
                        availableStock.ToString(
                            "0.###",
                            CultureInfo.InvariantCulture
                        )
                    );
                }
            }

            decimal rate = ToDecimal(item.Ds_Rate);
            decimal oldCost = ToDecimal(item.Ds_Cost);
            decimal unitCost = oldQty > 0 ? oldCost / oldQty : 0;
            decimal gross = Math.Round(rate * newQty, 3);
            decimal lineDiscount = CalculateItemDiscount(gross, item.ItemDiscountMode ?? "A", item.ItemDiscountValue ?? 0);
            decimal discountValue = item.ItemDiscountMode == "P" ? (item.ItemDiscountValue ?? 0) : lineDiscount;

            db.Database.ExecuteSqlCommand(@"
                UPDATE POS_TempDayTran
                   SET Ds_Qty = @Qty,
                       Ds_Total = @Total,
                       ItemDiscountAmount = @ItemDiscount,
                       ItemDiscountValue = @DiscountValue,
                       Ds_Cost = @Cost,
                       Product_CostPrice = @Cost
                 WHERE Store_No = @StoreNo
                   AND Ds_PosNo = @PosNo
                   AND Sno = @Sno",
                new SqlParameter("@Qty", Convert.ToDouble(newQty)),
                new SqlParameter("@Total", gross - lineDiscount),
                new SqlParameter("@ItemDiscount", lineDiscount),
                new SqlParameter("@DiscountValue", discountValue),
                new SqlParameter("@Cost", Math.Round(unitCost * newQty, 3)),
                new SqlParameter("@StoreNo", storeNo),
                new SqlParameter("@PosNo", posNo),
                new SqlParameter("@Sno", sno));

            item.Ds_Qty = Convert.ToDouble(newQty);
            item.Ds_Total = gross - lineDiscount;
            return CartJson(true, "");
        }

        [HttpPost]
        public JsonResult RemoveTempItem(int sno)
        {
            string storeNo = GetStoreNo();
            short posNo = GetPosNo();

            db.Database.ExecuteSqlCommand(@"
                DELETE FROM POS_TempDayTran
                 WHERE Store_No = @StoreNo
                   AND Ds_PosNo = @PosNo
                   AND Sno = @Sno",
                new SqlParameter("@StoreNo", storeNo),
                new SqlParameter("@PosNo", posNo),
                new SqlParameter("@Sno", sno));

            ReorderTempSno(storeNo, posNo);
            return CartJson(true, "");
        }

        private bool CreditSalesEnabled(string storeNo)
        {
            // Credit invoices require an Accounts receivable entry.
            if (POS.Services.PausedAccountsPosting.IsPaused) return false;

            if (db.Database.SqlQuery<int>("SELECT CASE WHEN COL_LENGTH(N'dbo.ACC_SalesPostingSetup',N'CreditSalesEnabled') IS NULL OR COL_LENGTH(N'dbo.ACC_CustomerLedger',N'CustomerId') IS NULL THEN 0 ELSE 1 END").Single()==0) return false;
            return db.Database.SqlQuery<int>(@"SELECT COUNT(*) FROM dbo.ACC_SalesPostingSetup s
                WHERE s.CompanyId=(SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@store ORDER BY id)
                  AND s.IsEnabled=1 AND s.CreditSalesEnabled=1",new SqlParameter("@store",storeNo)).Single()==1;
        }
        private const string CreditCustomerSql = @" FROM dbo.ACC_CustomerProfile p
            JOIN dbo.ACC_CustomerLedger m ON m.CompanyId=p.CompanyId AND m.AccountId=p.AccountId
            JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
            JOIN dbo.POS_ShareHolder h ON h.id=m.CustomerId
            WHERE h.Custno>0 AND NULLIF(LTRIM(RTRIM(h.CustomerName)),N'') IS NOT NULL AND NULLIF(LTRIM(RTRIM(h.MobileNo)),N'') IS NOT NULL AND a.CompanyId=(SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@store ORDER BY id)
              AND a.IsActive=1 AND a.IsGroup=0 AND a.IsControl=0 AND a.AccountType='Asset' AND a.CashBankType='None'
              AND p.PaymentDays BETWEEN 0 AND 3650
              AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount s WHERE s.CompanyId=a.CompanyId AND s.AccountId=a.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.ACC_InventoryPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)";
        public sealed class CreditCustomerRow
        {
            public int CustomerNo { get; set; }
            public string MobileNo { get; set; }
            public int Id { get; set; }
            public string Code { get; set; }
            public string NameEn { get; set; }
            public string NameAr { get; set; }
            public int PaymentDays { get; set; }
        }
        [HttpGet]
        public JsonResult SearchCreditCustomers(string q,string field=null)
        {
            if (Session["UserName"]==null || !ModuleAccess.Has(HttpContext,PosModule.TouchPos) || !CreditSalesEnabled(GetStoreNo()))
                return Json(new { success=false },JsonRequestBehavior.AllowGet);
            q=(q??"").Trim();
            if(q.Length<1 || q.Length>100) return Json(new { success=false },JsonRequestBehavior.AllowGet);
            field=(field??"").Trim().ToLowerInvariant();
            if(field!="number" && field!="mobile" && field!="name") field="all";
            var rows=db.Database.SqlQuery<CreditCustomerRow>("SELECT TOP (50) a.Id,a.Code,h.CustomerName AS NameEn,h.CustomerName AS NameAr,p.PaymentDays,h.Custno AS CustomerNo,h.MobileNo"+CreditCustomerSql+
                " AND ((@field IN ('number','all') AND CHARINDEX(@q,CONVERT(nvarchar(20),h.Custno))>0) OR (@field IN ('number','mobile','all') AND CHARINDEX(@q,h.MobileNo)>0) OR (@field IN ('name','all') AND CHARINDEX(@q,h.CustomerName)>0)) ORDER BY CASE WHEN CONVERT(nvarchar(20),h.Custno)=@q OR h.MobileNo=@q OR h.CustomerName=@q THEN 0 ELSE 1 END,h.Custno,a.Id",
                new SqlParameter("@store",GetStoreNo()),new SqlParameter("@q",q),new SqlParameter("@field",field)).ToList();
            Response.Cache.SetNoStore();
            return Json(new { success=true, rows },JsonRequestBehavior.AllowGet);
        }

        public sealed class CreditStatusRow
        {
            public decimal CreditLimit { get; set; }
            public decimal NetLedger { get; set; }
            public decimal GrossOutstanding { get; set; }
            public decimal Exposure { get; set; }
            public decimal Overdue { get; set; }
            public decimal AvailableCredit { get; set; }
            public bool EnforceCreditLimit { get; set; }
            public bool BlockOverdueCreditSales { get; set; }
        }
        [HttpGet]
        public JsonResult CreditCustomerStatus(int accountId)
        {
            if (Session["UserName"]==null || accountId<=0 || !ModuleAccess.Has(HttpContext,PosModule.TouchPos) || !CreditSalesEnabled(GetStoreNo()))
                return Json(new { success=false },JsonRequestBehavior.AllowGet);
            var customer=db.Database.SqlQuery<CreditCustomerRow>("SELECT a.Id,a.Code,h.CustomerName AS NameEn,h.CustomerName AS NameAr,p.PaymentDays,h.Custno AS CustomerNo,h.MobileNo"+CreditCustomerSql+" AND a.Id=@account",
                new SqlParameter("@store",GetStoreNo()),new SqlParameter("@account",accountId)).SingleOrDefault();
            if(customer==null) return Json(new { success=false },JsonRequestBehavior.AllowGet);
            var status=db.Database.SqlQuery<CreditStatusRow>(@"SELECT x.* FROM (SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@store ORDER BY id) c CROSS APPLY dbo.fn_ARCreditStatus(c.id,@account,@date) x",
                new SqlParameter("@store",GetStoreNo()),new SqlParameter("@account",accountId),new SqlParameter("@date",SqlDbType.Date){Value=DateTime.Today}).SingleOrDefault();
            Response.Cache.SetNoStore();
            return Json(new { success=status!=null, status },JsonRequestBehavior.AllowGet);
        }

        [HttpPost]
        public JsonResult SaveTouchPayment(TouchPaymentRequest formdata)
        {
            if (Session["UserName"] == null)
            {
                return Json(new
                {
                    success = false,
                    message = "Session expired. Please login again."
                });
            }

            if (formdata == null)
            {
                return Json(new
                {
                    success = false,
                    message = "Invalid payment data."
                });
            }

            string storeNo = GetStoreNo();

            short posNo = GetPosNo();
            string cashier = GetUserName();

            if (string.IsNullOrWhiteSpace(storeNo))
            {
                return Json(new
                {
                    success = false,
                    message = "Store code was not found in session."
                });
            }

            string storeName = db.Database.SqlQuery<string>(@"
    SELECT TOP 1 ISNULL(Store_Name, '')
    FROM POS_Stores_definition
    WHERE LTRIM(RTRIM(Store_Code)) = @StoreNo",
                new SqlParameter("@StoreNo", storeNo)
            ).FirstOrDefault();

            storeName = (storeName ?? "").Trim();

            if (string.IsNullOrWhiteSpace(storeName))
            {
                return Json(new
                {
                    success = false,
                    message = "Store name was not found for Store " + storeNo + "."
                });
            }
            //short posNo = GetPosNo();
            //string cashier = GetUserName();

            int invoiceNo = formdata.Ds_InvoiceNo;
            if (posNo <= 0 || invoiceNo <= 0)
                return Json(new { success = false, message = IsArabicLanguage()
                    ? "رقم الفاتورة أو الجهاز غير صالح. حدّث الشاشة قبل الدفع."
                    : "Invalid invoice or POS number. Refresh the screen before payment." });

            int shiftNo = formdata.Ds_Shift > 0
                ? formdata.Ds_Shift
                : GetShiftNo(storeNo, posNo);

            var tempRows = _unitOfWork
                .GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x =>
                    x.Store_No == storeNo.Trim() &&
                    x.Ds_PosNo == posNo)
                .ToList();

            if (tempRows.Count == 0)
            {
                return Json(new
                {
                    success = false,
                    message = "No item selected."
                });
            }

            decimal grossSubtotal = tempRows.Sum(x => Math.Round(ToDecimal(x.Ds_Rate) * ToDecimal(x.Ds_Qty), 3));
            bool itemDiscountAllowed = IsItemDiscountAllowed(storeNo, posNo);
            foreach (var row in tempRows)
            {
                decimal gross = Math.Round(ToDecimal(row.Ds_Rate) * ToDecimal(row.Ds_Qty), 3);
                decimal itemDiscount = row.ItemDiscountAmount ?? 0;
                // Legacy rows without item discounts retain their existing save behavior.
                if (row.ItemDiscountMode == null && (row.ItemDiscountValue ?? 0) == 0 && itemDiscount == 0)
                    continue;
                if (itemDiscount < 0 || (gross >= 0 && itemDiscount > gross) ||
                    (!itemDiscountAllowed && itemDiscount > 0))
                    return Json(new { success=false, message="Item discount is invalid or disabled. Reload the cart and remove the discounted item or enable the setting." });
                if (row.ItemDiscountMode != "A" && row.ItemDiscountMode != "P")
                    return Json(new { success=false, message="Invalid item discount mode. Reload the cart." });
                if (row.ItemDiscountValue < 0 || (row.ItemDiscountMode == "P" && row.ItemDiscountValue > 100) ||
                    itemDiscount != CalculateItemDiscount(gross, row.ItemDiscountMode ?? "A", row.ItemDiscountValue ?? 0) ||
                    ToDecimal(row.Ds_Total) != gross - itemDiscount)
                    return Json(new { success=false, message="Cart amounts changed. Reload the cart before payment." });
            }
            decimal subTotal = tempRows.Sum(x => ToDecimal(x.Ds_Total));

            decimal discount = Math.Round(formdata.Discount, 3);

            if (discount < 0 || discount > subTotal)
                return Json(new { success = false, message = "Discount amount must be between zero and the item subtotal (100%)." });

            decimal deliveryCharges =
        Math.Round(
        formdata.DeliveryCharges,
        3
         );

            if (deliveryCharges < 0)
            {
                deliveryCharges = 0;
            }

            //decimal grandTotal = Math.Round(subTotal - discount, 3);
            decimal grandTotal = Math.Round((subTotal - discount) + deliveryCharges, 3);

            //29/07/2026--fix again check data 
            if (Math.Round(formdata.Ds_Total, 3) != grandTotal)
                return Json(new { success = false, message = "Sale amount mismatch. Please refresh and try again." });


            //decimal grandTotal = Math.Round((formdata.Ds_Total, 3);

            // This is read from the current store/POS setup, never trusted from the browser.
            bool allowFullDiscount = IsFullDiscountAllowed(storeNo, posNo);
            if (grossSubtotal > 0 && discount == subTotal && !allowFullDiscount)
                return Json(new { success = false, message = "Full discount is not allowed for this POS. Set Allow Full Discount to Y in Company Info." });
            bool fullDiscountSale = allowFullDiscount && grossSubtotal > 0 && discount == subTotal && grandTotal == 0;
            if (grandTotal < 0 || (grandTotal == 0 && !fullDiscountSale))
            {
                return Json(new
                {
                    success = false,
                    message = "Zero payable is allowed only when the item subtotal is fully discounted."
                });
            }

            

            bool isCash = formdata.PaymentTypeId == 1;
            bool isCard = formdata.PaymentTypeId == 2;
            bool isSplit = formdata.PaymentTypeId == 3;
            bool isLink = formdata.PaymentTypeId == 4;
            bool isCredit = formdata.PaymentTypeId == 5;
            if (isCredit && (!ModuleAccess.Has(HttpContext,PosModule.TouchPos) || !CreditSalesEnabled(storeNo) || formdata.CreditAccountId<=0 || fullDiscountSale))
                return Json(new {success=false,message="Credit sale is disabled or customer/amount is invalid."});

            if (!isCash && !isCard && !isSplit && !isLink && !isCredit)
            {
                return Json(new
                {
                    success = false,
                    message = "Invalid payment type."
                });
            }

            decimal cashReceived = 0;
            decimal cashApplied = 0;
            decimal cardAmount = 0;
            decimal linkAmount = 0;
            decimal changeAmount = 0;

            if (fullDiscountSale)
            {
                // No money is collected for a fully discounted invoice. Stock still posts normally.
                isCash = true;
                isCard = false;
                isSplit = false;
                isLink = false;
            }
            else if (isCredit)
            {
                try
                {
                    var cookie=Request.Cookies[System.Web.Helpers.AntiForgeryConfig.CookieName];
                    System.Web.Helpers.AntiForgery.Validate(cookie==null?null:cookie.Value,Request.Headers["X-Credit-AntiForgery"]);
                }
                catch(Exception)
                {
                    return Json(new {success=false,message="Credit sale security token expired. Refresh the POS screen."});
                }
                if(formdata.Ds_Cash!=0 || formdata.Ds_Knet!=0 || formdata.Ds_Change!=0)
                    return Json(new {success=false,message="Credit sales cannot include a cash/card tender."});
            }
            else if (isCash)
            {
                cashReceived = Math.Round(formdata.Ds_Cash, 3);

                if (cashReceived <= 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Enter cash amount."
                    });
                }

                if (cashReceived < grandTotal)
                {
                    return Json(new
                    {
                        success = false,
                        message =
                            "Cash amount cannot be less than payable amount. Remaining: " +
                            Math.Round(grandTotal - cashReceived, 3)
                                .ToString("0.000", CultureInfo.InvariantCulture)
                    });
                }

                cashApplied = grandTotal;

                changeAmount = Math.Round(
                    cashReceived - grandTotal,
                    3
                );
            }
            else if (isLink)
            {
                // LINK is a full non-cash payment. It never contributes to Cash/Knet or Split.
                linkAmount = grandTotal;
            }
            else if (isCard)
            {
                cashReceived = 0;
                cashApplied = 0;
                cardAmount = grandTotal;
                changeAmount = 0;
            }
            else
            {
                // SPLIT PAYMENT
                cashReceived = Math.Round(formdata.Ds_Cash, 3);
                cardAmount = Math.Round(formdata.Ds_Knet, 3);

              
                if (cardAmount <= 0 || cardAmount >= grandTotal)
                {
                    return Json(new
                    {
                        success = false,
                        message =
                            "For split payment, Card / WAMD amount must be greater than zero " +
                            "and less than total payable."
                    });
                }

                decimal cashRequired = Math.Round(
                    grandTotal - cardAmount,
                    3
                );

                if (cashReceived <= 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Enter cash amount."
                    });
                }

                if (cashReceived < cashRequired)
                {
                    return Json(new
                    {
                        success = false,
                        message =
                            "Cash amount is less than remaining amount. Remaining: " +
                            Math.Round(cashRequired - cashReceived, 3)
                                .ToString("0.000", CultureInfo.InvariantCulture)
                    });
                }

                cashApplied = cashRequired;

                changeAmount = Math.Round(
                    cashReceived - cashRequired,
                    3
                );
            }

            string payMode = isCredit ? "CREDIT" : isSplit
                ? "SPLIT"
                : isCard
                    ? "KNET"
                    : isLink ? "LINK" : "CASH";

            string payMode2 = cardAmount > 0
                ? "KNET"
                : isLink ? "LINK" : "";

            int custCode = formdata.Ds_CustCode;
            string custName = formdata.Ds_CustName ?? "";
            string mobileNo = formdata.MobileNo ?? "";
            decimal custBalance = formdata.Ds_CustBalance;

            POS_ShareHolder custDetails = null;

            if (isCredit)
            {
                // Ignore client-supplied customer identity; resolve the linked POS customer inside the credit-sale transaction.
                custCode=0; custName=""; mobileNo=""; custBalance=0;
            }
            else if (custCode > 0 || !string.IsNullOrWhiteSpace(mobileNo))
            {
                string custCodeText = custCode.ToString();

                custDetails = _unitOfWork
                    .GetRepositoryInstance<POS_ShareHolder>()
                    .GetListParameter(x =>
                        x.Custno == custCode ||
                        x.MobileNo == custCodeText ||
                        x.MobileNo == mobileNo)
                    .FirstOrDefault();

                if (custDetails != null)
                {
                    custCode = custDetails.Custno ?? 0;

                    custName = !string.IsNullOrWhiteSpace(custDetails.CustomerName)
                        ? custDetails.CustomerName
                        : custName;

                    mobileNo = !string.IsNullOrWhiteSpace(custDetails.MobileNo)
                        ? custDetails.MobileNo
                        : mobileNo;

                    custBalance = ToDecimal(custDetails.Purchaseamt);
                }
                else if (!string.IsNullOrWhiteSpace(custName) ||
                         !string.IsNullOrWhiteSpace(mobileNo))
                {
                    if (custCode <= 0 ||
                        (!string.IsNullOrWhiteSpace(mobileNo) &&
                         custCode.ToString() == mobileNo))
                    {
                        int maxCustNo =
                            db.POS_ShareHolder.Max(x => (int?)x.Custno) ?? 0;

                        custCode = maxCustNo + 1;
                    }
                }
            }
            else
            {
                custCode = 0;
                custName = "";
                mobileNo = "";
                custBalance = 0;
            }

            DateTime now = DateTime.Now;

            string time = now.ToString(
                "HH:mm:ss",
                CultureInfo.InvariantCulture
            );

            string date = now.ToString(
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture
            );

            int dateNo = int.Parse(
                now.ToString(
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture
                )
            );

            using (var tran =
                db.Database.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    db.Database.CommandTimeout = 90;
                    if (isCredit)
                    {
                        // Same lock order as posting: inventory first, then accounting company.
                        db.Database.ExecuteSqlCommand("EXEC dbo.usp_InventoryBegin;");
                        var lockResult=db.Database.SqlQuery<int>(@"DECLARE @c int=(SELECT TOP (1) id FROM dbo.POS_AppCompany WHERE Store_Code=@store ORDER BY id), @r int;
                            DECLARE @resource nvarchar(255)=CONCAT(N'Accounts:',@c);
                            EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
                            SELECT @r;",new SqlParameter("@store",storeNo)).Single();
                        if(lockResult<0) return Json(new {success=false,message="Customer accounting is busy. Please retry."});
                        var customer=db.Database.SqlQuery<CreditCustomerRow>("SELECT a.Id,a.Code,h.CustomerName AS NameEn,h.CustomerName AS NameAr,p.PaymentDays,h.Custno AS CustomerNo,h.MobileNo"+CreditCustomerSql+" AND a.Id=@account",
                            new SqlParameter("@store",storeNo),new SqlParameter("@account",formdata.CreditAccountId)).SingleOrDefault();
                        if(customer==null) return Json(new {success=false,message="Select a registered active credit customer."});
                        custName=IsArabicLanguage()?customer.NameAr:customer.NameEn;
                        if(string.IsNullOrWhiteSpace(custName)) custName=customer.Code;
                        custCode=customer.CustomerNo; mobileNo=customer.MobileNo; custBalance=0;
                    }

                    // Keep the duplicate check and invoice insert in the same transaction.
                    if (db.POS_DayMast.Any(x => x.Store_No == storeNo &&
                        x.Ds_PosNo == posNo && x.Ds_InvoiceNo == invoiceNo))
                        return Json(new { success = false, message = IsArabicLanguage()
                            ? "تم حفظ هذه الفاتورة مسبقاً. تحقق من سجل الفواتير قبل إعادة المحاولة."
                            : "Invoice already posted. Check invoice history before retrying." });

                    if (db.Database.SqlQuery<int>(StorePackingSql.UnavailableCart,
                        StorePackingSql.StoreParameter(storeNo), new SqlParameter("@pos", posNo)).Any())
                        return Json(new { success = false, message = IsArabicLanguage()
                            ? "أحد أصناف السلة غير متاح لهذا المخزن. احذف الصنف ثم أعد المحاولة."
                            : "An item in the cart is no longer available for this store. Remove it and retry." });

                    //string stockError = db.Database.SqlQuery<string>(@"SELECT TOP 1 'Not Enough Stock for Item ' + T.ItemCode + '. Available: ' + CONVERT(varchar(30),CAST(ISNULL(S.AvailableQty,0) AS decimal(18,3))) + ', Required: ' + CONVERT(varchar(30),CAST(T.RequiredQty AS decimal(18,3))) FROM (SELECT LTRIM(RTRIM(ISNULL(Ds_BarCode,''))) ItemCode,ISNULL(UOM_ID,0) UomId,SUM(ABS(CAST(ISNULL(Ds_Qty,0) AS decimal(18,3)))) RequiredQty FROM dbo.POS_TempDayTran WHERE LTRIM(RTRIM(ISNULL(Store_No,'')))=@StoreNo AND ISNULL(Ds_PosNo,0)=@PosNo AND ISNULL(Ds_Rate,0)>=0 GROUP BY LTRIM(RTRIM(ISNULL(Ds_BarCode,''))),ISNULL(UOM_ID,0)) T OUTER APPLY (SELECT SUM(CAST(ISNULL(StockQty,0) AS decimal(18,3))) AvailableQty FROM dbo.POS_Stock WHERE LTRIM(RTRIM(ISNULL(Store_Code,'')))=@StoreNo AND LTRIM(RTRIM(ISNULL(ItemCode,'')))=T.ItemCode AND ISNULL(uomid,0)=T.UomId) S WHERE EXISTS (SELECT 1 FROM dbo.POS_AppSetup WHERE LTRIM(RTRIM(ISNULL(store_code,'')))=@StoreNo AND ISNULL(PosNo,0)=@PosNo AND UPPER(LTRIM(RTRIM(ISNULL(Stock,''))))='Y') AND ISNULL(S.AvailableQty,0)<T.RequiredQty", new SqlParameter("@StoreNo", storeNo.Trim()), new SqlParameter("@PosNo", posNo)).FirstOrDefault();

                    if (!isCredit) db.Database.ExecuteSqlCommand("EXEC dbo.usp_InventoryBegin;");

                    string stockError = db.Database.SqlQuery<string>(@"
;WITH Cart AS
(
    SELECT T.Ds_BarCode, T.Ds_ProdID,
        ABS(CONVERT(decimal(18,6),ISNULL(T.Ds_Qty,0))) Qty,
        M.Product_No, M.FactorToBase
    FROM dbo.POS_TempDayTran T
    LEFT JOIN dbo.POS_InventoryUnitMap M
        ON M.Barcode=LTRIM(RTRIM(T.Ds_BarCode))
        AND M.UOM_ID=T.UOM_ID
        AND M.Product_No=LTRIM(RTRIM(T.Ds_ProdID))
    WHERE LTRIM(RTRIM(T.Store_No))=@StoreNo
    AND T.Ds_PosNo=@PosNo AND ISNULL(T.Ds_Rate,0)>=0
AND T.Ds_PosNo=@PosNo AND ISNULL(T.Ds_Rate,0)>=0 AND ISNULL(T.Ds_ProdID,N'')<>N'0'
), Required AS
(
    SELECT Product_No,SUM(Qty*FactorToBase) RequiredBaseQty
    FROM Cart WHERE Product_No IS NOT NULL GROUP BY Product_No
), Errors AS
(
    SELECT 0 Priority,CAST(N'Invalid inventory conversion for barcode '
        +ISNULL(Ds_BarCode,N'') AS nvarchar(4000)) Message
    FROM Cart WHERE Product_No IS NULL
    UNION ALL
    SELECT 1,CAST(N'Not enough base-unit stock for product '+R.Product_No
        +N'. Available: '+CONVERT(nvarchar(40),ISNULL(B.BaseStockQty,0))
        +N'. Required: '+CONVERT(nvarchar(40),R.RequiredBaseQty)
        AS nvarchar(4000))
    FROM Required R
    LEFT JOIN dbo.vw_InventoryBaseBalance B
        ON B.Product_No=R.Product_No
       AND LTRIM(RTRIM(B.Store_Code))=@StoreNo
    WHERE ISNULL(B.BaseStockQty,0)<R.RequiredBaseQty
      AND EXISTS (SELECT 1 FROM dbo.POS_AppSetup A
          WHERE LTRIM(RTRIM(A.store_code))=@StoreNo AND A.PosNo=@PosNo
            AND UPPER(LTRIM(RTRIM(A.Stock)))='Y')
)
SELECT TOP(1) Message FROM Errors ORDER BY Priority;",
new SqlParameter("@StoreNo", storeNo.Trim()),
new SqlParameter("@PosNo", posNo)).FirstOrDefault();

                    if (!string.IsNullOrWhiteSpace(stockError))
                        return Json(new { success = false, message = stockError });

                    db.Database.ExecuteSqlCommand(@"
                UPDATE POS_TempDayTran
                   SET Ds_InvoiceNo = @InvoiceNo,
                       Ds_CustCode = @CustCode,
                       Ds_Cashier = @Cashier,
                       Ds_Zno = @ShiftNo
                 WHERE Store_No = @StoreNo
                   AND Ds_PosNo = @PosNo",
                        new SqlParameter("@InvoiceNo", invoiceNo),
                        new SqlParameter("@CustCode", custCode),
                        new SqlParameter("@Cashier", cashier),
                        new SqlParameter("@ShiftNo", shiftNo),
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@PosNo", posNo)
                    );

                    db.Database.ExecuteSqlCommand(@"
                INSERT INTO POS_DayTran
                (
                    Sno,
                    Ds_PosNo,
                    Ds_InvoiceNo,
                    Ds_Rate,
                    Ds_Qty,
                    Ds_Total,
                    Ds_Cashier,
                    Ds_BarCode,
                    Ds_ProdID,
                    Transfer_State,
                    sup_no,
                    group_code,
                    Ds_PName,
                    ProfitPer,
                    Ds_CustCode,
                    Ds_Zno,
                    Ds_Zflag,
                    tran_tr,
                    Ds_Cost,
                    IUC_ID,
                    Store_No,
                    UOM_ID,
                    Packing,
                    SUPP_CODE,
                    SUPP_NAME,
                    Product_CostPrice,
                    Ds_PnameEng,
                    Ds_Date,
                    Ds_Time,
                    Ds_DateNo,
                    Ds_RetFlag, ItemDiscountMode, ItemDiscountValue, ItemDiscountAmount
                )
                SELECT
                    Sno,
                    Ds_PosNo,
                    Ds_InvoiceNo,
                    Ds_Rate,
                    Ds_Qty,
                    Ds_Total,
                    Ds_Cashier,
                    Ds_BarCode,
                    Ds_ProdID,
                    Transfer_State,
                    sup_no,
                    group_code,
                    Ds_PName,
                    ProfitPer,
                    Ds_CustCode,
                    Ds_Zno,
                    Ds_Zflag,
                    tran_tr,
                    Ds_Cost,
                    IUC_ID,
                    Store_No,
                    UOM_ID,
                    Packing,
                    SUPP_CODE,
                    SUPP_NAME,
                    Product_CostPrice,
                    Ds_PnameEng,
                    @Date,
                    @Time,
                    @DateNo,
                    0, ItemDiscountMode, ItemDiscountValue, ItemDiscountAmount
                FROM POS_TempDayTran
                WHERE Store_No = @StoreNo
                  AND Ds_PosNo = @PosNo",
                        new SqlParameter("@Date", date),
                        new SqlParameter("@Time", time),
                        new SqlParameter("@DateNo", dateNo),
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@PosNo", posNo)
                    );

                    //if (tempRows.Any(x => ToDecimal(x.Ds_Rate) < 0))
                    //{
                    //    db.Database.ExecuteSqlCommand(@"
                    //INSERT INTO POS_Stock
                    //(
                    //    Doctype,
                    //    ItemCode,
                    //    InvoiceNo,
                    //    Tran_Date,
                    //    uomid,
                    //    SalesReturn,
                    //    StockQty,
                    //    Store_Code,
                    //    Store_Name
                    //)
                    //SELECT
                    //    'Sale Return',
                    //    Ds_BarCode,
                    //    Ds_InvoiceNo,
                    //    @Date,
                    //    UOM_ID,
                    //    Ds_Qty,
                    //    Ds_Qty,
                    //    @StoreNo,
                    //    @StoreName
                    //FROM POS_TempDayTran
                    // WHERE LTRIM(RTRIM(Store_No)) = @StoreNo
                    //  AND Ds_PosNo = @PosNo",
                    //        new SqlParameter("@Date", date),
                    //        new SqlParameter("@StoreNo", storeNo.Trim()),
                    //         new SqlParameter("@StoreNo", storeNo),
                    //         new SqlParameter("@StoreName", storeName),
                    //        new SqlParameter("@PosNo", posNo)
                    //    );
                    //}
                    //else
                    //{
                    //    db.Database.ExecuteSqlCommand(@"
                    //INSERT INTO POS_Stock
                    //(
                    //    Doctype,
                    //    ItemCode,
                    //    InvoiceNo,
                    //    Tran_Date,
                    //    uomid,
                    //    Sales,
                    //    StockQty,
                    //    Store_Code,
                    //    Store_Name

                    //)
                    //SELECT
                    //    'Sale',
                    //    Ds_BarCode,
                    //    Ds_InvoiceNo,
                    //    @Date,
                    //    UOM_ID,
                    //    Ds_Qty,
                    //    -Ds_Qty,
                    //    @StoreNo,
                    //    @StoreName

                    //FROM POS_TempDayTran
                    //WHERE Store_No = @StoreNo
                    //  AND Ds_PosNo = @PosNo",
                    //        new SqlParameter("@Date", date),
                    //        new SqlParameter("@StoreNo", storeNo.Trim()),

                    //       new SqlParameter("@StoreName", storeName),
                    //        new SqlParameter("@PosNo", posNo)
                    //    );
                    //}

                    db.Database.ExecuteSqlCommand(@"
IF EXISTS (SELECT 1 FROM dbo.POS_TempDayTran T
LEFT JOIN dbo.POS_InventoryUnitMap M ON M.Barcode=LTRIM(RTRIM(T.Ds_BarCode)) AND M.UOM_ID=T.UOM_ID AND M.Product_No=LTRIM(RTRIM(T.Ds_ProdID))
LEFT JOIN dbo.POS_InventoryBaseUnit B ON B.Product_No=M.Product_No
WHERE LTRIM(RTRIM(T.Store_No))=@StoreNo AND T.Ds_PosNo=@PosNo AND ISNULL(T.Ds_ProdID,N'')<>N'0' AND (B.Product_No IS NULL OR ISNULL(M.FactorToBase,0)<=0))
    THROW 55006,'Invalid inventory conversion in sale.',1;
DECLARE @StockScope TABLE(Store_Code nvarchar(100),Product_No nvarchar(100));
INSERT INTO dbo.POS_Stock
(Doctype,ItemCode,InvoiceNo,Tran_Date,uomid,
 Sales,SalesReturn,StockQty,Store_Code,Store_Name,InventoryProductNo,InventoryBaseUOM_ID,InventoryFactor,BaseQtyDelta)
OUTPUT inserted.Store_Code,inserted.InventoryProductNo INTO @StockScope
SELECT
 CASE WHEN ISNULL(T.Ds_Rate,0)<0 THEN N'Sale Return' ELSE N'Sale' END,
 T.Ds_BarCode,T.Ds_InvoiceNo,@Date,T.UOM_ID,
 CASE WHEN ISNULL(T.Ds_Rate,0)<0 THEN 0 ELSE ABS(ISNULL(T.Ds_Qty,0)) END,
 CASE WHEN ISNULL(T.Ds_Rate,0)<0 THEN ABS(ISNULL(T.Ds_Qty,0)) ELSE 0 END,
 CASE WHEN ISNULL(T.Ds_Rate,0)<0 THEN ABS(ISNULL(T.Ds_Qty,0))
      ELSE -ABS(ISNULL(T.Ds_Qty,0)) END,
 @StoreNo,@StoreName,
 M.Product_No,B.BaseUOM_ID,M.FactorToBase,CONVERT(decimal(24,6),(CASE WHEN ISNULL(T.Ds_Rate,0)<0 THEN ABS(CONVERT(decimal(18,6),ISNULL(T.Ds_Qty,0))) ELSE -ABS(CONVERT(decimal(18,6),ISNULL(T.Ds_Qty,0))) END)*M.FactorToBase)
FROM dbo.POS_TempDayTran T
JOIN dbo.POS_InventoryUnitMap M ON M.Barcode=LTRIM(RTRIM(T.Ds_BarCode)) AND M.UOM_ID=T.UOM_ID AND M.Product_No=LTRIM(RTRIM(T.Ds_ProdID))
JOIN dbo.POS_InventoryBaseUnit B ON B.Product_No=M.Product_No
WHERE LTRIM(RTRIM(T.Store_No))=@StoreNo AND T.Ds_PosNo=@PosNo AND ISNULL(T.Ds_ProdID,N'')<>N'0';
DECLARE @StockToken uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'InventoryTxnToken'));
INSERT dbo.POS_InventoryChangedScope(Token,Store_Code,Product_No)
SELECT DISTINCT @StockToken,S.Store_Code,S.Product_No FROM @StockScope S
WHERE NOT EXISTS (SELECT 1 FROM dbo.POS_InventoryChangedScope C WHERE C.Token=@StockToken AND C.Store_Code=S.Store_Code AND C.Product_No=S.Product_No);",
new SqlParameter("@Date", date),
new SqlParameter("@StoreNo", storeNo.Trim()),
new SqlParameter("@StoreName", storeName ?? ""),
new SqlParameter("@PosNo", posNo));

                    decimal totalCost =
                        tempRows.Sum(x => ToDecimal(x.Ds_Cost));

                    var dayMast = new POS_DayMast();

                    dayMast.Ds_InvoiceNo = invoiceNo;
                    dayMast.Ds_PosNo = posNo;
                    dayMast.Ds_Cashier = cashier;
                    dayMast.Ds_Date = date;
                    dayMast.Ds_DateNo = dateNo;
                    dayMast.Ds_Time = time;

                    
                    dayMast.Ds_Amount = grandTotal;
                    dayMast.DiscAmt = discount;

                    // Cash amount actually applied against invoice
                    dayMast.Ds_Amount1 = cashApplied;

                    // Existing Knet amount; LINK is saved separately in Ds_Link.
                    dayMast.Ds_Amount2 = cardAmount;
                    dayMast.Ds_Link = linkAmount;

                    dayMast.Ds_PayMode = payMode;
                    dayMast.Ds_PayMode2 = payMode2;

                    
                    dayMast.Ds_PayAmt =
                        Math.Round(cashReceived + cardAmount + linkAmount, 3);

                    dayMast.Ds_Change = changeAmount;

                    // Cash portion retained against invoice
                    dayMast.Ds_Cash = cashApplied;

                    // Card / WAMD portion
                    dayMast.Ds_Knet = cardAmount;

                    dayMast.Ds_Visa = 0;
                    dayMast.Ds_Master = 0;
                    dayMast.Ds_AmEx = 0;
                    dayMast.Ds_Coupon = 0;
                    dayMast.Ds_RetAmt = 0;

                    dayMast.Ds_Shift = shiftNo;
                    dayMast.Ds_ZNo = shiftNo;

                    dayMast.Pre_InvoiceNo =
                        formdata.Pre_InvoiceNo;

                    dayMast.Ds_Barcode =
                        dateNo.ToString(CultureInfo.InvariantCulture) +
                        invoiceNo.ToString(CultureInfo.InvariantCulture);

                    dayMast.Ds_ZFlag = 0;
                    dayMast.Store_No = storeNo.Trim();
                    dayMast.Ds_CustCode = custCode;
                    dayMast.Ds_CustName = custName;
                    dayMast.Ds_CustBalance = custBalance;
                    dayMast.Pre_PosNo = formdata.Pre_PosNo;
                    dayMast.Ds_CostAmount = totalCost;
                    dayMast.Transfer_State = "0";
                    dayMast.Ds_Cancel = 0;
                    dayMast.Navart = 0;

                    db.POS_DayMast.Add(dayMast);
                    db.SaveChanges();

                    db.Database.ExecuteSqlCommand(@"
    UPDATE dbo.POS_DayMast
       SET DeliveryCharges =
           @DeliveryCharges
     WHERE LTRIM(RTRIM(Store_No)) =
           @StoreNo
       AND Ds_PosNo =
           @PosNo
       AND Ds_InvoiceNo =
           @InvoiceNo",
    new SqlParameter(
        "@DeliveryCharges",
        deliveryCharges
    ),
    new SqlParameter(
        "@StoreNo",
        storeNo.Trim()
    ),
    new SqlParameter(
        "@PosNo",
        posNo
    ),
    new SqlParameter(
        "@InvoiceNo",
        invoiceNo
    )
);



                    db.Database.ExecuteSqlCommand(@"
                UPDATE POS_AppSetup
                   SET LastInv = @InvoiceNo
                 WHERE store_code = @StoreNo
                   AND PosNo = @PosNo",
                        new SqlParameter("@InvoiceNo", invoiceNo),
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@PosNo", posNo)
                    );

                    db.Database.ExecuteSqlCommand(@"
                DELETE FROM POS_TempDayTran
                 WHERE Store_No = @StoreNo
                   AND Ds_PosNo = @PosNo",
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@PosNo", posNo)
                    );

                    if (!isCredit && custCode != 0)
                    {
                        decimal shareAmount =
                            custBalance + grandTotal;

                        if (custDetails == null)
                        {
                            db.Database.ExecuteSqlCommand(@"
                        INSERT INTO POS_ShareHolder
                        (
                            Custno,
                            Purchaseamt,
                            CustomerName,
                            MobileNo
                        )
                        VALUES
                        (
                            @CustNo,
                            @Amt,
                            @CustomerName,
                            @MobileNo
                        )",
                                new SqlParameter("@CustNo", custCode),
                                new SqlParameter("@Amt", shareAmount),
                                new SqlParameter(
                                    "@CustomerName",
                                    string.IsNullOrWhiteSpace(custName)
                                        ? (object)DBNull.Value
                                        : custName
                                ),
                                new SqlParameter(
                                    "@MobileNo",
                                    string.IsNullOrWhiteSpace(mobileNo)
                                        ? (object)DBNull.Value
                                        : mobileNo
                                )
                            );
                        }
                        else
                        {
                            db.Database.ExecuteSqlCommand(@"
                        UPDATE POS_ShareHolder
                           SET Purchaseamt = @Amt,
                               CustomerName = CASE WHEN EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CustomerId=POS_ShareHolder.id) THEN CustomerName ELSE
                                   COALESCE(
                                       NULLIF(@CustomerName, ''),
                                       CustomerName
                                   ) END,
                               MobileNo = CASE WHEN EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CustomerId=POS_ShareHolder.id) THEN MobileNo ELSE
                                   COALESCE(
                                       NULLIF(@MobileNo, ''),
                                       MobileNo
                                   ) END
                         WHERE Custno = @CustNo",
                                new SqlParameter("@Amt", shareAmount),
                                new SqlParameter(
                                    "@CustomerName",
                                    custName ?? ""
                                ),
                                new SqlParameter(
                                    "@MobileNo",
                                    mobileNo ?? ""
                                ),
                                new SqlParameter("@CustNo", custCode)
                            );
                        }
                    }
                    db.Database.ExecuteSqlCommand(@"
DECLARE @Enforce bit=CASE WHEN EXISTS(SELECT 1 FROM dbo.POS_AppSetup
WHERE LTRIM(RTRIM(store_code))=@StoreNo AND PosNo=@PosNo
AND UPPER(LTRIM(RTRIM(Stock)))='Y') THEN 1 ELSE 0 END;
EXEC dbo.usp_InventoryAssertChanged @Enforce=@Enforce;",
new SqlParameter("@StoreNo", storeNo.Trim()),
new SqlParameter("@PosNo", posNo));
                    POS.Services.PausedAccountsPosting.AssignSalesFinancialYear(db, storeNo, posNo, invoiceNo);
                    // Automatic Accounts posting is temporarily paused.
                    // if (isCredit)
                    // db.Database.ExecuteSqlCommand(
                    // "EXEC dbo.usp_PostPosSalesAccounting @StoreCode, @PosNo, @InvoiceNo, @IsReturn, @CreditAccountId=@CreditAccountId;",
                    // new SqlParameter("@StoreCode",storeNo),new SqlParameter("@PosNo",posNo),
                    // new SqlParameter("@InvoiceNo",invoiceNo),new SqlParameter("@IsReturn",false),
                    // new SqlParameter("@CreditAccountId",formdata.CreditAccountId));
                    // else
                    // db.Database.ExecuteSqlCommand(
                    // "EXEC dbo.usp_PostPosSalesAccounting @StoreCode, @PosNo, @InvoiceNo, @IsReturn;",
                    // new SqlParameter("@StoreCode", storeNo),
                    // new SqlParameter("@PosNo", posNo),
                    // new SqlParameter("@InvoiceNo", invoiceNo),
                    // new SqlParameter("@IsReturn", false));
                    tran.Commit();

                    //try
                    //{
                    //    PrintInvoice(
                    //        storeNo.Trim(),
                    //        posNo.ToString(CultureInfo.InvariantCulture),
                    //        invoiceNo.ToString(CultureInfo.InvariantCulture)
                    //    );
                    //}


                    try
                    {
                        //string currentLayout = db.Database.SqlQuery<string>(
                        //    "SELECT TOP 1 ISNULL(Layout, 'A5') FROM dbo.POS_AppSetup"
                        //).FirstOrDefault() ?? "A5";

                        //if (!currentLayout.Trim().Equals(
                        //        "A5",
                        //        StringComparison.OrdinalIgnoreCase))
                        //{
                        //    PrintInvoice(
                        //        storeNo.Trim(),
                        //        posNo.ToString(CultureInfo.InvariantCulture),
                        //        invoiceNo.ToString(CultureInfo.InvariantCulture)
                        //    );
                        //}
                    }
                    catch (Exception printEx)  
                    {
                        return Json(new
                        {
                            success = true,
                            printSuccess = false,
                            message =
                                "Sale saved successfully, but invoice print failed: " +
                                printEx.Message,
                            invoiceNo = invoiceNo,
                            payMode = payMode,
                            total = grandTotal,
                            cashReceived = cashReceived,
                            cashApplied = cashApplied,
                            cardAmount = cardAmount,
                            change = changeAmount,
                            invoicePath =
                                Url.Content("~/TempFiles/Invoice.pdf"),
                            a5InvoicePath =
                                Url.Action(
                                    "PrintTouchInvoiceA5",
                                    "Sales",
                                    new
                                    {
                                        storeNo = storeNo.Trim(),
                                        posNo = posNo,
                                        invoiceNo = invoiceNo
                                    }
                                )
                        });
                    }

                    return Json(new
                    {
                        success = true,
                        printSuccess = true,
                        message = "Sale saved successfully",
                        invoiceNo = invoiceNo,
                        payMode = payMode,
                        total = grandTotal,
                        cashReceived = cashReceived,
                        cashApplied = cashApplied,
                        cardAmount = cardAmount,
                        change = changeAmount,
                        invoicePath =
                            Url.Content("~/TempFiles/Invoice.pdf"),
                        a5InvoicePath =
                            Url.Action(
                                "PrintTouchInvoiceA5",
                                "Sales",
                                new
                                {
                                    storeNo = storeNo.Trim(),
                                    posNo = posNo,
                                    invoiceNo = invoiceNo
                                }
                            )
                    });
                }
                catch (Exception ex)
                {
                    tran.Rollback();
                    var creditError=ex.GetBaseException() as SqlException;
                    if(isCredit && creditError!=null && IsArabicLanguage())
                    {
                        if(creditError.Number==51030) return Json(new {success=false,message="التحقق من الائتمان مشغول. حاول مرة أخرى."});
                        if(creditError.Number==51031) return Json(new {success=false,message="حالة ائتمان العميل غير متاحة."});
                        if(creditError.Number==51032) return Json(new {success=false,message="تم تجاوز الحد الائتماني أو أن الحد صفر. راجع حساب العميل."});
                        if(creditError.Number==51033) return Json(new {success=false,message="لدى العميل فواتير متأخرة. خصص المدفوعات قبل البيع الآجل."});
                    }
                    return Json(new
                    {
                        success = false,
                        message = ex.GetBaseException().Message
                    });
                }
            }
        }


        [HttpGet]
        public ActionResult OpenReceipt(
    string storeno,
    string posno,
    string invno)
        {
            PrintInvoice(storeno, posno, invno);

            return File(
                Server.MapPath("~/TempFiles/Invoice.pdf"),
                "application/pdf"
            );
        }

        [HttpGet]
        public JsonResult GetPrintLayout(string storeNo, short? posNo)
        {
            try
            {
                string layout;

                if (!string.IsNullOrWhiteSpace(storeNo) && posNo.HasValue)
                {
                    layout = db.Database.SqlQuery<string>(
                        @"SELECT TOP 1 ISNULL(Layout, 'A5')
                        FROM dbo.POS_AppSetup WHERE LTRIM(RTRIM(store_code)) = @StoreNo
                    AND PosNo = @PosNo",
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                   new SqlParameter("@PosNo", posNo)
                    ).FirstOrDefault();
                }
                else
                {
                    layout = db.Database.SqlQuery<string>(
                        @"SELECT TOP 1 ISNULL(Layout, 'A5')
                  FROM dbo.POS_AppSetup"
                    ).FirstOrDefault();
                }

                layout = string.IsNullOrWhiteSpace(layout)
                    ? "A5"
                    : layout.Trim();

                return Json(
                    new
                    {
                        success = true,
                        layout = layout
                    },
                    JsonRequestBehavior.AllowGet
                );
            }
            catch (Exception)
            {
                return Json(
                    new
                    {
                        success = false,
                        layout = "A5"
                    },
                    JsonRequestBehavior.AllowGet
                );
            }
        }


        // [HttpPost]
        //    public JsonResult SaveTouchPayment(TouchPaymentRequest formdata)
        //    {
        //        if (Session["UserName"] == null)
        //            return Json(new { success = false, message = "Session expired. Please login again." });

        //        if (formdata == null)
        //            return Json(new { success = false, message = "Invalid payment data" });

        //        string storeNo = GetStoreNo();
        //        short posNo = GetPosNo();
        //        string cashier = GetUserName();
        //        int invoiceNo = formdata.Ds_InvoiceNo > 0 ? formdata.Ds_InvoiceNo : GetInvoiceNo(storeNo, posNo);
        //        int shiftNo = formdata.Ds_Shift > 0 ? formdata.Ds_Shift : GetShiftNo(storeNo, posNo);

        //        var tempRows = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
        //            .GetListParameter(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
        //            .ToList();

        //        if (tempRows.Count == 0)
        //            return Json(new { success = false, message = "No item selected" });

        //        decimal subTotal = tempRows.Sum(x => ToDecimal(x.Ds_Total));
        //        decimal discount = formdata.Discount < 0 ? 0 : formdata.Discount;
        //        if (discount > subTotal) discount = subTotal;

        //        decimal grandTotal = Math.Round(subTotal - discount, 3);
        //        if (grandTotal < 0) grandTotal = 0;

        //        //bool isCard = formdata.PaymentTypeId == 2;
        //        //decimal cashAmount = isCard ? 0 : grandTotal;
        //        //decimal knetAmount = isCard ? grandTotal : 0;
        //        bool isCard = formdata.PaymentTypeId == 2;

        //        decimal cashReceived = 0;
        //        decimal changeAmount = 0;
        //        decimal cashSaleAmount = 0;
        //        decimal knetAmount = 0;

        //        if (isCard)
        //        {
        //            cashReceived = 0;
        //            changeAmount = 0;
        //            cashSaleAmount = 0;
        //            knetAmount = grandTotal;
        //        }
        //        else
        //        {
        //            cashReceived = Math.Round(
        //                formdata.Ds_Cash,
        //                3
        //            );

        //            if (cashReceived <= 0)
        //            {
        //                return Json(new
        //                {
        //                    success = false,
        //                    message = "Enter cash amount."
        //                });
        //            }

        //            if (cashReceived < grandTotal)
        //            {
        //                return Json(new
        //                {
        //                    success = false,
        //                    message =
        //                        "Cash amount cannot be less than payable amount. Remaining: " +
        //                        Math.Round(
        //                            grandTotal - cashReceived,
        //                            3
        //                        ).ToString("0.000")
        //                });
        //            }

        //            changeAmount = Math.Round(
        //                cashReceived - grandTotal,
        //                3
        //            );

        //            cashSaleAmount = grandTotal;
        //        }
        //        string payMode = isCard ? "KNET" : "CASH";

        //        int custCode = formdata.Ds_CustCode;
        //        string custName = formdata.Ds_CustName ?? "";
        //        string mobileNo = formdata.MobileNo ?? "";
        //        decimal custBalance = formdata.Ds_CustBalance;

        //        POS_ShareHolder custDetails = null;
        //        if (custCode > 0 || !string.IsNullOrWhiteSpace(mobileNo))
        //        {
        //            string custCodeText = custCode.ToString();
        //            custDetails = _unitOfWork.GetRepositoryInstance<POS_ShareHolder>()
        //                .GetListParameter(x => x.Custno == custCode || x.MobileNo == custCodeText || x.MobileNo == mobileNo)
        //                .FirstOrDefault();

        //            if (custDetails != null)
        //            {
        //                custCode = custDetails.Custno ?? 0;
        //                custName = !string.IsNullOrWhiteSpace(custDetails.CustomerName) ? custDetails.CustomerName : custName;
        //                mobileNo = !string.IsNullOrWhiteSpace(custDetails.MobileNo) ? custDetails.MobileNo : mobileNo;
        //                custBalance = ToDecimal(custDetails.Purchaseamt);
        //            }
        //            else if (!string.IsNullOrWhiteSpace(custName) || !string.IsNullOrWhiteSpace(mobileNo))
        //            {
        //                // New customer entered from Touch POS. If only mobile was typed as customer no,
        //                // give a new Custno; otherwise keep the entered customer number.
        //                if (custCode <= 0 || (!string.IsNullOrWhiteSpace(mobileNo) && custCode.ToString() == mobileNo))
        //                {
        //                    int maxCustNo = db.POS_ShareHolder.Max(x => (int?)x.Custno) ?? 0;
        //                    custCode = maxCustNo + 1;
        //                }
        //            }
        //        }
        //        else
        //        {
        //            custCode = 0;
        //            custName = "";
        //            mobileNo = "";
        //            custBalance = 0;
        //        }

        //        DateTime now = DateTime.Now;
        //        string time = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        //        string date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        //        int dateNo = int.Parse(now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

        //        using (var tran = db.Database.BeginTransaction(IsolationLevel.Serializable))
        //        {
        //            try
        //            {
        //                db.Database.CommandTimeout = 90;

        //                db.Database.ExecuteSqlCommand(@"
        //                    UPDATE POS_TempDayTran
        //                       SET Ds_InvoiceNo = @InvoiceNo,
        //                           Ds_CustCode = @CustCode,
        //                           Ds_Cashier = @Cashier,
        //                           Ds_Zno = @ShiftNo
        //                     WHERE Store_No = @StoreNo
        //                       AND Ds_PosNo = @PosNo",
        //                    new SqlParameter("@InvoiceNo", invoiceNo),
        //                    new SqlParameter("@CustCode", custCode),
        //                    new SqlParameter("@Cashier", cashier),
        //                    new SqlParameter("@ShiftNo", shiftNo),
        //                    new SqlParameter("@StoreNo", storeNo.Trim()),
        //                    new SqlParameter("@PosNo", posNo));

        //                db.Database.ExecuteSqlCommand(@"
        //                    INSERT INTO POS_DayTran
        //                    (
        //                        Sno, Ds_PosNo, Ds_InvoiceNo, Ds_Rate, Ds_Qty, Ds_Total,
        //                        Ds_Cashier, Ds_BarCode, Ds_ProdID, Transfer_State, sup_no,
        //                        group_code, Ds_PName, ProfitPer, Ds_CustCode, Ds_Zno,
        //                        Ds_Zflag, tran_tr, Ds_Cost, IUC_ID, Store_No, UOM_ID,
        //                        Packing, SUPP_CODE, SUPP_NAME, Product_CostPrice,
        //                        Ds_PnameEng, Ds_Date, Ds_Time, Ds_DateNo, Ds_RetFlag
        //                    )
        //                    SELECT
        //                        Sno, Ds_PosNo, Ds_InvoiceNo, Ds_Rate, Ds_Qty, Ds_Total,
        //                        Ds_Cashier, Ds_BarCode, Ds_ProdID, Transfer_State, sup_no,
        //                        group_code, Ds_PName, ProfitPer, Ds_CustCode, Ds_Zno,
        //                        Ds_Zflag, tran_tr, Ds_Cost, IUC_ID, Store_No, UOM_ID,
        //                        Packing, SUPP_CODE, SUPP_NAME, Product_CostPrice,
        //                        Ds_PnameEng, @Date, @Time, @DateNo, 0
        //                    FROM POS_TempDayTran
        //                    WHERE Store_No = @StoreNo
        //                      AND Ds_PosNo = @PosNo",
        //                    new SqlParameter("@Date", date),
        //                    new SqlParameter("@Time", time),
        //                    new SqlParameter("@DateNo", dateNo),
        //                    new SqlParameter("@StoreNo", storeNo.Trim()),
        //                    new SqlParameter("@PosNo", posNo));

        //                if (tempRows.Any(x => ToDecimal(x.Ds_Rate) < 0))
        //                {
        //                    db.Database.ExecuteSqlCommand(@"
        //                        INSERT INTO POS_Stock
        //                        (Doctype, ItemCode, InvoiceNo, Tran_Date, uomid, SalesReturn, StockQty)
        //                        SELECT 'Sale Return', Ds_BarCode, Ds_InvoiceNo, @Date, UOM_ID, Ds_Qty, Ds_Qty
        //                        FROM POS_TempDayTran
        //                        WHERE Store_No = @StoreNo
        //                          AND Ds_PosNo = @PosNo",
        //                        new SqlParameter("@Date", date),
        //                        new SqlParameter("@StoreNo", storeNo.Trim()),
        //                        new SqlParameter("@PosNo", posNo));
        //                }
        //                else
        //                {
        //                    db.Database.ExecuteSqlCommand(@"
        //                        INSERT INTO POS_Stock
        //                        (Doctype, ItemCode, InvoiceNo, Tran_Date, uomid, Sales, StockQty)
        //                        SELECT 'Sale', Ds_BarCode, Ds_InvoiceNo, @Date, UOM_ID, Ds_Qty, -Ds_Qty
        //                        FROM POS_TempDayTran
        //                        WHERE Store_No = @StoreNo
        //                          AND Ds_PosNo = @PosNo",
        //                        new SqlParameter("@Date", date),
        //                        new SqlParameter("@StoreNo", storeNo.Trim()),
        //                        new SqlParameter("@PosNo", posNo));
        //                }

        //                decimal totalCost = tempRows.Sum(x => ToDecimal(x.Ds_Cost));

        //                POS_DayMast dayMast = new POS_DayMast();
        //                dayMast.Ds_InvoiceNo = invoiceNo;
        //                dayMast.Ds_PosNo = posNo;
        //                dayMast.Ds_Cashier = cashier;
        //                dayMast.Ds_Date = date;
        //                dayMast.Ds_DateNo = dateNo;
        //                dayMast.Ds_Time = time;
        //                dayMast.Ds_Amount = grandTotal;

        //                //dayMast.Ds_Amount1 = cashAmount;
        //                dayMast.Ds_Amount1 = isCard ? 0 : grandTotal;

        //                dayMast.Ds_Amount2 = 0;
        //                //dayMast.Ds_PayMode = payMode;
        //                dayMast.Ds_PayMode = isCard ? "KNET" : "CASH";




        //                dayMast.Ds_PayMode2 = isCard ? "KNET" : "";
        //               // dayMast.Ds_PayAmt = grandTotal;
        //                dayMast.Ds_PayAmt = isCard ? grandTotal : cashReceived;

        //               //dayMast.Ds_Change = changeAmount
        //;
        //                dayMast.Ds_Change = isCard ? 0 : changeAmount;


        //                //dayMast.Ds_Change = 0;
        //                dayMast.Ds_Shift = shiftNo;
        //                dayMast.Ds_ZNo = shiftNo;
        //                //dayMast.Ds_Cash = cashAmount;

        //                //dayMast.Ds_Cash = cashSaleAmount;
        //                dayMast.Ds_Cash = isCard ? 0 : grandTotal;

        //                dayMast.Ds_Knet = isCard ? grandTotal : 0;

        //                dayMast.Ds_Knet = knetAmount;
        //                dayMast.Ds_Visa = 0;
        //                dayMast.Ds_Master = 0;
        //                dayMast.Ds_AmEx = 0;
        //                dayMast.Ds_Coupon = 0;
        //                dayMast.Ds_RetAmt = 0;
        //                dayMast.Pre_InvoiceNo = formdata.Pre_InvoiceNo;
        //                dayMast.Ds_Barcode = dateNo.ToString(CultureInfo.InvariantCulture) + invoiceNo.ToString(CultureInfo.InvariantCulture);
        //                dayMast.Ds_ZFlag = 0;
        //                dayMast.Store_No = storeNo.Trim();
        //                dayMast.Ds_CustCode = custCode;
        //                dayMast.Ds_CustName = custName;
        //                dayMast.Ds_CustBalance = custBalance;
        //                dayMast.Pre_PosNo = formdata.Pre_PosNo;
        //                dayMast.Ds_CostAmount = totalCost;
        //                dayMast.Transfer_State = "0";
        //                dayMast.Ds_Cancel = 0;
        //                dayMast.Navart = 0;

        //                _unitOfWork.GetRepositoryInstance<POS_DayMast>().Insert(dayMast);

        //                db.Database.ExecuteSqlCommand(@"
        //                    UPDATE POS_AppSetup
        //                       SET LastInv = @InvoiceNo
        //                     WHERE store_code = @StoreNo
        //                       AND PosNo = @PosNo",
        //                    new SqlParameter("@InvoiceNo", invoiceNo),
        //                    new SqlParameter("@StoreNo", storeNo.Trim()),
        //                    new SqlParameter("@PosNo", posNo));

        //                db.Database.ExecuteSqlCommand(@"
        //                    DELETE FROM POS_TempDayTran
        //                     WHERE Store_No = @StoreNo
        //                       AND Ds_PosNo = @PosNo",
        //                    new SqlParameter("@StoreNo", storeNo.Trim()),
        //                    new SqlParameter("@PosNo", posNo));

        //                if (custCode != 0)
        //                {
        //                    decimal shareAmount = custBalance + grandTotal;
        //                    if (custDetails == null)
        //                    {
        //                        db.Database.ExecuteSqlCommand(@"
        //                            INSERT INTO POS_ShareHolder
        //                            (Custno, Purchaseamt, CustomerName, MobileNo)
        //                            VALUES (@CustNo, @Amt, @CustomerName, @MobileNo)",
        //                            new SqlParameter("@CustNo", custCode),
        //                            new SqlParameter("@Amt", shareAmount),
        //                            new SqlParameter("@CustomerName", string.IsNullOrWhiteSpace(custName) ? (object)DBNull.Value : custName),
        //                            new SqlParameter("@MobileNo", string.IsNullOrWhiteSpace(mobileNo) ? (object)DBNull.Value : mobileNo));
        //                    }
        //                    else
        //                    {
        //                        db.Database.ExecuteSqlCommand(@"
        //                            UPDATE POS_ShareHolder
        //                               SET Purchaseamt = @Amt,
        //                                   CustomerName = COALESCE(NULLIF(@CustomerName, ''), CustomerName),
        //                                   MobileNo = COALESCE(NULLIF(@MobileNo, ''), MobileNo)
        //                             WHERE Custno = @CustNo",
        //                            new SqlParameter("@Amt", shareAmount),
        //                            new SqlParameter("@CustomerName", custName ?? ""),
        //                            new SqlParameter("@MobileNo", mobileNo ?? ""),
        //                            new SqlParameter("@CustNo", custCode));
        //                    }
        //                }

        //                tran.Commit();

        //                try
        //                {
        //                    // Same old Dashboard invoice print flow, but executed inside SalesController.
        //                    // This creates /TempFiles/Invoice.pdf after Touch POS sale is saved.
        //                    PrintInvoice(storeNo.Trim(), posNo.ToString(CultureInfo.InvariantCulture), invoiceNo.ToString(CultureInfo.InvariantCulture));
        //                }
        //                catch (Exception printEx)
        //                {
        //                    return Json(new
        //                    {
        //                        success = true,
        //                        printSuccess = false,
        //                        message = "Sale saved successfully, but invoice print failed: " + printEx.Message,
        //                        invoiceNo = invoiceNo,
        //                        payMode = payMode,
        //                        invoicePath = Url.Content("~/TempFiles/Invoice.pdf")
        //                    });
        //                }

        //                return Json(new
        //                {
        //                    success = true,
        //                    printSuccess = true,
        //                    message = "Sale saved successfully",
        //                    invoiceNo = invoiceNo,
        //                    payMode = payMode,
        //                    invoicePath = Url.Content("~/TempFiles/Invoice.pdf")
        //                });
        //            }
        //            catch (Exception ex)
        //            {
        //                tran.Rollback();
        //                return Json(new { success = false, message = ex.Message });
        //            }
        //        }
        //    }

        [HttpGet]
        public ActionResult PrintTouchInvoiceA5(
            string storeNo,
            short posNo,
            int invoiceNo)
        {
            if (Session["UserName"] == null)
                return Content("Session expired. Please login again.");

            if (string.IsNullOrWhiteSpace(storeNo))
                storeNo = GetStoreNo();

            if (posNo <= 0)
                posNo = GetPosNo();

            if (invoiceNo <= 0)
                return Content("Invalid invoice number.");

            const string sql = @"
SELECT
    CAST(DM.Ds_InvoiceNo AS INT) AS InvoiceNo,
    CAST(DM.Ds_PosNo AS INT) AS PosNo,
    CAST(ISNULL(DM.Store_No, '') AS NVARCHAR(20)) AS StoreNo,
    CAST(ISNULL(DM.Ds_Date, '') AS NVARCHAR(30)) AS InvoiceDate,
    CAST(ISNULL(DM.Ds_Time, '') AS NVARCHAR(30)) AS InvoiceTime,
    CAST(ISNULL(DM.Ds_Shift, 0) AS INT) AS ShiftNo,
    CAST(ISNULL(DM.Ds_Cashier, '') AS NVARCHAR(100)) AS Cashier,
    CAST(ISNULL(DM.Ds_CustName, '') AS NVARCHAR(250)) AS CustomerName,
    CAST(ISNULL(DM.Ds_PayMode, '') AS NVARCHAR(50)) AS PaymentMode,
    CAST(ISNULL(DM.Ds_Amount, 0) AS DECIMAL(18,3)) AS GrandTotal,
CAST(ISNULL(DM.DeliveryCharges, 0) AS DECIMAL(18,3)) AS DeliveryCharges,
    CAST(ISNULL(DM.Ds_Cash, 0) AS DECIMAL(18,3)) AS CashAmount,
    CAST(ISNULL(DM.Ds_Knet, 0) AS DECIMAL(18,3)) AS CardAmount,
    CAST(ISNULL(DM.Ds_Link, 0) AS DECIMAL(18,3)) AS LinkAmount,
    CAST(ISNULL(DM.Ds_PayAmt, 0) AS DECIMAL(18,3)) AS PaidAmount,
    CAST(ISNULL(DM.Ds_Change, 0) AS DECIMAL(18,3)) AS ChangeAmount,

    CAST(ISNULL(AP.CompanyName, '') AS NVARCHAR(250)) AS CompanyName,
    CAST(ISNULL(AP.CompanyNameArb, '') AS NVARCHAR(250)) AS CompanyNameArb,
    CAST(ISNULL(AP.BranchNameArb, '') AS NVARCHAR(250)) AS BranchNameArb,
    CAST(ISNULL(AP.Address1, '') AS NVARCHAR(500)) AS AddressEng,
    CAST(ISNULL(AP.AddressArb1, '') AS NVARCHAR(500)) AS AddressArb,
    CAST(ISNULL(AP.Phone, '') AS NVARCHAR(100)) AS Phone,
    CAST(ISNULL(AP.Whatsapp_no, '') AS NVARCHAR(100)) AS WhatsappNo,
    CAST(ISNULL(AP.Email, '') AS NVARCHAR(250)) AS Email,
    CAST(ISNULL(ASTUP.InvMes1, '') AS NVARCHAR(500)) AS InvoiceMessage1,
    CAST(ISNULL(ASTUP.InvMes2, '') AS NVARCHAR(500)) AS InvoiceMessage2,
    AP.Image1 AS LogoImage,
    AP.Image2 AS QrImage,

    CAST(ISNULL(DT.Sno, 0) AS INT) AS SNo,
    CAST(ISNULL(DT.Ds_ProdID, '') AS NVARCHAR(50)) AS ProductNo,
    CAST(ISNULL(DT.Ds_BarCode, '') AS NVARCHAR(100)) AS Barcode,
    CAST(ISNULL(DT.Ds_PnameEng, '') AS NVARCHAR(250)) AS ItemNameEng,
    CAST(ISNULL(DT.Ds_PName, '') AS NVARCHAR(250)) AS ItemNameArb,
    CAST(ISNULL(U.UOM, '') AS NVARCHAR(100)) AS UomEng,
    CAST(ISNULL(U.UOM_AR, '') AS NVARCHAR(100)) AS UomArb,
    CAST(ISNULL(DT.Ds_Qty, 0) AS DECIMAL(18,3)) AS Qty,
    CAST(ISNULL(DT.Ds_Rate, 0) AS DECIMAL(18,3)) AS UnitPrice,
    CAST(ISNULL(DT.Ds_Total, 0) AS DECIMAL(18,3)) AS TotalAmount
FROM dbo.POS_DayMast DM
INNER JOIN dbo.POS_DayTran DT
    ON DM.Store_No = DT.Store_No
   AND DM.Ds_PosNo = DT.Ds_PosNo
   AND DM.Ds_InvoiceNo = DT.Ds_InvoiceNo
LEFT JOIN dbo.POS_AppCompany AP
    ON DM.Store_No = AP.Store_Code
   AND DM.Ds_PosNo = AP.PosNo
LEFT JOIN dbo.POS_AppSetup ASTUP
    ON DM.Store_No = ASTUP.store_code
   AND DM.Ds_PosNo = ASTUP.PosNo
LEFT JOIN dbo.POS_UOM U
    ON DT.UOM_ID = U.UOM_ID
WHERE DM.Store_No = @StoreNo
  AND DM.Ds_PosNo = @PosNo
  AND DM.Ds_InvoiceNo = @InvoiceNo
ORDER BY DT.Sno;";

            try
            {
                List<TouchInvoicePrintFlatRow> rows =
                    db.Database.SqlQuery<TouchInvoicePrintFlatRow>(
                        sql,
                        new SqlParameter("@StoreNo", storeNo.Trim()),
                        new SqlParameter("@PosNo", posNo),
                        new SqlParameter("@InvoiceNo", invoiceNo)
                    ).ToList();

                if (rows.Count == 0)
                    return Content(
                        "Invoice data not found. Invoice No: " +
                        invoiceNo
                    );

                TouchInvoicePrintFlatRow first = rows[0];

                decimal lineTotal =
                    rows.Sum(x => x.TotalAmount);

                //decimal discount =
                //    Math.Round(lineTotal - first.GrandTotal, 3);

                decimal discount = Math.Round(lineTotal + first.DeliveryCharges - first.GrandTotal, 3);
                if (discount < 0)
                    discount = 0;

                string paymentMode =
                    first.CashAmount > 0 && first.CardAmount > 0
                        ? "Cash + Card / WAMD"
                        : first.CardAmount > 0
                            ? "Card / WAMD"
                            : first.CashAmount > 0
                                ? "Cash"
                                : first.PaymentMode;

                var model = new TouchInvoicePrintVm
                {
                    InvoiceNo = first.InvoiceNo,
                    PosNo = first.PosNo,
                    StoreNo = first.StoreNo,
                    InvoiceDate = first.InvoiceDate,
                    InvoiceTime = first.InvoiceTime,
                    ShiftNo = first.ShiftNo,
                    Cashier = first.Cashier,
                    CustomerName = first.CustomerName,
                    PaymentMode = paymentMode,
                    GrandTotal = first.GrandTotal,
                    CashAmount = first.CashAmount,
                    CardAmount = first.CardAmount,
                    LinkAmount = first.LinkAmount,
                    PaidAmount = first.PaidAmount,
                    ChangeAmount = first.ChangeAmount,
                    DiscountAmount = discount,
                    CompanyName = first.CompanyName,
                    CompanyNameArb = first.CompanyNameArb,
                    BranchNameArb = first.BranchNameArb,
                    AddressEng = first.AddressEng,
                    AddressArb = first.AddressArb,
                    Phone = first.Phone,
                    WhatsappNo = first.WhatsappNo,
                    Email = first.Email,
                    InvoiceMessage1 = first.InvoiceMessage1,
                    InvoiceMessage2 = first.InvoiceMessage2,
                    LogoImage = first.LogoImage,
                    QrImage = first.QrImage,
                    Items = rows.Select(x =>
                        new TouchInvoicePrintLineVm
                        {
                            SNo = x.SNo,
                            ProductNo = x.ProductNo,
                            Barcode = x.Barcode,
                            ItemNameEng = x.ItemNameEng,
                            ItemNameArb = x.ItemNameArb,
                            UomEng = x.UomEng,
                            UomArb = x.UomArb,
                            Qty = x.Qty,
                            UnitPrice = x.UnitPrice,
                            TotalAmount = x.TotalAmount
                        }).ToList()
                };

                Response.Cache.SetCacheability(
                    System.Web.HttpCacheability.NoCache
                );
                Response.Cache.SetNoStore();

                return View(
                    "TouchInvoiceA5",
                    model
                );
            }
            catch (Exception ex)
            {
                return Content(
                    "A5 invoice print failed: " +
                    ex.Message
                );
            }
        }

        protected void PrintInvoice(string storeno, string posno, string invno)
        {
            var qryInvoice = @"SELECT DM.Ds_InvoiceNo, DM.Ds_Date, DM.Ds_DateNo, DM.Ds_Time, DM.Ds_CustCode, DM.Ds_CustName AS Ds_Cust, DM.Ds_Amount, DM.DeliveryCharges, DM.Ds_Cashier, DM.Ds_PayMode, DM.Ds_PayAmt, DM.Ds_Change, DM.Ds_CustBalance, DM.Ds_Shift, DM.Ds_Cancel, DM.Ds_ZFlag, DM.Ds_ZNo, DM.Transfer_State, DM.Store_No, DM.Ds_Cash, DM.Ds_Knet, DM.Ds_Link, DM.Ds_Visa, DM.Ds_Master, DM.Ds_AmEx, DM.Ds_Coupon, DM.Ds_RetAmt,   DM.Ds_CostAmount, AP.CompanyName, AP.CompanyNameArb, AP.BranchNameArb, AP.AddressArb1, DT.Ds_Rate, DT.Ds_Qty, DT.Ds_BarCode, DT.Ds_ProdID, DT.Ds_Pname, COALESCE(NULLIF(LTRIM(RTRIM(DT.Ds_PnameEng)),N''),NULLIF(LTRIM(RTRIM(ReceiptItem.Product_NameEng)),N''),N'') AS Ds_PnameEng, DT.SUPP_CODE, DT.Group_code, DT.Ds_Total, DT.ItemDiscountMode, DT.ItemDiscountValue, DT.ItemDiscountAmount, AP.Image1, AP.Image2, AP.Whatsapp_no, AP.Phone, AP.Email, ASTUP.InvMes1, ASTUP.InvMes2, DM.DiscAmt FROM POS_DayMast DM INNER JOIN POS_DayTran DT ON DM.Ds_PosNo = DT.Ds_PosNo AND DM.Ds_InvoiceNo = DT.Ds_InvoiceNo AND DM.Store_No = DT.Store_No INNER JOIN POS_AppCompany AP ON DM.Store_No = AP.Store_Code AND DM.Ds_PosNo = Ap.PosNo INNER JOIN POS_AppSetup ASTUP ON DM.Store_No = ASTUP.store_code AND DM.Ds_PosNo = ASTUP.PosNo OUTER APPLY (SELECT TOP (1) I.Product_NameEng FROM dbo.POS_ITEM I WHERE I.Product_No=DT.Ds_ProdID ORDER BY I.id) ReceiptItem WHERE DM.STORE_NO=@StoreNo AND DM.Ds_PosNo=@PosNo AND DM.Ds_InvoiceNo=@InvoiceNo";

            ReportViewer reportViewer = new ReportViewer();
            reportViewer.ProcessingMode = ProcessingMode.Local;

            string path = Server.MapPath(@"~\TempFiles");
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            string lang = GetSessionValue();
            ViewBag.lang = lang;
            SetLanguage(lang);

            // Old flow also uses Invoice2arb.rdlc for both languages.
            // reportViewer.LocalReport.ReportPath = Server.MapPath(@"~\Reports\InvoiceArbA5.rdlc");
            //reportViewer.LocalReport.ReportPath = Server.MapPath(@"~\Reports\Invoice2arb.rdlc");
            reportViewer.LocalReport.ReportPath =
    Server.MapPath(@"~\Reports\InvoiceFashionReceipt80mm.rdlc");

            var rst = db.Database.SqlQuery<PrintInvoice>(
                qryInvoice,
                new SqlParameter("@StoreNo", storeno.Trim()),
                new SqlParameter("@PosNo", posno.Trim()),
                new SqlParameter("@InvoiceNo", invno.Trim())
            ).ToList();

            // Receipt dates are display-only; preserve the stored transaction date.
            foreach (var invoiceRow in rst)
            {
                DateTime receiptDate;
                if (DateTime.TryParseExact(
                    (invoiceRow.Ds_Date ?? string.Empty).Trim(),
                    new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.fff",
                        "yyyy-MM-ddTHH:mm:ss", "dd-MM-yyyy", "dd/MM/yyyy", "yyyy/MM/dd" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out receiptDate))
                {
                    invoiceRow.Ds_Date = receiptDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
                }
            }
            POS.Models.PrintInvoice.PrepareDiscountPrint(rst);

            ReportDataSource reportDataSource = new ReportDataSource();
            reportDataSource.Name = "DataSet1";
            reportDataSource.Value = rst;
            reportViewer.LocalReport.DataSources.Add(reportDataSource);

            ReportParameter reportParameter = new ReportParameter("ReportParameter1", "Print");
            reportViewer.LocalReport.SetParameters(new ReportParameter[] { reportParameter });

            Warning[] warnings;
            string[] streamids;
            string mimeType, encoding, filenameExtension;
            POS.Services.ProfessionalReportHeader.Apply(reportViewer.LocalReport,Session);
            byte[] bytes = reportViewer.LocalReport.Render("Pdf", null, out mimeType, out encoding, out filenameExtension, out streamids, out warnings);

            string fileName = "Invoice.pdf";
            string filePath = HttpContext.Server.MapPath(@"~\TempFiles\") + fileName;

            PdfReader reader = new PdfReader(bytes);
            FileStream output = new FileStream(filePath, FileMode.Create);
            string agent = Convert.ToString(HttpContext.Request.Headers["User-Agent"]);
            PdfStamper pdfStamper = new PdfStamper(reader, output, '0', true);

            if (!string.IsNullOrWhiteSpace(agent) && agent.Contains("Firefox"))
                pdfStamper.JavaScript = "var res = app.loaded('var pp = this.getPrintParams();pp.interactive = pp.constants.interactionLevel.full;this.print(pp);');";
            else
                pdfStamper.JavaScript = "var res = app.setTimeOut('var pp = this.getPrintParams();pp.interactive = pp.constants.interactionLevel.full;this.print(pp);', 200);";

            pdfStamper.FormFlattening = false;
            pdfStamper.Close();
            reader.Close();
        }

        private List<TouchItemSearchViewModel> GetItemList(string search, bool includeImage = true)
        {
            int totalItems;
            return GetItemList(search, includeImage, 0, 0, out totalItems);
        }

        private List<TouchItemSearchViewModel> GetItemList(string search, bool includeImage,
            int page, int pageSize, out int totalItems, int? group = null, bool gridSearch = false)
        {
            totalItems = 0;
            bool paged = page > 0 && pageSize > 0;
            // Checked with your POS_ItemPacking schema:
            // Product_SalePrice comes from POS_ItemPacking.SaleLast DECIMAL(18,3).
            // Packing comes from POS_ItemPacking.Packing INT, so we read it as string for UI.
            // ADO.NET reader is used here instead of SqlQuery<T> to avoid EF materialization cast errors
            // like INT -> nullable DECIMAL.

            var items = new List<TouchItemSearchViewModel>();
            var parameters = new List<SqlParameter>();

            string where = @"
                WHERE ISNULL(P.BarCode, '') <> ''
                  AND ISNULL(P.Product_No, '') <> ''
                  AND ISNULL(I.Product_No, '') <> ''
                  AND " + StorePackingSql.Available;

            if (group.HasValue)
            {
                where += " AND TRY_CONVERT(INT, NULLIF(LTRIM(RTRIM(I.Product_Group)), '')) = @GroupCode";
                parameters.Add(new SqlParameter("@GroupCode", group.Value));
            }
            if (gridSearch && !string.IsNullOrWhiteSpace(search))
            {
                // Literal substring search, not SQL LIKE wildcard matching.
                where += @" AND CHARINDEX(LOWER(@GridSearch), LOWER(CONCAT(
                    LTRIM(RTRIM(P.Product_No)), N' ', LTRIM(RTRIM(I.Product_NameEng)), N' ',
                    LTRIM(RTRIM(I.Product_NameArb)), N' ',
                    CASE WHEN @IsArabic = 1 THEN COALESCE(NULLIF(LTRIM(RTRIM(I.Product_NameArb)), ''), LTRIM(RTRIM(I.Product_NameEng)))
                    ELSE COALESCE(NULLIF(LTRIM(RTRIM(I.Product_NameEng)), ''), LTRIM(RTRIM(I.Product_NameArb))) END,
                    N' ', LTRIM(RTRIM(P.BarCode)), N' ', LTRIM(RTRIM(P.BarCode))))) > 0";
                parameters.Add(new SqlParameter("@GridSearch", search.Trim()));
            }
            else if (!string.IsNullOrWhiteSpace(search))
            {
                where += @"
                  AND
                  (
                       P.BarCode LIKE @Search
                    OR P.Product_No LIKE @Search
                    OR I.Product_No LIKE @Search
                    OR I.Product_NameEng LIKE @Search
                    OR I.Product_NameArb LIKE @Search
                  )";

                parameters.Add(new SqlParameter("@Search", "%" + search.Trim() + "%"));
            }
            string fromSql = @"
                FROM POS_ItemPacking P
                INNER JOIN POS_ITEM I ON P.Product_No = I.Product_No
                " + StorePackingSql.Join + @"
                LEFT JOIN POS_UOM U ON P.UnitID = U.UOM_ID
                " + where;

            string sql = @"
                SELECT
                    I.id AS ImageItemId,
                    CAST(CASE WHEN DATALENGTH(I.ItemImage) > 0 THEN 1 ELSE 0 END AS bit) AS HasItemImage,
                    COALESCE(SP.SalePriceOverride, SP.SaleLast, P.SaleLast, 0) AS Product_SalePrice,
                    COALESCE(SP.CostAvg, P.CostAvg, 0) AS CostAvg,
                    CONVERT(NVARCHAR(50), ISNULL(P.BarCode, '')) AS BarCode,
                    CONVERT(NVARCHAR(50), ISNULL(P.Product_No, '')) AS Product_No,
                    CONVERT(NVARCHAR(20), TRY_CONVERT(INT, NULLIF(LTRIM(RTRIM(I.Product_Group)), ''))) AS GroupCode,
                    CONVERT(NVARCHAR(250), ISNULL(I.Product_NameEng, '')) AS Product_NameEng,
                    CONVERT(NVARCHAR(250), ISNULL(I.Product_NameArb, '')) AS Product_NameArb,
                    CONVERT(NVARCHAR(50), ISNULL(U.UOM, '')) AS UOM,
                    CONVERT(NVARCHAR(50), ISNULL(U.UOM_AR, '')) AS UOM_AR,
                    CONVERT(NVARCHAR(50), COALESCE(SP.Packing, P.Packing, 0)) AS Packing,
                    CONVERT(NVARCHAR(50), ISNULL(I.Store_No, '')) AS Store_No,
                    CONVERT(NVARCHAR(250), ISNULL(I.SUPP_NAME, '')) AS SUPP_NAME,
                   {ITEM_IMAGE_COLUMN}
                 " + fromSql + @"
                ORDER BY
                    ISNULL(TRY_CONVERT(INT, NULLIF(I.Modify_DateNo, '')), 0) DESC,
                    CASE
                        WHEN @IsArabic = 1 THEN ISNULL(NULLIF(I.Product_NameArb, ''), I.Product_NameEng)
                        ELSE ISNULL(NULLIF(I.Product_NameEng, ''), I.Product_NameArb)
                    END,

                    P.Product_No,
                    P.BarCode";



            sql = sql.Replace(
    "{ITEM_IMAGE_COLUMN}",
    includeImage
        ? "I.ItemImage AS ItemImage"
        : "CAST(NULL AS VARBINARY(MAX)) AS ItemImage"
);

            if (paged)
            {
                sql = "SELECT COUNT(*) AS TotalItems " + fromSql + ";\n" + sql
                    + ", I.id, P.Id, U.id OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;";
                parameters.Add(new SqlParameter("@Offset", SqlDbType.BigInt)
                {
                    Value = ((long)page - 1) * pageSize
                });
                parameters.Add(new SqlParameter("@PageSize", SqlDbType.Int) { Value = pageSize });
            }

            parameters.Add(StorePackingSql.StoreParameter(GetStoreNo()));
            parameters.Add(new SqlParameter("@IsArabic", IsArabicLanguage() ? 1 : 0));

            var connection = db.Database.Connection;
            bool closeConnection = false;

            if (connection.State != ConnectionState.Open)
            {
                connection.Open();
                closeConnection = true;
            }

            try
            {
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    command.CommandType = CommandType.Text;
                    command.CommandTimeout = 90;

                    foreach (var parameter in parameters)
                    {
                        command.Parameters.Add(parameter);
                    }

                    using (var reader = command.ExecuteReader())
                    {
                        if (paged)
                        {
                            if (reader.Read())
                                totalItems = Convert.ToInt32(reader["TotalItems"]);

                            if (!reader.NextResult())
                                throw new InvalidOperationException("Item search result is missing.");
                        }

                        while (reader.Read())
                        {
                            items.Add(new TouchItemSearchViewModel
                            {
                                Product_SalePrice = ReadDecimal(reader, "Product_SalePrice"),
                                BarCode = ReadString(reader, "BarCode"),
                                Product_No = ReadString(reader, "Product_No"),
                                GroupCode = ReadString(reader, "GroupCode"),
                                Product_NameEng = ReadString(reader, "Product_NameEng"),
                                Product_NameArb = ReadString(reader, "Product_NameArb"),
                                UOM = ReadString(reader, "UOM"),
                                UOM_AR = ReadString(reader, "UOM_AR"),
                                Packing = ReadString(reader, "Packing"),
                                Store_No = ReadString(reader, "Store_No"),
                                SUPP_NAME = ReadString(reader, "SUPP_NAME"),
                                ImageItemId = Convert.ToInt32(reader["ImageItemId"]),
                                HasItemImage = Convert.ToBoolean(reader["HasItemImage"]),
                                ItemImage = reader["ItemImage"] == DBNull.Value ? null : (byte[])reader["ItemImage"]
                            });
                        }
                    }
                }
            }
            finally
            {
                if (closeConnection) connection.Close();
            }

            return items;
        }

        private JsonResult CartJson(bool success, string message)
        {
            string storeNo = GetStoreNo();
            short posNo = GetPosNo();
            string cashier = GetUserName();
            bool isArabic = IsArabicLanguage();

            if (string.IsNullOrWhiteSpace(storeNo))
            {
                return Json(new
                {
                    success = false,
                    message = "Store code was not found in session."
                });
            }

            string storeName = db.Database.SqlQuery<string>(@"
    SELECT TOP 1 ISNULL(Store_Name, '')
    FROM POS_Stores_definition
    WHERE LTRIM(RTRIM(Store_Code)) = @StoreNo",
                new SqlParameter("@StoreNo", storeNo)
            ).FirstOrDefault();

            storeName = (storeName ?? "").Trim();

            if (string.IsNullOrWhiteSpace(storeName))
            {
                return Json(new
                {
                    success = false,
                    message = "Store name was not found for Store " + storeNo + "."
                });
            }

            var rows = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x => x.Store_No == storeNo && x.Ds_PosNo == posNo)
                .ToList()
                //.OrderBy(x => x.Sno)
                .OrderByDescending(x => x.Sno)
                .Select(x => new
                {
                    sno = x.Sno,
                    barcode = x.Ds_BarCode,
                    productNo = x.Ds_ProdID,
                    name = isArabic
                        ? (!string.IsNullOrWhiteSpace(x.Ds_PName) ? x.Ds_PName : x.Ds_PnameEng)
                        : (!string.IsNullOrWhiteSpace(x.Ds_PnameEng) ? x.Ds_PnameEng : x.Ds_PName),
                    nameEng = x.Ds_PnameEng,
                    nameAr = x.Ds_PName,
                    quantity = ToDecimal(x.Ds_Qty),
                    rate = ToDecimal(x.Ds_Rate),
                    total = ToDecimal(x.Ds_Total),
                    itemDiscountMode = x.ItemDiscountMode ?? "A",
                    itemDiscountValue = x.ItemDiscountValue ?? 0,
                    itemDiscountAmount = x.ItemDiscountAmount ?? 0
                })
                .ToList();

            decimal subTotal = rows.Sum(x => x.total);
            decimal totalQty = rows.Sum(x => x.quantity);

            return Json(new
            {
                success = success,
                message = message,
                cart = rows,
                subTotal = subTotal,
                totalQty = totalQty,
                itemCount = rows.Count
            }, JsonRequestBehavior.AllowGet);
        }

        private int GetInvoiceNo(string storeNo, short posNo)
        {
            try
            {
                var setup = _unitOfWork.GetRepositoryInstance<POS_AppSetup>()
                    .GetAllRecordsIQueryable().Where(x => x.PosNo == posNo && x.store_code == storeNo.Trim())
                    .FirstOrDefault();

                //if (setup != null && setup.LastInv != null)
                //    return Convert.ToInt32(setup.LastInv) + 1;




                if (setup != null && setup.LastInv != null)
                {
                    int invoiceNo = Convert.ToInt32(setup.LastInv) + 1;

                    bool exists = _unitOfWork
                        .GetRepositoryInstance<POS_DayMast>()
                        .GetAllRecordsIQueryable().Where(x =>
                            x.Store_No == storeNo.Trim() &&
                            x.Ds_PosNo == posNo &&
                            x.Ds_InvoiceNo == invoiceNo)
                        .Any();

                    if (!exists)
                        return invoiceNo;
                }
            }
            catch { }

            try
            {
                int? max = _unitOfWork.GetRepositoryInstance<POS_DayMast>()
                    .GetAllRecordsIQueryable().Where(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
                    .Max(x => (int?)x.Ds_InvoiceNo);

                return (max ?? 0) + 1;
            }
            catch
            {
                return 1;
            }
        }

        private int GetShiftNo(string storeNo, short posNo)
        {
            try
            {
                int? max = _unitOfWork.GetRepositoryInstance<POS_DayMast>()
                    .GetAllRecordsIQueryable().Where(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
                    .Max(x => (int?)x.Ds_Shift);

                return max ?? 1;
            }
            catch
            {
                return 1;
            }
        }

        private void ReorderTempSno(string storeNo, short posNo)
        {
            var rows = _unitOfWork.GetRepositoryInstance<POS_TempDayTran>()
                .GetListParameter(x => x.Store_No == storeNo.Trim() && x.Ds_PosNo == posNo)
                .ToList()
                .OrderBy(x => x.Sno)
                .ToList();

            int sno = 1;
            foreach (var row in rows)
            {
                db.Database.ExecuteSqlCommand(@"
                    UPDATE POS_TempDayTran
                       SET Sno = @NewSno
                     WHERE Store_No = @StoreNo
                       AND Ds_PosNo = @PosNo
                       AND Sno = @OldSno",
                    new SqlParameter("@NewSno", sno),
                    new SqlParameter("@StoreNo", storeNo),
                    new SqlParameter("@PosNo", posNo),
                    new SqlParameter("@OldSno", row.Sno));
                sno++;
            }
        }



        private int ParseCustomerCode(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            int output;
            return int.TryParse(value.Trim(), out output) ? output : 0;
        }

        private string GetSessionValue()
        {
            if (Session["lang"] != null) return Convert.ToString(Session["lang"]);
            if (Session["Language"] != null) return Convert.ToString(Session["Language"]);
            else
                return "en";
           // return CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

           
        }
        private string GetLanguage()
        {
            if (Session["lang"] != null)
                return Convert.ToString(Session["lang"]);
            if (Session["Language"] != null)
                return Convert.ToString(Session["Language"]);
            return "en";
        }
        private void SetLanguage(string lang)
        {
            //if (string.IsNullOrWhiteSpace(lang)) lang = "en";
            //ViewBag.lang = lang;
            //Session["lang"] = lang;
            //try
            //{
            //    Thread.CurrentThread.CurrentUICulture = new CultureInfo(lang == "arb" ? "ar" : lang);
            //    Thread.CurrentThread.CurrentCulture = new CultureInfo(lang == "arb" ? "ar" : lang);
            //}
            //catch { }

            lang = IsArabicLanguage()
      ? "arb"
      : "en";
            if (string.IsNullOrWhiteSpace(lang))
                lang = "en";

            string cultureName = IsArabicLanguage() ? "arb" : lang;
            try
            {
                Thread.CurrentThread.CurrentUICulture = new CultureInfo(cultureName);
                Thread.CurrentThread.CurrentCulture = new CultureInfo(cultureName);
            }
            catch
            {
                Thread.CurrentThread.CurrentUICulture = new CultureInfo("en");
                Thread.CurrentThread.CurrentCulture = new CultureInfo("en");
            }

            Session["lang"] = lang;
            ViewBag.lang = lang;
        }

        private bool IsArabicLanguage()
        {
            string lang = GetSessionValue();
            return string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(lang, "arb", StringComparison.OrdinalIgnoreCase);
            //string lang = GetSessionValue();
            //return lang.Equals("ar", StringComparison.OrdinalIgnoreCase)
            //    || lang.Equals("arb", StringComparison.OrdinalIgnoreCase)
            //    || CultureInfo.CurrentCulture.TwoLetterISOLanguageName.Equals("ar", StringComparison.OrdinalIgnoreCase);
        }

        private string GetStoreNo()
        {
            if (Session["Storeno"] != null) return Convert.ToString(Session["Storeno"]).Trim();
            if (Session["Store_No"] != null) return Convert.ToString(Session["Store_No"]).Trim();
            if (Session["StoreNo"] != null) return Convert.ToString(Session["StoreNo"]).Trim();
            return "1";
        }

        private short GetPosNo()
        {
            string value = "1";
            if (Session["Posno"] != null) value = Convert.ToString(Session["Posno"]);
            else if (Session["POS_No"] != null) value = Convert.ToString(Session["POS_No"]);
            else if (Session["PosNo"] != null) value = Convert.ToString(Session["PosNo"]);

            short posNo;
            if (!short.TryParse(value, out posNo)) posNo = 1;
            return posNo;
        }

        private string GetUserName()
        {
            if (Session["UserName"] != null) return Convert.ToString(Session["UserName"]);
            if (User != null && User.Identity != null && User.Identity.IsAuthenticated) return User.Identity.Name;
            return "admin";
        }

        private static decimal ToDecimal(object value)
        {
            if (value == null) return 0;
            decimal output;
            return decimal.TryParse(Convert.ToString(value), NumberStyles.Any, CultureInfo.InvariantCulture, out output)
                ? output
                : 0;
        }

        private static string ReadString(IDataRecord reader, string columnName)
        {
            object value = reader[columnName];
            return value == null || value == DBNull.Value ? "" : Convert.ToString(value);
        }

        private static decimal ReadDecimal(IDataRecord reader, string columnName)
        {
            object value = reader[columnName];
            if (value == null || value == DBNull.Value) return 0;

            decimal output;
            return decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out output)
                ? output
                : 0;
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    try { db.Dispose(); }
                    finally { _unitOfWork.Dispose(); }
                }
            }
            finally
            {
                base.Dispose(disposing);
            }
        }
    }

    public class TouchPackingLookup
    {
        public decimal? BaseSaleLast { get; set; }
        public string BarCode { get; set; }
        public string Product_No { get; set; }
        public int UnitID { get; set; }
        public int? Packing { get; set; }
        public string Product_NameEng { get; set; }
        public string Product_NameArb { get; set; }
        public string Product_Group { get; set; }
        public string SUPP_CODE { get; set; }
        public string SUPP_NAME { get; set; }
        public string SUPP_NAME_ENG { get; set; }
        public decimal? SaleLast { get; set; }
        public decimal? CostAvg { get; set; }
    }

    [System.Web.Mvc.SessionState(System.Web.SessionState.SessionStateBehavior.ReadOnly)]
    public class TouchProductImageController : Controller
    {
        [HttpGet]
        public ActionResult Index(int id = 0)
        {
            Response.Cache.SetCacheability(System.Web.HttpCacheability.NoCache);
            Response.Cache.SetNoStore();
            Response.Headers["X-Content-Type-Options"] = "nosniff";

            if (Session["UserName"] == null || !ModuleAccess.Has(HttpContext, PosModule.TouchPos))
                return new HttpStatusCodeResult(403);
            if (id <= 0) return HttpNotFound();

            var storeNo = Convert.ToString(Session["Storeno"] ?? Session["Store_No"] ?? Session["StoreNo"] ?? "1").Trim();
            byte[] bytes;
            using (var context = new POSDBMEntities())
            {
                bytes = context.Database.SqlQuery<byte[]>(@"
                    SELECT I.ItemImage FROM dbo.POS_ITEM I
                    WHERE I.id = @Id AND DATALENGTH(I.ItemImage) > 0
                      AND EXISTS (
                        SELECT 1 FROM dbo.POS_ItemPacking P
                        " + StorePackingSql.Join + @"
                        WHERE P.Product_No = I.Product_No
                          AND ISNULL(P.BarCode, '') <> ''
                          AND ISNULL(P.Product_No, '') <> ''
                          AND ISNULL(I.Product_No, '') <> ''
                          AND " + StorePackingSql.Available + @"
                      )", new SqlParameter("@Id", id), StorePackingSql.StoreParameter(storeNo)).FirstOrDefault();
            }

            var contentType = GetImageContentType(bytes);
            if (contentType == null) return HttpNotFound();
            // Permission and store checks above must run even for cached thumbnails.
            var thumbnail = GetThumbnail(bytes, contentType);
            return thumbnail == null ? File(bytes, contentType) : File(thumbnail, "image/jpeg");
        }

        private static readonly System.Threading.SemaphoreSlim ThumbnailSlots =
            new System.Threading.SemaphoreSlim(2, 2);

        private static byte[] GetThumbnail(byte[] original, string contentType)
        {
            // Preserve transparent/animated and unsupported formats as supplied.
            if (contentType != "image/jpeg" && contentType != "image/bmp") return null;
            if (original.Length > 8 * 1024 * 1024 ||
                (contentType == "image/jpeg" && original.Length <= 25 * 1024)) return null;

            string key;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                key = "TouchThumbnail:v1:" + Convert.ToBase64String(sha.ComputeHash(original));

            var cache = System.Web.HttpRuntime.Cache;
            var cached = cache[key] as byte[];
            if (cached != null) return cached;

            // Bound concurrent image decoding. Fall back rather than queue POS requests.
            if (!ThumbnailSlots.Wait(0)) return null;
            try
            {
                cached = cache[key] as byte[];
                if (cached != null) return cached;
                using (var input = new MemoryStream(original, false))
                using (var source = System.Drawing.Image.FromStream(input, false, true))
                {
                    if (source.Width <= 0 || source.Height <= 0 ||
                        (long)source.Width * source.Height > 12000000L) return null;
                    // Preserve EXIF-oriented images rather than accidentally rotating them.
                    if (source.PropertyIdList.Contains(0x0112))
                    {
                        var orientation = source.GetPropertyItem(0x0112).Value;
                        if (orientation == null || orientation.Length < 2 ||
                            BitConverter.ToUInt16(orientation, 0) != 1) return null;
                    }
                    double scale = Math.Min(1.0, Math.Min(240.0 / source.Width, 240.0 / source.Height));
                    int width = Math.Max(1, (int)Math.Round(source.Width * scale));
                    int height = Math.Max(1, (int)Math.Round(source.Height * scale));
                    using (var bitmap = new System.Drawing.Bitmap(width, height,
                        System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    {
                        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                        {
                            graphics.Clear(System.Drawing.Color.White);
                            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            graphics.DrawImage(source, 0, 0, width, height);
                        }
                        var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
                            .FirstOrDefault(x => x.MimeType == "image/jpeg");
                        if (codec == null) return null;
                        byte[] result = null;
                        foreach (long quality in new long[] { 85, 78, 72 })
                        {
                            using (var output = new MemoryStream())
                            using (var parameters = new System.Drawing.Imaging.EncoderParameters(1))
                            {
                                parameters.Param[0] = new System.Drawing.Imaging.EncoderParameter(
                                    System.Drawing.Imaging.Encoder.Quality, quality);
                                bitmap.Save(output, codec, parameters);
                                result = output.ToArray();
                            }
                            if (result.Length <= 25 * 1024) break;
                        }
                        if (result == null || result.Length >= original.Length) return null;
                        // ASP.NET cache is memory-pressure managed; expire unused thumbnails.
                        cache.Insert(key, result, null, System.Web.Caching.Cache.NoAbsoluteExpiration,
                            TimeSpan.FromMinutes(20), System.Web.Caching.CacheItemPriority.Low, null);
                        return result;
                    }
                }
            }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
            catch (NotSupportedException) { return null; }
            finally { ThumbnailSlots.Release(); }
        }

        private static string GetImageContentType(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12) return null;
            if (bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255) return "image/jpeg";
            if (bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71 &&
                bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10) return "image/png";
            if (bytes[0] == 71 && bytes[1] == 73 && bytes[2] == 70 && bytes[3] == 56 &&
                (bytes[4] == 55 || bytes[4] == 57) && bytes[5] == 97) return "image/gif";
            if (bytes[0] == 82 && bytes[1] == 73 && bytes[2] == 70 && bytes[3] == 70 &&
                bytes[8] == 87 && bytes[9] == 69 && bytes[10] == 66 && bytes[11] == 80) return "image/webp";
            if (bytes[0] == 66 && bytes[1] == 77) return "image/bmp";
            return null;
        }
    }

    public class TouchItemSearchViewModel
    {
        public int ImageItemId { get; set; }
        public bool HasItemImage { get; set; }
        public decimal Product_SalePrice { get; set; }
        public string BarCode { get; set; }
        public string Product_No { get; set; }
        public string GroupCode { get; set; }
        public string Product_NameEng { get; set; }
        public string Product_NameArb { get; set; }
        public string UOM { get; set; }
        public string UOM_AR { get; set; }
        public string Packing { get; set; }
        public string Store_No { get; set; }
        public string SUPP_NAME { get; set; }
        public byte[] ItemImage { get; set; }
    }




    public class TouchPaymentRequest
    {
        public int PaymentTypeId { get; set; }
        public int CreditAccountId { get; set; }
        public int CustomerId { get; set; }
        public short Ds_PosNo { get; set; }
        public int Ds_InvoiceNo { get; set; }
        public int Ds_CustCode { get; set; }
        public string Ds_CustName { get; set; }
        public string MobileNo { get; set; }
        public decimal Ds_CustBalance { get; set; }
        public string Userid { get; set; }
        public string Ds_Cashier { get; set; }
        public decimal Ds_Change { get; set; }
        public int Ds_Shift { get; set; }
        public decimal Ds_Cash { get; set; }
        public decimal Ds_Knet { get; set; }
        public decimal Ds_Visa { get; set; }
        public decimal Ds_Master { get; set; }
        public decimal Ds_AmEx { get; set; }
        public decimal Ds_Coupon { get; set; }
        public decimal Ds_RetAmt { get; set; }
        public string Ds_PayMode { get; set; }
        public string Ds_PayMode2 { get; set; }
        public string Store_No { get; set; }
        public decimal Ds_Total { get; set; }
        public int Pre_PosNo { get; set; }
        public int Pre_InvoiceNo { get; set; }
        public decimal Discount { get; set; }
        public decimal DeliveryCharges { get; set; }

        

    }

    public class TouchAddItemRequest
    {
        public string Barcode { get; set; }
        public decimal Quantity { get; set; }
        public string CustomerNo { get; set; }
    }

    public class TouchCustomerViewModel
    {
        public bool found { get; set; }
        public string Customerno { get; set; }
        public string Customername { get; set; }
        public string MobileNo { get; set; }
        public decimal amt { get; set; }
    }

    public class TouchInvoicePrintVm
    {
        public int InvoiceNo { get; set; }
        public int PosNo { get; set; }
        public string StoreNo { get; set; }
        public string InvoiceDate { get; set; }
        public string InvoiceTime { get; set; }
        public int ShiftNo { get; set; }
        public string Cashier { get; set; }
        public string CustomerName { get; set; }
        public string PaymentMode { get; set; }

        public decimal GrandTotal { get; set; }
        public decimal CashAmount { get; set; }
        public decimal CardAmount { get; set; }
        public decimal LinkAmount { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal ChangeAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal DeliveryCharges { get; set; }

        public string CompanyName { get; set; }
        public string CompanyNameArb { get; set; }
        public string BranchNameArb { get; set; }
        public string AddressEng { get; set; }
        public string AddressArb { get; set; }
        public string Phone { get; set; }
        public string WhatsappNo { get; set; }
        public string Email { get; set; }
        public string InvoiceMessage1 { get; set; }
        public string InvoiceMessage2 { get; set; }
        public byte[] LogoImage { get; set; }
        public byte[] QrImage { get; set; }

        public IList<TouchInvoicePrintLineVm> Items { get; set; }

        public TouchInvoicePrintVm()
        {
            Items = new List<TouchInvoicePrintLineVm>();
        }
    }

    public class TouchInvoicePrintLineVm
    {
        public int SNo { get; set; }
        public string ProductNo { get; set; }
        public string Barcode { get; set; }
        public string ItemNameEng { get; set; }
        public string ItemNameArb { get; set; }
        public string UomEng { get; set; }
        public string UomArb { get; set; }
        public decimal Qty { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class TouchInvoicePrintFlatRow
    {
        public int InvoiceNo { get; set; }
        public int PosNo { get; set; }
        public string StoreNo { get; set; }
        public string InvoiceDate { get; set; }
        public string InvoiceTime { get; set; }
        public int ShiftNo { get; set; }
        public string Cashier { get; set; }
        public string CustomerName { get; set; }
        public string PaymentMode { get; set; }
        public decimal GrandTotal { get; set; }
        public decimal DeliveryCharges { get; set; }
        public decimal CashAmount { get; set; }
        public decimal CardAmount { get; set; }
        public decimal LinkAmount { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal ChangeAmount { get; set; }

        public string CompanyName { get; set; }
        public string CompanyNameArb { get; set; }
        public string BranchNameArb { get; set; }
        public string AddressEng { get; set; }
        public string AddressArb { get; set; }
        public string Phone { get; set; }
        public string WhatsappNo { get; set; }
        public string Email { get; set; }
        public string InvoiceMessage1 { get; set; }
        public string InvoiceMessage2 { get; set; }
        public byte[] LogoImage { get; set; }
        public byte[] QrImage { get; set; }

        public int SNo { get; set; }
        public string ProductNo { get; set; }
        public string Barcode { get; set; }
        public string ItemNameEng { get; set; }
        public string ItemNameArb { get; set; }
        public string UomEng { get; set; }
        public string UomArb { get; set; }
        public decimal Qty { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }
}
