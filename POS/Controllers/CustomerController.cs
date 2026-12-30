using System;
using System.Data;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Web.Mvc;
using POS.Models;

namespace POS.Controllers
{
    public sealed class CustomerController : Controller
    {
        private string Caption(string english, string arabic)
        {
            return Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                ? arabic : english;
        }

        public sealed class AddCustomerForm
        {
            public int? CustomerId { get; set; }
            public string Search { get; set; }
            public int Page { get; set; } = 1;
            public int TotalPages { get; set; }
            public List<POS_ShareHolder> Customers { get; set; }
            public int? CustomerNumber { get; set; }
            public int? SuggestedNumber { get; set; }
            public string CustomerName { get; set; }
            public string Mobile { get; set; }
            public decimal OpeningBalance { get; set; }
            public bool OpeningBalanceLocked { get; set; }
            public decimal? CreditLimit { get; set; }
        }

        private static bool IsOpeningBalanceLocked(POSDBMEntities db, int customerId, int? customerNumber)
        {
            if (customerNumber > 0 && db.POS_DayMast.Any(invoice =>
                invoice.Ds_CustCode == customerNumber && invoice.Ds_InvoiceNo > 0))
                return true;

            return db.Database.SqlQuery<int>(@"
IF COL_LENGTH(N'dbo.POS_CustomerPayment',N'OpeningBalanceApplied') IS NULL
    SELECT 0;
ELSE
    EXEC sys.sp_executesql N'SELECT CASE WHEN EXISTS (
        SELECT 1 FROM dbo.POS_CustomerPayment WHERE CustomerId=@id AND OpeningBalanceApplied>0
    ) THEN 1 ELSE 0 END;', N'@id int', @id;",
                new System.Data.SqlClient.SqlParameter("@id", customerId)).Single() == 1;
        }

        private static int? NextNumber(POSDBMEntities db, bool lockForInsert)
        {
            int last = lockForInsert
                ? db.Database.SqlQuery<int>("SELECT ISNULL(MAX(Custno),0) FROM dbo.POS_ShareHolder WITH (UPDLOCK,HOLDLOCK);").Single()
                : db.POS_ShareHolder.Max(x => x.Custno) ?? 0;
            return last == int.MaxValue ? (int?)null : Math.Max(0, last) + 1;
        }

        private ActionResult CustomerView(AddCustomerForm form)
        {
            using (var db = new POSDBMEntities())
            {
                const int pageSize = 25;
                if (form.CustomerId.HasValue)
                {
                    var selected = db.POS_ShareHolder.AsNoTracking().FirstOrDefault(x => x.id == form.CustomerId.Value);
                    if (selected != null && IsOpeningBalanceLocked(db, selected.id, selected.Custno))
                    {
                        form.OpeningBalanceLocked = true;
                        form.OpeningBalance = selected.OpeningBalance;
                        ModelState.Remove("OpeningBalance");
                    }
                }
                form.Search = (form.Search ?? "").Trim();
                if (form.Search.Length > 100) form.Search = form.Search.Substring(0, 100);
                var customers = db.POS_ShareHolder.AsNoTracking().AsQueryable();
                if (form.Search.Length > 0)
                {
                    string term = form.Search;
                    customers = customers.Where(x => x.CustomerName.Contains(term) || x.MobileNo.Contains(term) ||
                        System.Data.Entity.SqlServer.SqlFunctions.StringConvert((double?)x.Custno).Trim().Contains(term));
                }

                form.TotalPages = Math.Max(1, (int)Math.Ceiling(customers.Count() / (double)pageSize));
                form.Page = Math.Max(1, Math.Min(form.Page, form.TotalPages));
                form.Customers = customers.OrderByDescending(x => x.Custno).ThenByDescending(x => x.id)
                    .Skip((form.Page - 1) * pageSize).Take(pageSize).ToList();
                return View("Index", form);
            }
        }

        [HttpGet]
        public ActionResult Index(string search = null, int page = 1, int? customerId = null)
        {
            using (var db = new POSDBMEntities())
            {
                var form = new AddCustomerForm { Search = search, Page = page };
                if (customerId.HasValue)
                {
                    var customer = db.POS_ShareHolder.Find(customerId.Value);
                    if (customer == null) return HttpNotFound();
                    form.CustomerId = customer.id;
                    form.CustomerNumber = customer.Custno;
                    form.CustomerName = customer.CustomerName;
                    form.Mobile = customer.MobileNo;
                    form.OpeningBalance = customer.OpeningBalance;
                    form.CreditLimit = customer.CreditLimit;
                }
                else
                {
                    form.CustomerNumber = form.SuggestedNumber = NextNumber(db, false);
                }
                return CustomerView(form);
            }
        }

        [HttpGet]
        public ActionResult FindByNumber(int? customerNumber)
        {
            if (!customerNumber.HasValue || customerNumber.Value <= 0)
                return new HttpStatusCodeResult(400);

            Response.Cache.SetNoStore();
            using (var db = new POSDBMEntities())
            {
                var matches = db.POS_ShareHolder.AsNoTracking().Where(x => x.Custno == customerNumber)
                    .Select(x => new { x.id, x.CustomerName, x.MobileNo, x.OpeningBalance, x.CreditLimit })
                    .Take(2).ToList();
                if (matches.Count > 1)
                    return new HttpStatusCodeResult(409, "Multiple customers have this number.");

                var customer = matches.SingleOrDefault();
                if (customer == null) return Json(new { found = false }, JsonRequestBehavior.AllowGet);
                return Json(new
                {
                    found = true,
                    customer.id,
                    customer.CustomerName,
                    customer.MobileNo,
                    openingBalance = customer.OpeningBalance.ToString("0.000"),
                    creditLimit = customer.CreditLimit?.ToString("0.000"),
                    openingBalanceLocked = IsOpeningBalanceLocked(db, customer.id, customerNumber)
                }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Index(AddCustomerForm form)
        {
            form.CustomerName = (form.CustomerName ?? "").Trim();
            form.Mobile = (form.Mobile ?? "").Trim();
            if (!form.CustomerId.HasValue && (!form.CustomerNumber.HasValue || form.CustomerNumber.Value <= 0))
                ModelState.AddModelError("CustomerNumber", Caption("Enter a positive customer number.", "أدخل رقم عميل أكبر من صفر."));
            if (form.CustomerName.Length == 0 || form.CustomerName.Length > 50)
                ModelState.AddModelError("CustomerName", Caption("Enter a customer name using up to 50 characters.", "أدخل اسم العميل بما لا يتجاوز 50 حرفًا."));
            if (form.Mobile.Length < 5 || form.Mobile.Length > 10 || form.Mobile.Any(c => c < '0' || c > '9'))
                ModelState.AddModelError("Mobile", Caption("Enter a mobile number of 5 to 10 digits.", "أدخل رقم جوال من 5 إلى 10 أرقام."));

            if (form.OpeningBalance < -999999999999999.999m ||
                form.OpeningBalance > 999999999999999.999m ||
                decimal.Round(form.OpeningBalance, 3) != form.OpeningBalance)
                ModelState.AddModelError("OpeningBalance", Caption("Enter an opening balance with up to 15 whole digits and three decimal places.", "أدخل رصيدًا افتتاحيًا بحد أقصى 15 رقمًا صحيحًا وثلاث منازل عشرية."));

            if (form.CreditLimit.HasValue &&
                (form.CreditLimit.Value < 0 || form.CreditLimit.Value > 999999999999999.999m ||
                 decimal.Round(form.CreditLimit.Value, 3) != form.CreditLimit.Value))
                ModelState.AddModelError("CreditLimit", Caption("Enter a non-negative credit limit with up to three decimal places.", "أدخل حدًا ائتمانيًا غير سالب وبحد أقصى ثلاث منازل عشرية."));

            if (!ModelState.IsValid) return CustomerView(form);

            try
            {
                using (var db = new POSDBMEntities())
                using (var transaction = db.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    // Serialize number allocation and hold the duplicate checks until insert.
                    int? next = NextNumber(db, true);
                    var customer = form.CustomerId.HasValue ? db.POS_ShareHolder.Find(form.CustomerId.Value) : null;
                    if (form.CustomerId.HasValue && customer == null) return HttpNotFound();
                    if (customer != null && customer.Custno != form.CustomerNumber)
                        ModelState.AddModelError("CustomerNumber", Caption("Customer number changed. Reload the customer before saving.", "تغير رقم العميل. أعد تحميل بيانات العميل قبل الحفظ."));

                    int? number = customer != null ? customer.Custno : form.CustomerNumber;
                    if (customer == null && db.POS_ShareHolder.Any(x => x.Custno == number))
                    {
                        if (form.SuggestedNumber == number && next.HasValue)
                            number = next.Value;
                        else
                            ModelState.AddModelError("CustomerNumber", Caption("This customer number is already in use.", "رقم العميل مستخدم بالفعل."));
                    }

                    if (db.POS_ShareHolder.Any(x => x.id != (form.CustomerId ?? 0) && x.MobileNo.Trim() == form.Mobile))
                        ModelState.AddModelError("Mobile", Caption("A customer with this mobile number already exists.", "يوجد عميل مسجل بهذا الرقم بالفعل."));

                    if (ModelState.IsValid)
                    {
                        if (customer == null)
                        {
                            customer = new POS_ShareHolder
                            {
                                Custno = number,
                                OpeningBalance = form.OpeningBalance,
                                Purchaseamt = form.OpeningBalance
                            };
                            db.POS_ShareHolder.Add(customer);
                        }
                        else if (!IsOpeningBalanceLocked(db, customer.id, customer.Custno))
                        {
                            if (customer.OpeningBalance != form.OpeningBalance ||
                                customer.Purchaseamt.GetValueOrDefault() == 0)
                                customer.Purchaseamt = form.OpeningBalance;
                            customer.OpeningBalance = form.OpeningBalance;
                        }
                        customer.CustomerName = form.CustomerName;
                        customer.MobileNo = form.Mobile;
                        customer.CreditLimit = form.CreditLimit;
                        db.SaveChanges();
                        transaction.Commit();
                        TempData["CustomerSaved"] = form.CustomerId.HasValue ? Caption("Customer updated successfully.", "تم تحديث بيانات العميل بنجاح.")
                            : string.Format(Caption("Customer {0} saved successfully.", "تم حفظ العميل رقم {0} بنجاح."), number);
                        return RedirectToAction("Index", new { search = form.Search, page = form.Page });
                    }
                }
            }
            catch (Exception exception) when (exception.GetBaseException() is SqlException)
            {
                var sqlError = (SqlException)exception.GetBaseException();
                if (sqlError.Number != 1205 && sqlError.Number != 2601 && sqlError.Number != 2627) throw;
                ModelState.AddModelError("", Caption("Customer could not be saved because the record changed. Review the values and retry.", "تعذر حفظ العميل بسبب تغيير السجل. راجع البيانات وحاول مرة أخرى."));

            }
            return CustomerView(form);
        }
    }
}
