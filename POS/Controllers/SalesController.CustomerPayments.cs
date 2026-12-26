using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Web.Mvc;
using POS.Models;

namespace POS.Controllers
{
    public partial class SalesController
    {
        private POS_ShareHolder ResolvePosCreditCustomer(int selectedId, string name, string mobile)
        {
            if (selectedId > 0)
            {
                var selected = db.POS_ShareHolder.SingleOrDefault(x => x.id == selectedId && x.Custno > 0);
                if (selected == null)
                    throw new InvalidOperationException("The selected customer is unavailable. Select the customer again.");
                return selected;
            }

            if (name.Length == 0 || name.Length > 50 || mobile.Length < 5 || mobile.Length > 10 ||
                mobile.Any(c => c < '0' || c > '9'))
                throw new InvalidOperationException("Enter a customer name of up to 50 characters and a mobile number of 5 to 10 digits.");

            // The sale's Serializable transaction keeps lookup, numbering and insert together.
            var matches = db.POS_ShareHolder.Where(x => x.MobileNo.Trim() == mobile).Take(2).ToList();
            if (matches.Count > 1)
                throw new InvalidOperationException("More than one customer uses this mobile number. Select the correct customer.");
            if (matches.Count == 1 && matches[0].Custno > 0)
                return matches[0];
            if (matches.Count == 1)
                throw new InvalidOperationException("The existing customer needs a valid customer number.");

            var customer = new POS_ShareHolder
            {
                CustomerName = name,
                MobileNo = mobile,
                Custno = (db.POS_ShareHolder.Max(x => x.Custno) ?? 0) + 1,
                Purchaseamt = 0
            };
            db.POS_ShareHolder.Add(customer);
            db.SaveChanges();
            return customer;
        }

        public sealed class PosCreditInvoice
        {
            public int Id { get; set; }
            public int InvoiceNo { get; set; }
            public int PosNo { get; set; }
            public int DateNo { get; set; }
            public decimal Total { get; set; }
            public decimal Paid { get; set; }
            public bool IsOpeningBalance => Id == 0;
            public decimal Outstanding => Total - Paid;
        }

        public sealed class PosCreditReceipt
        {
            public int Id { get; set; }
            public DateTime PaidUtc { get; set; }
            public decimal Amount { get; set; }
            public string Method { get; set; }
            public DateTime? ReversedUtc { get; set; }
            public string ReversalReason { get; set; }
        }

        public sealed class PosCreditPaymentPage
        {
            public string Query { get; set; }
            public string CustomerNumber { get; set; }
            public string CustomerName { get; set; }
            public string Mobile { get; set; }
            public bool HasSearch => Query.Length + CustomerNumber.Length + CustomerName.Length + Mobile.Length > 0;
            public bool Installed { get; set; }
            public POS_ShareHolder Customer { get; set; }
            public List<CreditCustomerRow> Matches { get; set; } = new List<CreditCustomerRow>();
            public List<PosCreditInvoice> Invoices { get; set; } = new List<PosCreditInvoice>();
            public List<PosCreditReceipt> Receipts { get; set; } = new List<PosCreditReceipt>();
        }

        internal static void ApplyReceiptCustomerDue(Microsoft.Reporting.WebForms.LocalReport report,
            POSDBMEntities database, string store, object posNumber, object invoiceNumber, string language)
        {
            if (string.IsNullOrWhiteSpace(store) || !int.TryParse(Convert.ToString(posNumber), out int pos) ||
                !int.TryParse(Convert.ToString(invoiceNumber), out int invoice))
                return;

            decimal? due;
            try
            {
                due = database.Database.SqlQuery<decimal?>(@"
IF COL_LENGTH(N'dbo.POS_DayMast', N'PosCreditCustomerId') IS NULL
    OR OBJECT_ID(N'dbo.POS_CustomerPayment',N'U') IS NULL
    OR OBJECT_ID(N'dbo.POS_CustomerPaymentAllocation',N'U') IS NULL
    OR OBJECT_ID(N'dbo.vw_PosCustomerOpeningDue',N'V') IS NULL
BEGIN
    SELECT CAST(NULL AS decimal(18,3));
    RETURN;
END;

EXEC sys.sp_executesql N'
SELECT CONVERT(decimal(18,3), COALESCE(SUM(CASE WHEN h.Ds_Amount > COALESCE(p.Paid,0)
    THEN h.Ds_Amount - COALESCE(p.Paid,0) ELSE 0 END),0)) + ISNULL(MAX(o.Outstanding),0)
FROM dbo.POS_DayMast receipt
OUTER APPLY (
    SELECT MIN(c.id) AS CustomerId
    FROM dbo.POS_ShareHolder c
    WHERE receipt.Ds_CustCode > 0 AND c.Custno=receipt.Ds_CustCode
    HAVING COUNT(*)=1
) customer
LEFT JOIN dbo.vw_PosCustomerOpeningDue o ON o.CustomerId=COALESCE(receipt.PosCreditCustomerId,customer.CustomerId)
LEFT JOIN dbo.POS_DayMast h
    ON h.Store_No=receipt.Store_No AND h.PosCreditCustomerId=COALESCE(receipt.PosCreditCustomerId,customer.CustomerId)
   AND h.Ds_PayMode=''CREDIT'' AND ISNULL(h.Ds_Cancel,0)=0 AND h.Ds_Amount>0
OUTER APPLY (
    SELECT SUM(a.Amount) AS Paid FROM dbo.POS_CustomerPaymentAllocation a
    JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId AND r.ReversedUtc IS NULL
    WHERE a.InvoiceId=h.id
) p
WHERE receipt.Store_No=@store AND receipt.Ds_PosNo=@pos AND receipt.Ds_InvoiceNo=@invoice
  AND COALESCE(receipt.PosCreditCustomerId,customer.CustomerId) IS NOT NULL
GROUP BY receipt.id;',
N'@store nvarchar(64), @pos int, @invoice int', @store,@pos,@invoice;",
                    new SqlParameter("@store", store.Trim()), new SqlParameter("@pos", pos),
                    new SqlParameter("@invoice", invoice)).SingleOrDefault();
            }
            catch (SqlException ex)
            {
                System.Diagnostics.Trace.TraceWarning("Receipt customer due lookup failed: {0}", ex.Number);
                return;
            }

            if (!due.HasValue) return;
            bool arabic = string.Equals(language, "arb", StringComparison.OrdinalIgnoreCase) ||
                (language ?? "").StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            string label = arabic ? "المبلغ المستحق على العميل" : "Customer Due";
            report.SetParameters(new Microsoft.Reporting.WebForms.ReportParameter("CustomerDueText",
                label + ": " + due.Value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " KD"));
        }

        private List<PosCreditInvoice> PosCreditInvoices(string store, int customerId)
        {
            return db.Database.SqlQuery<PosCreditInvoice>(@"
SELECT h.id AS Id, h.Ds_InvoiceNo AS InvoiceNo, h.Ds_PosNo AS PosNo, h.Ds_DateNo AS DateNo,
       CONVERT(decimal(18,3), h.Ds_Amount) AS Total, CONVERT(decimal(18,3), ISNULL(p.Paid,0)) AS Paid
FROM dbo.POS_DayMast h
OUTER APPLY (
    SELECT SUM(a.Amount) AS Paid
    FROM dbo.POS_CustomerPaymentAllocation a
    JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId AND r.ReversedUtc IS NULL
    WHERE a.InvoiceId=h.id
) p
WHERE h.Store_No=@store AND h.PosCreditCustomerId=@customer AND h.Ds_PayMode='CREDIT'
  AND ISNULL(h.Ds_Cancel,0)=0 AND h.Ds_Amount>0
UNION ALL
SELECT 0,0,0,0,CONVERT(decimal(18,3),Total),Paid
FROM dbo.vw_PosCustomerOpeningDue WHERE CustomerId=@customer
ORDER BY DateNo,Id;",
                new SqlParameter("@store", store), new SqlParameter("@customer", customerId)).ToList();
        }

        [HttpGet]
        public JsonResult CustomerDue(int customerId)
        {
            Response.Cache.SetNoStore();
            string store = GetStoreNo();
            if (Session["UserName"] == null || customerId <= 0 || string.IsNullOrWhiteSpace(store) || !CreditSalesEnabled())
                return Json(new { available = false }, JsonRequestBehavior.AllowGet);

            decimal amount = PosCreditInvoices(store, customerId)
                .Sum(invoice => Math.Max(0, invoice.Outstanding));
            return Json(new { available = true, amount }, JsonRequestBehavior.AllowGet);
        }

        [HttpGet]
        public ActionResult CustomerPayments(string q = null, int customerId = 0, string customerNumber = null, string customerName = null, string mobile = null)
        {
            var model = new PosCreditPaymentPage
            {
                Query = (q ?? "").Trim(),
                CustomerNumber = (customerNumber ?? "").Trim(),
                CustomerName = (customerName ?? "").Trim(),
                Mobile = (mobile ?? "").Trim(),
                Installed = CreditSalesEnabled()
            };
            if (!model.Installed) return View(model);
            if (customerId > 0)
                model.Customer = db.POS_ShareHolder.SingleOrDefault(x => x.id == customerId);
            if (model.Customer != null)
            {
                model.Invoices = PosCreditInvoices(GetStoreNo(), customerId);
                model.Receipts = db.Database.SqlQuery<PosCreditReceipt>(@"
SELECT Id,PaidUtc,Amount,Method,ReversedUtc,ReversalReason FROM dbo.POS_CustomerPayment
WHERE StoreCode=@store AND CustomerId=@customer ORDER BY Id DESC;",
                    new SqlParameter("@store", GetStoreNo()), new SqlParameter("@customer", customerId)).ToList();
            }
            else if (model.HasSearch && model.Query.Length <= 100 && model.CustomerNumber.Length <= 20 &&
                model.CustomerName.Length <= 100 && model.Mobile.Length <= 20)
            {
                model.Matches = db.Database.SqlQuery<CreditCustomerRow>(@"
SELECT TOP (50) id AS Id,Custno AS CustomerNo,CustomerName AS NameEn,MobileNo
FROM dbo.POS_ShareHolder
WHERE Custno>0
  AND (@q=N'' OR CHARINDEX(@q,CustomerName)>0 OR CHARINDEX(@q,MobileNo)>0 OR CONVERT(nvarchar(20),Custno)=@q)
  AND (@number=N'' OR CHARINDEX(@number,CONVERT(nvarchar(20),Custno))>0)
  AND (@name=N'' OR CHARINDEX(@name,CustomerName)>0)
  AND (@mobile=N'' OR CHARINDEX(@mobile,MobileNo)>0)
ORDER BY CustomerName,id;", new SqlParameter("@q", model.Query),
                    new SqlParameter("@number", model.CustomerNumber), new SqlParameter("@name", model.CustomerName),
                    new SqlParameter("@mobile", model.Mobile)).ToList();
            }
            return View(model);
        }

        private void LockPosCustomerPayments(int customerId)
        {
            db.Database.ExecuteSqlCommand(@"
DECLARE @result int, @resource nvarchar(255)=CONCAT(N'POSCustomerPayment:',@customer);
EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @result<0 THROW 56590,'Customer payment is busy. Try again.',1;",
                new SqlParameter("@customer", customerId));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveCustomerPayment(int customerId, Guid requestId, string method, decimal? amount,
            int[] invoiceIds = null, decimal?[] allocations = null, bool payAll = false, decimal? expectedOutstanding = null)
        {
            string store = GetStoreNo();
            string cashier = Convert.ToString(Session["UserName"]);
            if (customerId <= 0 || requestId == Guid.Empty || string.IsNullOrWhiteSpace(store) ||
                !new[] { "Cash", "Knet", "Link" }.Contains(method) || !CreditSalesEnabled())
                return new HttpStatusCodeResult(400);

            if (!ModelState.IsValid)
            {
                TempData["PosPaymentError"] = "Enter valid payment amounts.";
                return RedirectToAction("CustomerPayments", new { customerId });
            }

            try
            {
                using (var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    LockPosCustomerPayments(customerId);
                    int receipt = db.Database.SqlQuery<int>(@"
SELECT Id FROM dbo.POS_CustomerPayment WHERE RequestId=@request AND StoreCode=@store AND CustomerId=@customer;",
                        new SqlParameter("@request", requestId), new SqlParameter("@store", store),
                        new SqlParameter("@customer", customerId)).SingleOrDefault();
                    if (receipt == 0)
                    {
                        if (!db.Database.SqlQuery<int>(
                            "SELECT id FROM dbo.POS_ShareHolder WITH (HOLDLOCK) WHERE id=@id",
                            new SqlParameter("@id", customerId)).Any())
                            throw new InvalidOperationException("Select a valid customer.");

                        var open = PosCreditInvoices(store, customerId).Where(x => x.Outstanding > 0).ToList();
                        decimal outstanding = open.Sum(x => x.Outstanding);
                        if (payAll && (!expectedOutstanding.HasValue || expectedOutstanding.Value != outstanding))
                            throw new InvalidOperationException("The outstanding balance changed. Review it before collecting payment.");

                        bool manual = !payAll && allocations != null && allocations.Any(x => x.HasValue && x.Value != 0);
                        if (manual && (invoiceIds == null || invoiceIds.Length != allocations.Length ||
                            invoiceIds.Distinct().Count() != invoiceIds.Length))
                            throw new InvalidOperationException("Invoice selections are invalid.");

                        var applied = new Dictionary<int, decimal>();
                        decimal remaining = payAll ? outstanding : amount.GetValueOrDefault();
                        if (!manual && (remaining <= 0 || remaining > outstanding ||
                            decimal.Round(remaining, 3) != remaining))
                            throw new InvalidOperationException("Enter an amount within the outstanding total, with up to three decimals.");

                        if (manual)
                        {
                            var balances = open.ToDictionary(x => x.Id, x => x.Outstanding);
                            for (int index = 0; index < allocations.Length; index++)
                            {
                                decimal value = allocations[index] ?? 0;
                                if (value == 0) continue;
                                if (value < 0 || decimal.Round(value, 3) != value ||
                                    !balances.TryGetValue(invoiceIds[index], out var balance) || value > balance)
                                throw new InvalidOperationException("An allocation exceeds the current outstanding balance or has an invalid amount.");
                                applied.Add(invoiceIds[index], value);
                            }
                            if (amount.HasValue && amount.Value != applied.Values.Sum())
                                throw new InvalidOperationException("The payment amount must equal the invoice allocations.");
                            var openingDue = open.FirstOrDefault(x => x.IsOpeningBalance);
                            if (openingDue != null && applied.Keys.Any(id => id != 0) &&
                                (!applied.TryGetValue(0, out var appliedToOpening) || appliedToOpening != openingDue.Outstanding))
                                throw new InvalidOperationException("Clear the remaining opening balance before applying a payment to credit invoices.");
                        }
                        else
                        {
                            foreach (var invoice in open.OrderByDescending(x => x.IsOpeningBalance))
                            {
                                if (remaining == 0) break;
                                decimal allocation = Math.Min(remaining, invoice.Outstanding);
                                applied.Add(invoice.Id, allocation);
                                remaining -= allocation;
                            }
                        }

                        receipt = db.Database.SqlQuery<int>(@"
DECLARE @shift int;
IF @pos > 0
    SELECT @shift = ISNULL(MAX(Ds_RecNo), 0) + 1
    FROM dbo.POS_DaySummary WITH (UPDLOCK, HOLDLOCK)
    WHERE Store_No = @store AND Ds_PosNo = @pos;

INSERT dbo.POS_CustomerPayment(RequestId,StoreCode,CustomerId,Amount,Method,Cashier,CollectionPosNo,CollectionShiftNo,OpeningBalanceApplied)
OUTPUT inserted.Id VALUES(@request,@store,@customer,@amount,@method,@cashier,NULLIF(@pos,0),@shift,@opening);",
                            new SqlParameter("@request", requestId), new SqlParameter("@store", store),
                            new SqlParameter("@customer", customerId), new SqlParameter("@amount", applied.Values.Sum()),
                            new SqlParameter("@method", method), new SqlParameter("@cashier", cashier),
                            new SqlParameter("@pos", GetPosNo()),
                            new SqlParameter("@opening", applied.TryGetValue(0, out var opening) ? opening : 0m)).Single();
                        foreach (var entry in applied.Where(entry => entry.Key != 0))
                            db.Database.ExecuteSqlCommand(@"
INSERT dbo.POS_CustomerPaymentAllocation(PaymentId,InvoiceId,Amount) VALUES(@payment,@invoice,@amount);",
                                new SqlParameter("@payment", receipt), new SqlParameter("@invoice", entry.Key),
                                new SqlParameter("@amount", entry.Value));
                    }
                    tx.Commit();
                    TempData["PosPaymentMessage"] = "Payment receipt " + receipt + " saved.";
                }
            }
            catch (InvalidOperationException ex)
            {
                TempData["PosPaymentError"] = ex.Message;
            }
            catch (SqlException ex) when (ex.Number == 56590 || ex.Number == 2601 || ex.Number == 2627)
            {
                TempData["PosPaymentError"] = "Payment could not be saved. Refresh the outstanding balances and try again.";
            }
            return RedirectToAction("CustomerPayments", new { customerId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseCustomerPayment(int customerId, int receiptId, string reason)
        {
            string store = GetStoreNo();
            reason = (reason ?? "").Trim();
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            if (customerId <= 0 || receiptId <= 0 || string.IsNullOrWhiteSpace(store) ||
                reason.Length == 0 || reason.Length > 200 || !CreditSalesEnabled())
                return new HttpStatusCodeResult(400);

            using (var tx = db.Database.BeginTransaction())
            {
                LockPosCustomerPayments(customerId);
                int affected = db.Database.ExecuteSqlCommand(@"
UPDATE dbo.POS_CustomerPayment SET ReversedUtc=SYSUTCDATETIME(),ReversedBy=@cashier,ReversalReason=@reason
WHERE Id=@receipt AND StoreCode=@store AND CustomerId=@customer AND ReversedUtc IS NULL;",
                    new SqlParameter("@cashier", Convert.ToString(Session["UserName"])), new SqlParameter("@reason", reason),
                    new SqlParameter("@receipt", receiptId), new SqlParameter("@store", store),
                    new SqlParameter("@customer", customerId));
                tx.Commit();
                if (affected == 1) TempData["PosPaymentMessage"] = "Receipt reversed. Invoice balances have been restored.";
                else TempData["PosPaymentError"] = "Receipt is unavailable or was already reversed.";
            }
            return RedirectToAction("CustomerPayments", new { customerId });
        }
    }
}
