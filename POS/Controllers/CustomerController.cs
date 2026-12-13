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
                }
                else
                {
                    form.CustomerNumber = form.SuggestedNumber = NextNumber(db, false);
                }
                return CustomerView(form);
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Index(AddCustomerForm form)
        {
            form.CustomerName = (form.CustomerName ?? "").Trim();
            form.Mobile = (form.Mobile ?? "").Trim();
            if (!form.CustomerId.HasValue && (!form.CustomerNumber.HasValue || form.CustomerNumber.Value <= 0))
                ModelState.AddModelError("CustomerNumber", "Enter a positive customer number.");
            if (form.CustomerName.Length == 0 || form.CustomerName.Length > 50)
                ModelState.AddModelError("CustomerName", "Enter a customer name using up to 50 characters.");
            if (form.Mobile.Length < 5 || form.Mobile.Length > 10 || form.Mobile.Any(c => c < '0' || c > '9'))
                ModelState.AddModelError("Mobile", "Enter a mobile number of 5 to 10 digits.");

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

                    int? number = customer != null ? customer.Custno : form.CustomerNumber;
                    if (customer == null && db.POS_ShareHolder.Any(x => x.Custno == number))
                    {
                        if (form.SuggestedNumber == number && next.HasValue)
                            number = next.Value;
                        else
                            ModelState.AddModelError("CustomerNumber", "This customer number is already in use.");
                    }

                    if (db.POS_ShareHolder.Any(x => x.id != (form.CustomerId ?? 0) && x.MobileNo.Trim() == form.Mobile))
                        ModelState.AddModelError("Mobile", "A customer with this mobile number already exists.");

                    if (ModelState.IsValid)
                    {
                        if (customer == null)
                        {
                            customer = new POS_ShareHolder { Custno = number, Purchaseamt = 0 };
                            db.POS_ShareHolder.Add(customer);
                        }
                        customer.CustomerName = form.CustomerName;
                        customer.MobileNo = form.Mobile;
                        db.SaveChanges();
                        transaction.Commit();
                        TempData["CustomerSaved"] = form.CustomerId.HasValue ? "Customer updated successfully."
                            : "Customer " + number + " saved successfully.";
                        return RedirectToAction("Index", new { search = form.Search, page = form.Page });
                    }
                }
            }
            catch (Exception exception) when (exception.GetBaseException() is SqlException)
            {
                var sqlError = (SqlException)exception.GetBaseException();
                if (sqlError.Number != 1205 && sqlError.Number != 2601 && sqlError.Number != 2627) throw;
                ModelState.AddModelError("", "Customer could not be saved because the record changed. Review the values and retry.");

            }
            return CustomerView(form);
        }
    }
}
