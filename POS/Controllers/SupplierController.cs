using POS.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Web.Mvc;

namespace POS.Controllers
{
    public class SupplierController : Controller
    {


        [HttpPost]
        public bool setSession(string sessionvalue)
        {
            Session["lang"] = sessionvalue.ToString();
            ViewBag.lang = Session["lang"];
            return true;
        }
        public string GetSessionValue()
        {
            if (Session["lang"] != null)
                return Session["lang"].ToString();
            else
                return "en";
        }
        public void setlang(string lang)
        {
            ViewBag.lang = lang;
            Session["lang"] = lang;
            Thread.CurrentThread.CurrentUICulture = new CultureInfo(Session["lang"].ToString());
            Thread.CurrentThread.CurrentCulture = new CultureInfo(Session["lang"].ToString());
        }
        private string StoreCode => Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();

        private IQueryable<POS_Suppliers> StoreSuppliers(POSDBMEntities db)
        {
            string store = StoreCode;
            return db.POS_Suppliers.Where(x => x.StoreCode == store || x.StoreCode == null);
        }

        private int StoreCompanyId(POSDBMEntities db)
        {
            string store = StoreCode;
            return db.POS_AppCompany.Where(x => x.Store_Code == store)
                .OrderBy(x => x.id).Select(x => x.id).FirstOrDefault();
        }

        private List<POS_Suppliers> SupplierRows(POSDBMEntities db, IQueryable<POS_Suppliers> suppliers)
        {
            var company = StoreCompanyId(db);
            ViewData["SupplierLedgerCodes"] = db.Database.SqlQuery<SupplierLedger>(@"
                SELECT m.SupplierId,a.Code FROM dbo.ACC_SupplierAccount m
                JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                WHERE m.CompanyId=@company", new SqlParameter("@company", company))
                .ToList().ToDictionary(x => x.SupplierId, x => x.Code);
            var rows = suppliers.AsNoTracking().OrderByDescending(x => x.SUPP_CODE).ToList();
            return rows;
        }

        public class SupplierLedger
        {
            public int SupplierId { get; set; }
            public string Code { get; set; }
        }

        public ActionResult Index()
        {
            if (Session["UserName"] == null) return RedirectToAction("Index", "Home");
            if (StoreCode.Length == 0) return HttpNotFound();
            ViewBag.lang = GetSessionValue();
            ViewBag.SupplierStoreCode = StoreCode;
            using (var db = new POSDBMEntities())
            {
                ViewData["result"] = SupplierRows(db, StoreSuppliers(db));
                return View();
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Index(POS_Suppliers obj)
        {
            if (StoreCode.Length == 0) return HttpNotFound();
            obj.SUPP_CODE = (obj.SUPP_CODE ?? "").Trim();
            obj.SUPP_NAME = (obj.SUPP_NAME ?? "").Trim();
            obj.SUPP_NAME_ENG = (obj.SUPP_NAME_ENG ?? "").Trim();
            obj.Phone = (obj.Phone ?? "").Trim();
            bool editing = obj.IsEditMode == "true";
            using (var db = new POSDBMEntities())
            {
                using (var tx = db.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    var company = StoreCompanyId(db);
                    var supplier = editing ? StoreSuppliers(db).FirstOrDefault(x => x.SUPP_CODE == obj.SUPP_CODE) : null;
                    var errors = new List<string>();
                    if (company == 0) errors.Add("Configure Company Info for this store before saving a supplier.");
                    if (editing && supplier == null) errors.Add("Supplier was not found for this store.");
                    if (obj.SUPP_CODE.Length == 0 || obj.SUPP_CODE.Length > 10) errors.Add("Enter a valid supplier code.");
                    if (obj.SUPP_NAME.Length == 0 || obj.SUPP_NAME_ENG.Length == 0 ||
                        obj.SUPP_NAME.Length > 150 || obj.SUPP_NAME_ENG.Length > 150)
                        errors.Add("Enter both supplier names using up to 150 characters each.");
                    if (obj.Phone.Length != 0 && (obj.Phone.Length != 8 || obj.Phone.Any(c => c < '0' || c > '9')))
                        errors.Add("Enter exactly 8 digits for the phone number.");
                    if (!editing && db.POS_Suppliers.Any(x => x.SUPP_CODE == obj.SUPP_CODE))
                        errors.Add("Supplier code already exists. Click Clear to get a new code.");
                    var other = StoreSuppliers(db).Where(x => x.SUPP_CODE != obj.SUPP_CODE);
                    var name = obj.SUPP_NAME.ToLowerInvariant();
                    var nameEn = obj.SUPP_NAME_ENG.ToLowerInvariant();
                    if (other.Any(x => (x.SUPP_NAME ?? "").ToLower() == name || (x.SUPP_NAME_ENG ?? "").ToLower() == name))
                        errors.Add("Supplier Name already exists");
                    if (other.Any(x => (x.SUPP_NAME ?? "").ToLower() == nameEn || (x.SUPP_NAME_ENG ?? "").ToLower() == nameEn))
                        errors.Add("Supplier Name Eng already exists");
                    if (obj.Phone.Length > 0 && other.Any(x => x.Phone == obj.Phone)) errors.Add("PhoneNoAlready");

                    if (errors.Count > 0)
                    {
                        ViewBag.Error = string.Join(", ", errors);
                    }
                    else
                    {
                        if (!editing)
                        {
                            supplier = new POS_Suppliers { SUPP_CODE = obj.SUPP_CODE, StoreCode = StoreCode };
                            db.POS_Suppliers.Add(supplier);
                        }
                        supplier.SUPP_NAME = obj.SUPP_NAME;
                        supplier.SUPP_NAME_ENG = obj.SUPP_NAME_ENG;
                        supplier.Phone = obj.Phone;
                        db.SaveChanges();

                        db.Database.ExecuteSqlCommand("EXEC dbo.usp_SetNumericSupplierLedger @company,@supplier;",
                            new SqlParameter("@company", company), new SqlParameter("@supplier", supplier.id));
                        tx.Commit();
                        ViewBag.Message = editing ? "Updated Successfully" : "Saved Successfully";
                    }
                }
                return PartialView("_SupplierPartial", SupplierRows(db, StoreSuppliers(db)));
            }
        }

        [HttpGet]
        public ActionResult BindSuppCode(string id)
        {
            using (var db = new POSDBMEntities())
            {
                int max = db.Database.SqlQuery<int>("SELECT ISNULL(MAX(TRY_CONVERT(int,SUPP_CODE)),0) FROM dbo.POS_Suppliers").Single();
                return Json((max + 1).ToString("D4"), JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Delete(string[] deleteSupp)
        {
            if (StoreCode.Length == 0) return HttpNotFound();
            using (var db = new POSDBMEntities())
            {
                foreach (var code in deleteSupp ?? new string[0])
                {
                    var supplier = StoreSuppliers(db).FirstOrDefault(x => x.SUPP_CODE == code);
                    if (supplier == null) continue;
                    if (db.POS_Purchase.Any(x => x.SUPP_CODE == code) ||
                        db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_SupplierAccount WHERE SupplierId=@id",
                            new SqlParameter("@id", supplier.id)).Single() != 0)
                    {
                        ViewBag.Error = "Suppliers with transactions or linked accounts cannot be deleted.";
                        continue;
                    }
                    db.POS_Suppliers.Remove(supplier);
                    ViewBag.Message = "Deleted Successfully";
                }
                db.SaveChanges();
                return PartialView("_SupplierPartial", SupplierRows(db, StoreSuppliers(db)));
            }
        }

        public ActionResult GetSupplier(string SuppCode)
        {
            if (StoreCode.Length == 0) return HttpNotFound();
            using (var db = new POSDBMEntities())
                return Json(StoreSuppliers(db).AsNoTracking().FirstOrDefault(x => x.SUPP_CODE == SuppCode), JsonRequestBehavior.AllowGet);
        }

        public ActionResult SuppSearch(string SuppSearch)
        {
            if (StoreCode.Length == 0) return HttpNotFound();
            string search = (SuppSearch ?? "").Trim();
            using (var db = new POSDBMEntities())
                return PartialView("_SupplierPartial", SupplierRows(db, StoreSuppliers(db).Where(x =>
                    x.SUPP_NAME.Contains(search) || x.SUPP_NAME_ENG.Contains(search) ||
                    x.SUPP_CODE.Contains(search) || x.Phone.Contains(search))));
        }
    }
}
