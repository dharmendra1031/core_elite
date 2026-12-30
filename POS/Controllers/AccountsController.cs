using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using POS.Models;

namespace POS.Controllers
{
    public class AccountsController : Controller
    {
        private const int PageSize = 25;
        private static readonly string[] Sections = { "setup", "chart", "currency", "costcentre", "journals", "trial", "audit" };
        public static readonly IReadOnlyList<string> AccountTypes = Array.AsReadOnly(new[] { "Asset", "Liability", "Equity", "Revenue", "Expense" });
        public static readonly IReadOnlyList<string> VoucherTypes = Array.AsReadOnly(new[] { "Journal", "Opening", "Adjustment", "Accrual", "Prepayment", "Depreciation", "Closing" });
        private string Store { get { return Convert.ToString(Session["StoreCode"]).Trim(); } }
        private string Actor { get { return Convert.ToString(Session["UserName"]); } }

        [HttpGet]
        public ActionResult Index(int? companyId, string section = "setup", int? journalId = null,
            string from = null, string to = null, int page = 1, int? editAccountId = null, int? editYearId = null)
        {
            if (!Sections.Contains(section) || Store.Length == 0) return HttpNotFound();
            var fromDate = ParseDate(from);
            var toDate = ParseDate(to);
            if ((!string.IsNullOrWhiteSpace(from) && !fromDate.HasValue) ||
                (!string.IsNullOrWhiteSpace(to) && !toDate.HasValue))
            {
                TempData["AccountingError"] = "Enter dates in dd-MM-yyyy format.";
                return RedirectToAction("Index", new { companyId, section });
            }
            using (var db = new POSDBMEntities())
            {
                var model = new AccountingPage
                {
                    Section = section,
                    Page = Math.Max(1, Math.Min(page, 100000)),
                    From = (fromDate ?? new DateTime(DateTime.Today.Year, 1, 1)).Date,
                    To = (toDate ?? DateTime.Today).Date,
                    Company = FindCompany(db)
                };
                if (companyId.HasValue && (model.Company == null || model.Company.Id != companyId.Value)) return HttpNotFound();
                if (model.From > model.To)
                {
                    TempData["AccountingError"] = "The start date must be on or before the end date.";
                    return RedirectToAction("Index", new { companyId, section });
                }
                if (model.Company != null)
                {
                    if (section == "setup") model.CompanyProfile = ReadCompanyProfile(db);
                    LoadSection(db, model, journalId);
                    if (section == "setup" && editYearId.HasValue)
                    {
                        if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
                        model.EditYear = model.FinancialYears.SingleOrDefault(y => y.Id == editYearId.Value);
                        if (model.EditYear == null) return HttpNotFound();
                    }
                    if (section == "chart" && editAccountId.HasValue)
                    {
                        model.EditAccount = model.ChartAccounts.SingleOrDefault(a => a.Id == editAccountId.Value);
                        if (model.EditAccount == null) return HttpNotFound();
                    }
                }
                if (section == "journals" && journalId.HasValue && model.Journal == null) return HttpNotFound();
                return View(model);
            }
        }

        private static void LoadSection(POSDBMEntities db, AccountingPage model, int? journalId)
        {
            var companyId = model.Company.Id;
            switch (model.Section)
            {
                case "setup":
                    model.FinancialYears = db.Database.SqlQuery<AccountingFinancialYear>(
                        "SELECT Id, NameEn, NameAr, StartDate, EndDate FROM dbo.ACC_FinancialYear WHERE CompanyId=@company ORDER BY StartDate DESC", Param("@company", companyId)).ToList();
                    model.Periods = db.Database.SqlQuery<AccountingPeriod>(
                        "SELECT Id, Name, StartDate, EndDate, IsLocked, FinancialYearId FROM dbo.ACC_Period WHERE CompanyId=@company ORDER BY StartDate DESC",
                        Param("@company", companyId)).ToList();
                    break;
                case "chart":
                    model.ChartAccounts = ReadChart(db, companyId);
                    break;
                case "currency":
                    model.Currencies = db.Database.SqlQuery<AccountingCurrency>(
                        "SELECT Code,NameEn,NameAr,[Precision],IsActive FROM dbo.ACC_Currency WHERE CompanyId=@company ORDER BY Code", Param("@company", companyId)).ToList();
                    model.Rates = db.Database.SqlQuery<AccountingRate>(
                        "SELECT Code,RateDate,RateToKwd FROM dbo.ACC_ExchangeRate WHERE CompanyId=@company ORDER BY RateDate DESC,Code OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
                        Param("@company", companyId), Param("@offset", (model.Page-1)*PageSize), Param("@size", PageSize+1)).ToList();
                    break;
                case "costcentre":
                    model.CostCentres = db.Database.SqlQuery<AccountingCostCentre>(
                        "SELECT Id,Code,NameEn,NameAr,IsActive FROM dbo.ACC_CostCentre WHERE CompanyId=@company ORDER BY Code", Param("@company", companyId)).ToList();
                    break;
                case "journals":
                    model.Accounts = ReadAccounts(db, companyId);
                    model.Journals = db.Database.SqlQuery<AccountingJournal>(
                        @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                          WHERE CompanyId=@company ORDER BY Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
                        Param("@company", companyId), Param("@offset", (model.Page - 1) * PageSize), Param("@size", PageSize + 1)).ToList();
                    if (journalId.HasValue)
                    {
                        model.Journal = db.Database.SqlQuery<AccountingJournal>(
                            "SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                            Param("@company", companyId), Param("@id", journalId.Value)).SingleOrDefault();
                        if (model.Journal != null)
                            model.Lines = db.Database.SqlQuery<AccountingJournalLine>(
                                "SELECT AccountId, Debit, Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",
                                Param("@company", companyId), Param("@id", journalId.Value)).ToList();
                    }
                    break;
                case "trial":
                    model.Accounts = db.Database.SqlQuery<LedgerAccount>(
                        @"SELECT a.Id, a.Code, a.NameEn, a.NameAr, a.AccountType, a.ParentId, a.IsGroup, a.IsActive,
                                 COALESCE(t.Opening, 0) AS Opening, COALESCE(t.Debit, 0) AS Debit, COALESCE(t.Credit, 0) AS Credit
                          FROM
                          (
                              SELECT l.AccountId,
                                  CAST(SUM(CASE WHEN j.JournalDate<@from THEN l.Debit-l.Credit ELSE 0 END) AS decimal(28,3)) AS Opening,
                                  CAST(SUM(CASE WHEN j.JournalDate>=@from THEN l.Debit ELSE 0 END) AS decimal(28,3)) AS Debit,
                                  CAST(SUM(CASE WHEN j.JournalDate>=@from THEN l.Credit ELSE 0 END) AS decimal(28,3)) AS Credit
                              FROM dbo.ACC_Journal j
                              JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                              WHERE j.CompanyId=@company AND j.IsPosted=1 AND j.JournalDate<=@to
                              GROUP BY l.AccountId
                          ) t JOIN dbo.ACC_Account a ON a.CompanyId=@company AND a.Id=t.AccountId
                          ORDER BY a.Code",
                        Param("@company", companyId), DateParam("@from", model.From), DateParam("@to", model.To)).ToList();
                    break;
                case "audit":
                    model.Audit = db.Database.SqlQuery<AccountingAudit>(
                        @"SELECT Id, Entity, EntityId, EventName, Actor, OccurredUtc, Details FROM dbo.ACC_Audit
                          WHERE CompanyId=@company ORDER BY Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
                        Param("@company", companyId), Param("@offset", (model.Page - 1) * PageSize), Param("@size", PageSize + 1)).ToList();
                    break;
            }
        }

        private static List<ChartAccount> ReadChart(POSDBMEntities db, int companyId)
        {
            var accounts = db.Database.SqlQuery<ChartAccount>(
                @"SELECT Id, Code, NameEn, NameAr, AccountType, ParentId, IsGroup, IsActive,
                         COALESCE(NormalBalance, CASE WHEN AccountType IN ('Asset','Expense') THEN 'Debit' ELSE 'Credit' END) AS NormalBalance,
                         IsControl, CashBankType, TaxTreatment, 0 AS Depth
                  FROM dbo.ACC_Account WHERE CompanyId=@company ORDER BY Code", Param("@company", companyId)).ToList();
            var children = accounts.ToLookup(a => a.ParentId ?? 0);
            var seen = new HashSet<int>();
            var result = new List<ChartAccount>();
            var stack = new Stack<ChartAccount>(children[0].Reverse());
            while (stack.Count > 0)
            {
                var account = stack.Pop();
                if (!seen.Add(account.Id)) continue;
                result.Add(account);
                foreach (var child in children[account.Id].Reverse())
                {
                    child.Depth = account.Depth + 1;
                    stack.Push(child);
                }
            }
            // Do not hide legacy malformed hierarchy records.
            result.AddRange(accounts.Where(a => !seen.Contains(a.Id)));
            return result;
        }

        private static List<LedgerAccount> ReadAccounts(POSDBMEntities db, int companyId)
        {
            return db.Database.SqlQuery<LedgerAccount>(
                @"SELECT Id, Code, NameEn, NameAr, AccountType, ParentId, IsGroup, IsActive,
                         CAST(0 AS decimal) AS Opening, CAST(0 AS decimal) AS Debit, CAST(0 AS decimal) AS Credit
                  FROM dbo.ACC_Account WHERE CompanyId=@company ORDER BY Code", Param("@company", companyId)).ToList();
        }

        private AccountingCompanyProfile ReadCompanyProfile(POSDBMEntities db)
        {
            int posNo;
            if (!int.TryParse(Convert.ToString(Session["Posno"]), out posNo) || posNo <= 0)
                return null;

            // Read only the current terminal's company and non-sensitive setup fields.
            // Do not change the store-level accounting CompanyId anchor.
            return db.Database.SqlQuery<AccountingCompanyProfile>(
                @"SELECT TOP (1) c.CompanyName AS NameEn, c.CompanyNameArb AS NameAr,
                    c.Address1 AS AddressEn, c.AddressArb1 AS AddressAr,
                    c.BranchName AS BranchEn, c.BranchNameArb AS BranchAr,
                    c.Store_Code AS StoreCode, c.PosNo, c.Phone, c.Email,
                    c.Whatsapp_no AS WhatsappNo, s.ArabicInv AS ArabicInvoice,
                    CAST(CASE WHEN s.id IS NULL THEN 0 ELSE 1 END AS bit) AS HasSetup
                  FROM dbo.POS_AppCompany c
                  OUTER APPLY (SELECT TOP (1) id, ArabicInv FROM dbo.POS_AppSetup
                    WHERE store_code=c.Store_Code AND PosNo=c.PosNo ORDER BY id) s
                  WHERE c.Store_Code=@store AND c.PosNo=@pos ORDER BY c.id",
                Param("@store", Store), Param("@pos", posNo)).SingleOrDefault();
        }

        private AccountingCompany FindCompany(POSDBMEntities db)
        {
            // All terminals in a store share the ledger. The oldest company row anchors that store.
            return db.Database.SqlQuery<AccountingCompany>(
                @"SELECT TOP (1) id AS Id, CompanyName AS NameEn, CompanyNameArb AS NameAr
                  FROM dbo.POS_AppCompany WHERE Store_Code=@store ORDER BY id",
                Param("@store", Store)).SingleOrDefault();
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateFinancialYear(int companyId, string nameEn, string nameAr, string startDate, string endDate)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            var start = ParseDate(startDate);
            var end = ParseDate(endDate);
            return Change(companyId, "setup", db =>
            {
                Require(start.HasValue && end.HasValue && start.Value <= end.Value, "Enter a valid financial year date range.");
                Require(!db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_FinancialYear WHERE CompanyId=@company AND StartDate<=@end AND EndDate>=@start",
                    Param("@company", companyId), DateParam("@start", start.Value), DateParam("@end", end.Value)).Any(),
                    "Financial years cannot overlap.");
                Require(!db.Database.SqlQuery<int>(
                    @"SELECT Id FROM dbo.ACC_Period WHERE CompanyId=@company AND StartDate<=@end AND EndDate>=@start
                      AND (StartDate<@start OR EndDate>@end OR FinancialYearId IS NOT NULL)",
                    Param("@company", companyId), DateParam("@start", start.Value), DateParam("@end", end.Value)).Any(),
                    "An existing period crosses the year boundary or already belongs to another year.");
                var id = db.Database.SqlQuery<int>(
                    "INSERT dbo.ACC_FinancialYear(CompanyId,NameEn,NameAr,StartDate,EndDate) OUTPUT INSERTED.Id VALUES(@company,@en,@ar,@start,@end)",
                    Param("@company", companyId), Param("@en", Text(nameEn,80)), Param("@ar", Text(nameAr,80)),
                    DateParam("@start", start.Value), DateParam("@end", end.Value)).Single();
                var linked = db.Database.ExecuteSqlCommand(
                    @"UPDATE dbo.ACC_Period SET FinancialYearId=@id WHERE CompanyId=@company AND FinancialYearId IS NULL
                      AND StartDate>=@start AND EndDate<=@end", Param("@id", id), Param("@company", companyId),
                    DateParam("@start", start.Value), DateParam("@end", end.Value));
                Audit(db, companyId, "FinancialYear", id, "Created", "Existing periods linked: " + linked);
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditFinancialYear(int companyId, int financialYearId, string nameEn, string nameAr, string startDate, string endDate)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            var start = ParseDate(startDate); var end = ParseDate(endDate);
            return Change(companyId, "setup", db =>
            {
                var old = db.Database.SqlQuery<AccountingFinancialYear>(
                    "SELECT Id,NameEn,NameAr,StartDate,EndDate FROM dbo.ACC_FinancialYear WHERE CompanyId=@company AND Id=@id",
                    Param("@company", companyId), Param("@id", financialYearId)).SingleOrDefault();
                Require(old != null, "Financial year not found.");
                Require(start.HasValue && end.HasValue && start.Value <= end.Value, "Enter a valid financial year date range.");
                if (start.Value != old.StartDate || end.Value != old.EndDate)
                {
                    Require(!db.Database.SqlQuery<int>(
                        "SELECT TOP (1) Id FROM dbo.ACC_Period WHERE CompanyId=@company AND (FinancialYearId=@id OR (StartDate<=@end AND EndDate>=@start))",
                        Param("@company", companyId), Param("@id", financialYearId), DateParam("@start", start.Value), DateParam("@end", end.Value)).Any(),
                        "Year dates cannot change when accounting periods exist in the linked or proposed range.");
                    Require(!db.Database.SqlQuery<int>(
                        "SELECT TOP (1) Id FROM dbo.ACC_FinancialYear WHERE CompanyId=@company AND Id<>@id AND StartDate<=@end AND EndDate>=@start",
                        Param("@company", companyId), Param("@id", financialYearId), DateParam("@start", start.Value), DateParam("@end", end.Value)).Any(),
                        "Financial years cannot overlap.");
                }
                var en = Text(nameEn,80); var ar = Text(nameAr,80);
                db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_FinancialYear SET NameEn=@en,NameAr=@ar,StartDate=@start,EndDate=@end WHERE CompanyId=@company AND Id=@id",
                    Param("@en", en), Param("@ar", ar), DateParam("@start", start.Value), DateParam("@end", end.Value), Param("@company", companyId), Param("@id", financialYearId));
                if (old.NameEn != en) Audit(db, companyId, "FinancialYear", financialYearId, "Updated", "NameEn: " + old.NameEn + " -> " + en);
                if (old.NameAr != ar) Audit(db, companyId, "FinancialYear", financialYearId, "Updated", "NameAr: " + old.NameAr + " -> " + ar);
                if (old.StartDate != start.Value || old.EndDate != end.Value)
                    Audit(db, companyId, "FinancialYear", financialYearId, "Updated", string.Format("Dates: {0:yyyy-MM-dd} / {1:yyyy-MM-dd} -> {2:yyyy-MM-dd} / {3:yyyy-MM-dd}",old.StartDate,old.EndDate,start.Value,end.Value));
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreatePeriod(int companyId, string name, string startDate, string endDate, int financialYearId)
        {
            var startDateValue = ParseDate(startDate);
            var endDateValue = ParseDate(endDate);
            return Change(companyId, "setup", db =>
            {
                Require(startDateValue.HasValue && endDateValue.HasValue && startDateValue.Value.Date <= endDateValue.Value.Date, "Enter a valid period date range.");
                Require(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_FinancialYear WHERE CompanyId=@company AND Id=@year AND StartDate<=@start AND EndDate>=@end",
                    Param("@company", companyId), Param("@year", financialYearId), DateParam("@start", startDateValue.Value), DateParam("@end", endDateValue.Value)).Any(),
                    "Select a financial year containing the entire period.");
                var overlaps = db.Database.SqlQuery<int>(
                    "SELECT TOP (1) Id FROM dbo.ACC_Period WHERE CompanyId=@company AND StartDate<=@end AND EndDate>=@start",
                    Param("@company", companyId), DateParam("@start", startDateValue.Value), DateParam("@end", endDateValue.Value)).Any();
                Require(!overlaps, "The date range overlaps an existing accounting period.");
                var id = db.Database.SqlQuery<int>(
                    "INSERT dbo.ACC_Period(CompanyId,Name,StartDate,EndDate,FinancialYearId) OUTPUT INSERTED.Id VALUES(@company,@name,@start,@end,@year)",
                    Param("@company", companyId), Param("@name", Text(name, 80)), DateParam("@start", startDateValue.Value), DateParam("@end", endDateValue.Value), Param("@year", financialYearId)).Single();
                Audit(db, companyId, "Period", id, "Created", string.Format("{0:dd-MM-yyyy} to {1:dd-MM-yyyy}", startDateValue, endDateValue));
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult GenerateMonthlyPeriods(int companyId, int financialYearId)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId, "setup", db =>
            {
                var year = db.Database.SqlQuery<AccountingFinancialYear>(
                    "SELECT Id,NameEn,NameAr,StartDate,EndDate FROM dbo.ACC_FinancialYear WHERE CompanyId=@company AND Id=@id",
                    Param("@company", companyId), Param("@id", financialYearId)).SingleOrDefault();
                Require(year != null, "Financial year not found.");
                Require(!db.Database.SqlQuery<int>("SELECT TOP (1) Id FROM dbo.ACC_Period WHERE CompanyId=@company AND StartDate<=@end AND EndDate>=@start",
                    Param("@company", companyId), DateParam("@start", year.StartDate), DateParam("@end", year.EndDate)).Any(),
                    "Monthly periods can only be generated for a year with no existing periods.");
                var months = (year.EndDate.Year - year.StartDate.Year) * 12 + year.EndDate.Month - year.StartDate.Month + 1;
                Require(months <= 24, "Generate periods manually for financial years spanning more than 24 calendar months.");
                var start = year.StartDate;
                while (true)
                {
                    var end = new DateTime(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month));
                    if (end > year.EndDate) end = year.EndDate;
                    var id = db.Database.SqlQuery<int>(
                        "INSERT dbo.ACC_Period(CompanyId,Name,StartDate,EndDate,FinancialYearId) OUTPUT INSERTED.Id VALUES(@company,@name,@start,@end,@year)",
                        Param("@company", companyId), Param("@name", start.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                        DateParam("@start", start), DateParam("@end", end), Param("@year", financialYearId)).Single();
                    Audit(db, companyId, "Period", id, "Created", "Monthly generation: " + start.ToString("yyyy-MM-dd") + " to " + end.ToString("yyyy-MM-dd"));
                    if (end == year.EndDate) break;
                    start = end.AddDays(1);
                }
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SetPeriodLock(int companyId, int periodId, bool locked)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId, "setup", db =>
            {
                var changed = db.Database.ExecuteSqlCommand(
                    "UPDATE dbo.ACC_Period SET IsLocked=@locked WHERE CompanyId=@company AND Id=@id AND IsLocked<>@locked",
                    Param("@locked", locked), Param("@company", companyId), Param("@id", periodId));
                if (changed == 1) Audit(db, companyId, "Period", periodId, locked ? "Locked" : "Reopened");
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateAccount(int companyId, string code, string nameEn, string nameAr, string accountType, int? parentId, bool isGroup = false, string normalBalance = null, bool isControl = false, string cashBankType = null, string taxTreatment = null)
        {
            return Change(companyId, "chart", db =>
            {
                Require(AccountTypes.Contains(accountType), "Select a valid account type.");
                ValidateAccountAttributes(accountType, isGroup, normalBalance, isControl, cashBankType);
                if (parentId.HasValue)
                    Require(db.Database.SqlQuery<int>(
                        "SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND Id=@parent AND IsGroup=1 AND IsActive=1 AND AccountType=@type",
                        Param("@company", companyId), Param("@parent", parentId), Param("@type", accountType)).Any(),
                        "Select an active parent group of the same account type.");
                var id = db.Database.SqlQuery<int>(
                    @"INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,NormalBalance,IsControl,CashBankType,TaxTreatment)
                      OUTPUT INSERTED.Id VALUES(@company,@code,@en,@ar,@type,@parent,@group,@balance,@control,@cash,@tax)",
                    Param("@company", companyId), Param("@code", Text(code, 30)), Param("@en", Text(nameEn, 150)),
                    Param("@ar", Text(nameAr, 150)), Param("@type", accountType), Param("@parent", parentId), Param("@group", isGroup),
                    Param("@balance", normalBalance), Param("@control", isControl), Param("@cash", cashBankType), Param("@tax", Text(taxTreatment, 80, false))).Single();
                Audit(db, companyId, "Account", id, "Created", code.Trim());
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateStarterChart(int companyId)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId, "chart", db =>
            {
                Require(!db.Database.SqlQuery<int>("SELECT TOP (1) Id FROM dbo.ACC_Account WHERE CompanyId=@company", Param("@company", companyId)).Any(),
                    "The starter chart can only be applied to an empty chart of accounts.");
                // Code, English, Arabic, type, parent code, group flag, cash/bank, control flag.
                var template = new[]
                {
                    new[] { "1000", "Assets", "الأصول", "Asset", "", "1", "None", "0" },
                    new[] { "1100", "Current Assets", "الأصول المتداولة", "Asset", "1000", "1", "None", "0" },
                    new[] { "1110", "Cash in Hand", "النقد في الصندوق", "Asset", "1100", "0", "Cash", "0" },
                    new[] { "1120", "Bank", "البنك", "Asset", "1100", "0", "Bank", "0" },
                    new[] { "1130", "Accounts Receivable", "الذمم المدينة", "Asset", "1100", "0", "None", "1" },
                    new[] { "1140", "Inventory", "المخزون", "Asset", "1100", "0", "None", "0" },
                    new[] { "1200", "Non-current Assets", "الأصول غير المتداولة", "Asset", "1000", "1", "None", "0" },
                    new[] { "1210", "Fixed Assets", "الأصول الثابتة", "Asset", "1200", "0", "None", "0" },
                    new[] { "2000", "Liabilities", "الخصوم", "Liability", "", "1", "None", "0" },
                    new[] { "2100", "Current Liabilities", "الخصوم المتداولة", "Liability", "2000", "1", "None", "0" },
                    new[] { "2110", "Accounts Payable", "الذمم الدائنة", "Liability", "2100", "0", "None", "1" },
                    new[] { "2120", "Accrued Expenses", "المصروفات المستحقة", "Liability", "2100", "0", "None", "0" },
                    new[] { "3000", "Equity", "حقوق الملكية", "Equity", "", "1", "None", "0" },
                    new[] { "3100", "Capital", "رأس المال", "Equity", "3000", "0", "None", "0" },
                    new[] { "3200", "Retained Earnings", "الأرباح المحتجزة", "Equity", "3000", "0", "None", "0" },
                    new[] { "4000", "Revenue", "الإيرادات", "Revenue", "", "1", "None", "0" },
                    new[] { "4100", "Sales Revenue", "إيرادات المبيعات", "Revenue", "4000", "0", "None", "0" },
                    new[] { "5000", "Expenses", "المصروفات", "Expense", "", "1", "None", "0" },
                    new[] { "5100", "Cost of Goods Sold", "تكلفة البضاعة المباعة", "Expense", "5000", "0", "None", "0" },
                    new[] { "5200", "Operating Expenses", "المصروفات التشغيلية", "Expense", "5000", "1", "None", "0" },
                    new[] { "5210", "Rent Expense", "مصروف الإيجار", "Expense", "5200", "0", "None", "0" },
                    new[] { "5220", "Utilities Expense", "مصروف الخدمات", "Expense", "5200", "0", "None", "0" },
                    new[] { "5230", "Inventory Damage Expense", "مصروف تلف المخزون", "Expense", "5200", "0", "None", "0" }
                };
                var ids = new Dictionary<string, int>();
                foreach (var row in template)
                {
                    int? parent = row[4] == "" ? (int?)null : ids[row[4]];
                    var id = db.Database.SqlQuery<int>(
                        @"INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,NormalBalance,IsControl,CashBankType)
                          OUTPUT INSERTED.Id VALUES(@company,@code,@en,@ar,@type,@parent,@group,@balance,@control,@cash)",
                        Param("@company", companyId), Param("@code", row[0]), Param("@en", row[1]), Param("@ar", row[2]), Param("@type", row[3]),
                        Param("@parent", parent), Param("@group", row[5] == "1"), Param("@balance", row[3] == "Asset" || row[3] == "Expense" ? "Debit" : "Credit"),
                        Param("@control", row[7] == "1"), Param("@cash", row[6])).Single();
                    ids.Add(row[0], id);
                    Audit(db, companyId, "Account", id, "Created", "Starter chart: " + row[0]);
                }
                return null;
            });
        }

        private static void ValidateAccountAttributes(string type, bool group, string balance, bool control, string cash)
        {
            Require(balance == "Debit" || balance == "Credit", "Select a normal balance.");
            Require(cash == "None" || cash == "Cash" || cash == "Bank", "Select a cash/bank classification.");
            Require(cash == "None" || (!group && type == "Asset"), "Only asset ledgers can be cash or bank accounts.");
            Require(!group || !control, "Control accounts must be ledgers.");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditAccount(int companyId, int accountId, string nameEn, string nameAr,
            string normalBalance, bool isControl = false, string cashBankType = null, string taxTreatment = null)
        {
            return Change(companyId, "chart", db =>
            {
                var old = ReadChart(db, companyId).SingleOrDefault(a => a.Id == accountId);
                Require(old != null, "Account not found.");
                ValidateAccountAttributes(old.AccountType, old.IsGroup, normalBalance, isControl, cashBankType);
                var en = Text(nameEn, 150); var ar = Text(nameAr, 150); var tax = Text(taxTreatment, 80, false);
                db.Database.ExecuteSqlCommand(
                    @"UPDATE dbo.ACC_Account SET NameEn=@en,NameAr=@ar,NormalBalance=@balance,IsControl=@control,
                      CashBankType=@cash,TaxTreatment=@tax WHERE CompanyId=@company AND Id=@id",
                    Param("@en", en), Param("@ar", ar), Param("@balance", normalBalance), Param("@control", isControl),
                    Param("@cash", cashBankType), Param("@tax", tax), Param("@company", companyId), Param("@id", accountId));
                var changes = new[] {
                    new { Field = "NameEn", Before = old.NameEn, After = en },
                    new { Field = "NameAr", Before = old.NameAr, After = ar },
                    new { Field = "NormalBalance", Before = old.NormalBalance, After = normalBalance },
                    new { Field = "IsControl", Before = old.IsControl.ToString(), After = isControl.ToString() },
                    new { Field = "CashBankType", Before = old.CashBankType, After = cashBankType },
                    new { Field = "TaxTreatment", Before = old.TaxTreatment, After = tax }
                };
                foreach (var field in changes.Where(x => x.Before != x.After))
                    Audit(db, companyId, "Account", accountId, "Updated", field.Field + ": " + (field.Before ?? "(none)") + " -> " + (field.After ?? "(none)"));
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SetAccountActive(int companyId, int accountId, bool active)
        {
            return Change(companyId, "chart", db =>
            {
                var account = ReadChart(db, companyId).SingleOrDefault(a => a.Id == accountId);
                Require(account != null, "Account not found.");
                if (!active)
                    Require(!db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND ParentId=@id AND IsActive=1", Param("@company", companyId), Param("@id", accountId)).Any(), "Deactivate child accounts first.");
                else if (account.ParentId.HasValue)
                    Require(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND Id=@id AND IsActive=1 AND IsGroup=1", Param("@company", companyId), Param("@id", account.ParentId.Value)).Any(), "Activate the parent group first.");
                var changed = db.Database.ExecuteSqlCommand(
                    "UPDATE dbo.ACC_Account SET IsActive=@active WHERE CompanyId=@company AND Id=@id AND IsActive<>@active",
                    Param("@active", active), Param("@company", companyId), Param("@id", accountId));
                if (changed == 1) Audit(db, companyId, "Account", accountId, active ? "Activated" : "Deactivated");
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveCurrency(int companyId, string code, string nameEn, string nameAr, int precision, bool active = false, string originalCode = null)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId, "currency", db =>
            {
                code = (code ?? "").Trim().ToUpperInvariant();
                Require(code.Length == 3 && code.All(c => c >= 'A' && c <= 'Z') && code != "KWD" && precision >= 0 && precision <= 4, "Enter a valid foreign currency and precision (0–4).");
                var en = Text(nameEn,80); var ar = Text(nameAr,80);
                var exists = db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Currency WHERE CompanyId=@company AND Code=@code",Param("@company",companyId),Param("@code",code)).Single()==1;
                Require(string.IsNullOrEmpty(originalCode) ? !exists : exists && originalCode == code, "Use Edit for an existing code; codes cannot be changed.");
                var updated = db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_Currency SET NameEn=@en,NameAr=@ar,[Precision]=@precision,IsActive=@active WHERE CompanyId=@company AND Code=@code",
                    Param("@en",en),Param("@ar",ar),Param("@precision",precision),Param("@active",active),Param("@company",companyId),Param("@code",code));
                if (updated == 0) db.Database.ExecuteSqlCommand("INSERT dbo.ACC_Currency(CompanyId,Code,NameEn,NameAr,[Precision],IsActive) VALUES(@company,@code,@en,@ar,@precision,@active)",
                    Param("@company",companyId),Param("@code",code),Param("@en",en),Param("@ar",ar),Param("@precision",precision),Param("@active",active));
                Audit(db,companyId,"Currency",0,updated==0?"Created":"Updated",code);
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveExchangeRate(int companyId, string code, string rateDate, decimal rateToKwd)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId,"currency",db =>
            {
                var date = ParseDate(rateDate);
                Require(date.HasValue && rateToKwd > 0 && rateToKwd <= 99999999.9999999999m && decimal.Round(rateToKwd,10)==rateToKwd,"Enter a valid rate date and positive rate (up to 10 decimals).");
                Require(db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Currency WHERE CompanyId=@company AND Code=@code AND IsActive=1",Param("@company",companyId),Param("@code",code)).Single()==1,"Select an active foreign currency.");
                Require(db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_ExchangeRate WHERE CompanyId=@company AND Code=@code AND RateDate=@date",Param("@company",companyId),Param("@code",code),DateParam("@date",date.Value)).Single()==0,"A rate already exists for this currency and date.");
                db.Database.ExecuteSqlCommand("INSERT dbo.ACC_ExchangeRate(CompanyId,Code,RateDate,RateToKwd) VALUES(@company,@code,@date,@rate)",Param("@company",companyId),Param("@code",code),DateParam("@date",date.Value),new SqlParameter("@rate",SqlDbType.Decimal){Precision=18,Scale=10,Value=rateToKwd});
                Audit(db,companyId,"ExchangeRate",0,"Created",code+" "+date.Value.ToString("yyyy-MM-dd")+" "+rateToKwd.ToString(CultureInfo.InvariantCulture));
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveCostCentre(int companyId, string code, string nameEn, string nameAr, bool active = false, string originalCode = null)
        {
            if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) return new HttpStatusCodeResult(403);
            return Change(companyId,"costcentre",db =>
            {
                code=Text(code,30).ToUpperInvariant(); var en=Text(nameEn,100); var ar=Text(nameAr,100);
                var id=db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_CostCentre WHERE CompanyId=@company AND Code=@code",Param("@company",companyId),Param("@code",code)).SingleOrDefault();
                var creating=id==0;
                Require(string.IsNullOrEmpty(originalCode) ? creating : !creating && originalCode == code, "Use Edit for an existing code; codes cannot be changed.");
                if (creating) id=db.Database.SqlQuery<int>("INSERT dbo.ACC_CostCentre(CompanyId,Code,NameEn,NameAr,IsActive) OUTPUT INSERTED.Id VALUES(@company,@code,@en,@ar,@active)",Param("@company",companyId),Param("@code",code),Param("@en",en),Param("@ar",ar),Param("@active",active)).Single();
                else db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_CostCentre SET NameEn=@en,NameAr=@ar,IsActive=@active WHERE CompanyId=@company AND Id=@id",Param("@en",en),Param("@ar",ar),Param("@active",active),Param("@company",companyId),Param("@id",id));
                Audit(db,companyId,"CostCentre",id,creating?"Created":"Updated",code);
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveJournal(int companyId, string journalDate, string voucherType, string narration, List<AccountingJournalLine> lines)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "journals", db =>
            {
                Require(journalDateValue.HasValue && VoucherTypes.Contains(voucherType), "Enter a voucher date and type.");
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var available = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",
                    Param("@company", companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, voucherType, Text(narration, 500), null);
                var table = new DataTable();
                table.Columns.Add("CompanyId", typeof(int));
                table.Columns.Add("JournalId", typeof(int));
                table.Columns.Add("LineNumber", typeof(short));
                table.Columns.Add("AccountId", typeof(int));
                table.Columns.Add("Debit", typeof(decimal));
                table.Columns.Add("Credit", typeof(decimal));
                for (var index = 0; index < used.Count; index++)
                    table.Rows.Add(companyId, id, (short)(index + 1), used[index].AccountId, used[index].Debit, used[index].Credit);
                var transaction = db.Database.CurrentTransaction;
                using (var bulk = new SqlBulkCopy((SqlConnection)db.Database.Connection, SqlBulkCopyOptions.CheckConstraints, (SqlTransaction)transaction.UnderlyingTransaction))
                {
                    bulk.DestinationTableName = "dbo.ACC_JournalLine";
                    foreach (DataColumn column in table.Columns) bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                    bulk.WriteToServer(table);
                }
                Audit(db, companyId, "Journal", id, "Draft created");
                return new { companyId, section = "journals", journalId = id };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostJournal(int companyId, int journalId)
        {
            return Change(companyId, "journals", db =>
            {
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "journals", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseJournal(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "journals", db =>
            {
                var source = db.Database.SqlQuery<AccountingJournal>(
                    @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                      WHERE CompanyId=@company AND Id=@id AND IsPosted=1 AND ReversesId IS NULL
                      AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal WHERE CompanyId=@company AND ReversesId=@id)",
                    Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
                Require(source != null && reversalDateValue.HasValue && reversalDateValue.Value.Date >= source.JournalDate,
                    "Choose an unreversed posted voucher and a reversal date on or after its voucher date.");
                var period = OpenPeriod(db, companyId, reversalDateValue.Value);
                var id = InsertJournal(db, companyId, period, reversalDateValue.Value, "Reversal", "Reversal of voucher " + journalId, journalId);
                db.Database.ExecuteSqlCommand(
                    @"INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
                      SELECT CompanyId,@newId,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
                      WHERE CompanyId=@company AND JournalId=@sourceId",
                    Param("@newId", id), Param("@company", companyId), Param("@sourceId", journalId));
                MarkPosted(db, companyId, id, true);
                Audit(db, companyId, "Journal", id, "Reversal posted", "Original voucher " + journalId);
                return new { companyId, section = "journals", journalId = id };
            });
        }

        private int InsertJournal(POSDBMEntities db, int companyId, int period, DateTime date, string type, string narration, int? reversesId)
        {
            // Change() holds the company accounting lock and transaction for both draft and reversal creation.
            var year = db.Database.SqlQuery<int>(@"SELECT y.Id FROM dbo.ACC_Period p JOIN dbo.ACC_FinancialYear y ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
                  WHERE p.CompanyId=@company AND p.Id=@period AND @date BETWEEN y.StartDate AND y.EndDate",
                Param("@company",companyId),Param("@period",period),DateParam("@date",date)).SingleOrDefault();
            Require(year > 0, "Link the accounting period to a financial year before creating a voucher.");
            var seq = db.Database.SqlQuery<int>(@"IF NOT EXISTS (SELECT 1 FROM dbo.ACC_VoucherSequence WHERE CompanyId=@company AND FinancialYearId=@year AND VoucherType=@type)
                  INSERT dbo.ACC_VoucherSequence(CompanyId,FinancialYearId,VoucherType,LastNumber) VALUES(@company,@year,@type,0);
                  UPDATE dbo.ACC_VoucherSequence SET LastNumber=LastNumber+1 OUTPUT INSERTED.LastNumber
                  WHERE CompanyId=@company AND FinancialYearId=@year AND VoucherType=@type;",
                Param("@company",companyId),Param("@year",year),Param("@type",type)).Single();
            var voucherNo=type.ToUpperInvariant()+"-FY"+year.ToString(CultureInfo.InvariantCulture)+"-"+seq.ToString("D6",CultureInfo.InvariantCulture);
            return db.Database.SqlQuery<int>(
                @"INSERT dbo.ACC_Journal(CompanyId,PeriodId,JournalDate,VoucherType,Narration,ReversesId,CreatedBy,VoucherNo)
                  OUTPUT INSERTED.Id VALUES(@company,@period,@date,@type,@narration,@reverses,@actor,@number)",
                Param("@company", companyId), Param("@period", period), DateParam("@date", date), Param("@type", type),
                Param("@narration", narration), Param("@reverses", reversesId), Param("@actor", Actor), Param("@number",voucherNo)).Single();
        }

        private void MarkPosted(POSDBMEntities db, int companyId, int id, bool reversal)
        {
            var changed = db.Database.ExecuteSqlCommand(
                @"UPDATE j SET IsPosted=1, PostedBy=@actor, PostedUtc=SYSUTCDATETIME()
                  FROM dbo.ACC_Journal j JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                  WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0
                    AND j.JournalDate BETWEEN p.StartDate AND p.EndDate
                    AND EXISTS (SELECT 1 FROM dbo.ACC_JournalLine l WHERE l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                                GROUP BY l.JournalId HAVING COUNT(*)>=2 AND SUM(l.Debit)=SUM(l.Credit))
                    AND (@reversal=1 OR NOT EXISTS (
                        SELECT 1 FROM dbo.ACC_JournalLine l JOIN dbo.ACC_Account a ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
                        WHERE l.CompanyId=j.CompanyId AND l.JournalId=j.Id AND (a.IsActive=0 OR a.IsGroup=1)))",
                Param("@company", companyId), Param("@id", id), Param("@actor", Actor), Param("@reversal", reversal));
            Require(changed == 1, "Posting requires an unposted, balanced voucher in an open period with valid accounts.");
        }

        private static int OpenPeriod(POSDBMEntities db, int companyId, DateTime date)
        {
            var id = db.Database.SqlQuery<int>(
                "SELECT Id FROM dbo.ACC_Period WHERE CompanyId=@company AND @date BETWEEN StartDate AND EndDate AND IsLocked=0",
                Param("@company", companyId), DateParam("@date", date)).SingleOrDefault();
            Require(id > 0, "The voucher date must be in an open accounting period.");
            return id;
        }

        private ActionResult Change(int companyId, string section, Func<POSDBMEntities, object> change)
        {
            if (Store.Length == 0) return HttpNotFound();
            try
            {
                Require(ModelState.IsValid, "Check the submitted values and try again.");
                using (var db = new POSDBMEntities())
                using (var tx = db.Database.BeginTransaction())
                {
                    var company = FindCompany(db);
                    if (company == null || company.Id != companyId) return HttpNotFound();

                    // Serialize accounting writes without taking an update lock on POS company settings.
                    var lockResult = db.Database.SqlQuery<int>(
                        @"DECLARE @result int;
                          EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                               @LockOwner='Transaction', @LockTimeout=5000;
                          SELECT @result;", Param("@resource", "Accounts:" + companyId)).Single();
                    Require(lockResult >= 0, "Another accounting update is in progress. Please try again.");
                    var route = change(db);
                    tx.Commit();
                    TempData["AccountingSuccess"] = "Saved.";
                    return RedirectToAction("Index", route ?? new { companyId, section });
                }
            }
            catch (AccountingInputException ex)
            {
                TempData["AccountingError"] = ex.Message;
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                TempData["AccountingError"] = "A record with the same identifier already exists.";
            }
            return RedirectToAction("Index", new { companyId, section });
        }

        private void Audit(POSDBMEntities db, int companyId, string entity, int id, string action, string details = null)
        {
            db.Database.ExecuteSqlCommand(
                "INSERT dbo.ACC_Audit(CompanyId,Entity,EntityId,EventName,Actor,Details) VALUES(@company,@entity,@id,@action,@actor,@details)",
                Param("@company", companyId), Param("@entity", entity), Param("@id", id),
                Param("@action", action), Param("@actor", Actor), Param("@details", details));
        }

        private static bool ValidLine(AccountingJournalLine line)
        {
            return line.AccountId > 0 && line.Debit >= 0 && line.Credit >= 0 &&
                ((line.Debit > 0) != (line.Credit > 0)) &&
                line.Debit <= 9999999999999999.999m && line.Credit <= 9999999999999999.999m &&
                decimal.Round(line.Debit, 3) == line.Debit && decimal.Round(line.Credit, 3) == line.Credit;
        }

        private static string Text(string value, int max, bool required = true)
        {
            value = (value ?? "").Trim();
            Require(value.Length <= max && (!required || value.Length != 0), "Complete the required fields and check their length.");
            return value.Length == 0 ? null : value;
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new AccountingInputException(message);
        }

        private static SqlParameter Param(string name, object value)
        {
            return new SqlParameter(name, value ?? DBNull.Value);
        }

        private static DateTime? ParseDate(string value)
        {
            DateTime date;
            return DateTime.TryParseExact(value, new[] { "dd-MM-yyyy", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? date : (DateTime?)null;
        }

        private static SqlParameter DateParam(string name, DateTime value)
        {
            return new SqlParameter(name, SqlDbType.Date) { Value = value.Date };
        }

        private sealed class AccountingInputException : Exception
        {
            public AccountingInputException(string message) : base(message) { }
        }
    }
}
