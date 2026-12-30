using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Web.Mvc;
using Microsoft.Reporting.WebForms;
using POS.Models;

namespace POS.Controllers
{
    public sealed class CustomerStatementController : Controller
    {
        public sealed class StatementPage
        {
            public string Search { get; set; }
            public string Store { get; set; }
            public POS_ShareHolder Customer { get; set; }
            public List<POS_ShareHolder> Matches { get; set; }
            public List<Entry> Entries { get; set; } = new List<Entry>();
            public decimal TotalPurchase { get; set; }
            public decimal TotalDue { get; set; }
            public decimal PaidAtSale => Entries.Where(x => x.Kind == 0).Sum(x => x.Amount);
            public decimal Receipts => Entries.Where(x => x.Kind == 1).Sum(x => x.Amount);
        }

        public sealed class Entry
        {
            public int Kind { get; set; }
            public int? InvoiceId { get; set; }
            public int? InvoiceNo { get; set; }
            public int? PosNo { get; set; }
            public int? ReceiptNo { get; set; }
            public DateTime? EntryDate { get; set; }
            public decimal Amount { get; set; }
            public string Cashier { get; set; }
            public string PaymentType { get; set; }
            public string Purpose { get; set; }
            public string ReferenceNo => ReceiptNo.HasValue ? "Receipt #" + ReceiptNo.Value :
                (InvoiceNo.HasValue ? PosNo + " / " + InvoiceNo : "-");
        }

        [HttpGet]
        public ActionResult Index(string search, int? customerId)
        {
            Response.Cache.SetNoStore();
            string store = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            if (store.Length == 0) return new HttpStatusCodeResult(403);

            search = (search ?? "").Trim();
            if (search.Length > 100) search = search.Substring(0, 100);
            using (var db = new POSDBMEntities())
            {
                int number;
                int? customerNumber = int.TryParse(search, out number) ? (int?)number : null;
                var customers = db.POS_ShareHolder.AsNoTracking().Where(x => x.Custno > 0);
                var matches = customers;
                if (search.Length > 0)
                    matches = matches.Where(x => x.Custno == customerNumber ||
                        x.CustomerName.Contains(search) || x.MobileNo.Contains(search));

                var page = new StatementPage { Search = search, Store = store };
                if (customerId.HasValue)
                {
                    if (!LoadStatement(db, page, customerId.Value)) return HttpNotFound();
                }
                page.Matches = matches.OrderBy(x => x.Custno).ThenBy(x => x.id).Take(30).ToList();
                return View(page);
            }
        }

        [HttpGet]
        public ActionResult Print(int customerId)
        {
            Response.Cache.SetNoStore();
            string store = Convert.ToString(Session["StoreCode"] ?? Session["Storeno"]).Trim();
            if (store.Length == 0) return new HttpStatusCodeResult(403);

            var page = new StatementPage { Store = store };
            using (var db = new POSDBMEntities())
                if (!LoadStatement(db, page, customerId)) return HttpNotFound();

            return PrintStatement(page, Session, Response);
        }

        internal static ActionResult PrintStatement(StatementPage page, System.Web.HttpSessionStateBase session,
            System.Web.HttpResponseBase response)
        {
            string store = page.Store;
            var rows = new DataTable();
            foreach (string column in new[] { "SerialNo", "CustomerNo", "Mobile", "InvoiceNo", "EntryDate",
                "Amount", "Cashier", "PaymentType", "Purpose" })
                rows.Columns.Add(column, typeof(string));
            string customerNo = page.Customer.Custno.Value.ToString(CultureInfo.InvariantCulture);
            string mobile = page.Customer.MobileNo ?? "";
            for (int i = 0; i < page.Entries.Count; i++)
            {
                var entry = page.Entries[i];
                rows.Rows.Add((i + 1).ToString(CultureInfo.InvariantCulture), customerNo, mobile,
                    entry.ReferenceNo,
                    entry.EntryDate?.ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture) ?? "-",
                    FormatAmount(entry.Amount), entry.Cashier, entry.PaymentType, entry.Purpose);
            }

            using (var report = new LocalReport())
            {
                report.ReportPath = System.Web.Hosting.HostingEnvironment.MapPath("~/Reports/CustomerStatement.rdlc");
                report.DataSources.Add(new ReportDataSource("StatementRows", rows));
                report.SetParameters(new[]
                {
                    new ReportParameter("CustomerName", page.Customer.CustomerName ?? ""),
                    new ReportParameter("CustomerDetails", "Customer No. " + customerNo + "  |  Mobile " + mobile + "  |  Store " + store),
                    new ReportParameter("PaidAtSale", FormatAmount(page.PaidAtSale)),
                    new ReportParameter("Receipts", FormatAmount(page.Receipts)),
                    new ReportParameter("TotalPaid", FormatAmount(page.PaidAtSale + page.Receipts)),
                    new ReportParameter("TotalPurchase", FormatAmount(page.TotalPurchase)),
                    new ReportParameter("TotalDue", FormatAmount(page.TotalDue))
                });
                POS.Services.ProfessionalReportHeader.Apply(report, session);
                response.AddHeader("Content-Disposition", "inline; filename=CustomerStatement_" + customerNo + ".pdf");
                return new FileContentResult(report.Render("PDF"), "application/pdf");
            }
        }

        private static string FormatAmount(decimal amount) => amount.ToString("0.000", CultureInfo.InvariantCulture);

        internal static bool LoadStatement(POSDBMEntities db, StatementPage page, int customerId, DateTime? from = null, DateTime? to = null)
        {
            page.Customer = db.POS_ShareHolder.AsNoTracking().SingleOrDefault(x => x.id == customerId && x.Custno > 0);
            if (page.Customer == null) return false;
            page.Entries = db.Database.SqlQuery<Entry>(StatementSql,
                new SqlParameter("@Store", page.Store),
                new SqlParameter("@CustomerId", page.Customer.id),
                new SqlParameter("@CustomerNo", page.Customer.Custno.Value),
                new SqlParameter("@From", SqlDbType.Date) { Value = (object)from ?? DBNull.Value },
                new SqlParameter("@To", SqlDbType.Date) { Value = (object)to ?? DBNull.Value }).ToList();
            page.TotalPurchase = db.Database.SqlQuery<decimal>(@"
SELECT CONVERT(decimal(18,3), ISNULL(SUM(h.Ds_Amount),0))
FROM dbo.POS_DayMast h
WHERE h.Store_No=@Store AND ISNULL(h.Ds_Cancel,0)=0
  AND h.Ds_InvoiceNo>0 AND h.Ds_Amount>0
  AND (h.PosCreditCustomerId=@CustomerId OR
       (h.PosCreditCustomerId IS NULL AND h.Ds_CustCode=@CustomerNo));",
                new SqlParameter("@Store", page.Store),
                new SqlParameter("@CustomerId", page.Customer.id),
                new SqlParameter("@CustomerNo", page.Customer.Custno.Value)).Single() + page.Customer.OpeningBalance;
            page.TotalDue = db.Database.SqlQuery<decimal>(@"
SELECT CONVERT(decimal(18,3), ISNULL(SUM(CASE WHEN h.Ds_Amount>ISNULL(p.Paid,0)
    THEN h.Ds_Amount-ISNULL(p.Paid,0) ELSE 0 END),0))
    + ISNULL((SELECT Outstanding FROM dbo.vw_PosCustomerOpeningDue WHERE CustomerId=@CustomerId),0)
FROM dbo.POS_DayMast h
OUTER APPLY (
    SELECT SUM(a.Amount) AS Paid
    FROM dbo.POS_CustomerPaymentAllocation a
    JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId AND r.ReversedUtc IS NULL
    WHERE a.InvoiceId=h.id
) p
WHERE h.Store_No=@Store AND h.PosCreditCustomerId=@CustomerId AND h.Ds_PayMode='CREDIT'
  AND ISNULL(h.Ds_Cancel,0)=0 AND h.Ds_Amount>0;",
                new SqlParameter("@Store", page.Store),
                new SqlParameter("@CustomerId", page.Customer.id)).Single();
            return true;
        }

        private const string StatementSql = @"
WITH Invoices AS (
    SELECT id, Ds_InvoiceNo, Ds_PosNo,
           CASE WHEN tender.Paid > Ds_Amount THEN Ds_Amount ELSE tender.Paid END AS Amount,
           Ds_Cashier, COALESCE(NULLIF(Ds_PayMode, ''), Ds_PayMode2) AS PaymentType,
           COALESCE(TRY_CONVERT(date, CONVERT(varchar(8), Ds_DateNo), 112),
                    TRY_CONVERT(date, Ds_Date, 23), TRY_CONVERT(date, Ds_Date, 105),
                    TRY_CONVERT(date, Ds_Date, 103)) AS SaleDate,
           TRY_CONVERT(time(0), Ds_Time) AS SaleTime
    FROM dbo.POS_DayMast
    CROSS APPLY (VALUES (ISNULL(Ds_Cash, 0) + ISNULL(Ds_Knet, 0) + ISNULL(Ds_Link, 0)
                       + ISNULL(Ds_Visa, 0) + ISNULL(Ds_Master, 0) + ISNULL(Ds_AmEx, 0))) AS tender(Paid)
    WHERE Store_No = @Store AND ISNULL(Ds_Cancel, 0) = 0 AND Ds_InvoiceNo > 0
      AND Ds_Amount > 0 AND tender.Paid > 0
      AND ISNULL(Ds_PayMode, '') <> 'CREDIT' AND ISNULL(Ds_PayMode2, '') <> 'CREDIT'
      AND (PosCreditCustomerId = @CustomerId OR
          (PosCreditCustomerId IS NULL AND Ds_CustCode = @CustomerNo))
), Entries AS (
    SELECT 0 AS Kind, i.id AS InvoiceId, i.Ds_InvoiceNo AS InvoiceNo,
           CONVERT(int, i.Ds_PosNo) AS PosNo, CAST(NULL AS int) AS ReceiptNo,
           DATEADD(second, ISNULL(DATEDIFF(second, CAST('00:00' AS time), i.SaleTime), 0),
                   CAST(i.SaleDate AS datetime2)) AS EntryDate,
           CONVERT(decimal(18,3), i.Amount) AS Amount,
           i.Ds_Cashier AS Cashier, i.PaymentType,
           N'Direct Invoice Payment' AS Purpose
    FROM Invoices AS i
    UNION ALL
    SELECT 1, CAST(NULL AS int), CAST(NULL AS int), CAST(NULL AS int), p.Id,
           DATEADD(hour, 3, p.PaidUtc), p.Amount, p.Cashier, p.Method,
           CASE WHEN p.OpeningBalanceApplied=p.Amount THEN N'Opening Balance Payment'
                WHEN p.OpeningBalanceApplied>0 THEN N'Opening Balance and Invoice Payment'
                ELSE N'Due Payment' END
    FROM dbo.POS_CustomerPayment AS p
    WHERE p.StoreCode = @Store AND p.CustomerId = @CustomerId AND p.ReversedUtc IS NULL
)
SELECT * FROM Entries
WHERE (@From IS NULL OR EntryDate>=@From) AND (@To IS NULL OR CONVERT(date,EntryDate)<=@To)
ORDER BY EntryDate DESC, Kind DESC, ReceiptNo DESC, InvoiceId DESC;";
    }
}
