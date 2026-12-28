using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using POS.Models;
using Microsoft.Reporting.WebForms;
using System.Web.Routing;

namespace POS.Controllers
{
    public class AccountsController : Controller
    {
        private const int PageSize = 25;
        private static readonly string[] Sections = { "setup", "chart", "createaccount", "currency", "costcentre", "journals", "receipts", "payments", "contras", "debitnotes", "creditnotes", "ledger", "cashbook", "bankbook", "customers", "customerstatement", "customeropening", "creditinvoices", "advancereceipts", "customeroutstanding", "customerageing", "trial", "audit", "settings", "permissions", "salesposting", "inventoryposting" };
        public static readonly IReadOnlyList<string> SalesPostingRoles = Array.AsReadOnly(
            new[] { "Sales", "SalesReturn", "Cash", "Knet", "Link" });
        public static readonly IReadOnlyList<string> InventoryPostingRoles = Array.AsReadOnly(
            new[] { "Inventory", "SupplierPayable", "Cash", "OpeningStockOffset", "DamageExpense", "TransferClearing" });
        public static readonly IReadOnlyList<string> InventorySourceVoucherTypes = Array.AsReadOnly(
            new[] { "Purchase", "PurchaseReturn", "OpeningStock", "StockDamage" });
        public static readonly IReadOnlyList<string> AccountTypes = Array.AsReadOnly(new[] { "Asset", "Liability", "Equity", "Revenue", "Expense" });
        public static readonly IReadOnlyList<string> VoucherTypes = Array.AsReadOnly(new[] { "Journal", "Opening", "Adjustment", "Accrual", "Prepayment", "Depreciation", "Closing" });
        private string Store { get { return Convert.ToString(Session["StoreCode"]).Trim(); } }
        private string Actor { get { return Convert.ToString(Session["UserName"]); } }

        [HttpGet]
        public ActionResult Index(int? companyId, string section = null, int? journalId = null,
            string from = null, string to = null, int page = 1, int? editAccountId = null, int? editYearId = null, int? roleId = null, bool editJournal = false, string voucherSearch = null, string voucherFilter = null, int? ledgerAccountId = null, string customerSearch = null, bool printCreditInvoices = false, bool printAdvanceReceipts = false)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            var defaultSection = string.IsNullOrEmpty(section);
            printCreditInvoices = printCreditInvoices && section == "creditinvoices";
            if (defaultSection) section = "setup";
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
                    From = (fromDate ?? (section == "customerageing" ? new DateTime(1900, 1, 1) : new DateTime(DateTime.Today.Year, 1, 1))).Date,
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
                    model.IsAdministrator = POS.Services.ModuleAccess.IsAdministrator(HttpContext);
                    model.GrantedPermissions = ReadPermissions(db, model.Company.Id);
                    model.SelectedRoleId = roleId;
                    model.EditJournal = (section == "journals" || section == "receipts" || section == "payments" || section == "contras" || section == "debitnotes" || section == "creditnotes") && editJournal && journalId.HasValue;
                    model.VoucherSearch = (voucherSearch ?? "").Trim();
                    if (model.VoucherSearch.Length > (section == "receipts" || section == "payments" ? 100 : 50)) return new HttpStatusCodeResult(400);
                    model.VoucherFilter = section == "journals" ? voucherFilter ?? "" : "";
                    if (model.VoucherFilter != "" && model.VoucherFilter != "Journal" &&
                        model.VoucherFilter != "Sales" && model.VoucherFilter != "SalesReturn" &&
                        model.VoucherFilter != "StockTransfer" && !InventorySourceVoucherTypes.Contains(model.VoucherFilter))
                        return new HttpStatusCodeResult(400);
                    if (model.EditJournal && !model.Can(section == "creditnotes" ? "CN_EDIT" : section == "debitnotes" ? "DN_EDIT" : section == "contras" ? "CV_EDIT" : section == "payments" ? "PV_EDIT" : section == "receipts" ? "RV_EDIT" : "JV_EDIT")) return new HttpStatusCodeResult(403);
                    if (defaultSection && !model.Can(ViewPermission(section)))
                    {
                        var first = Sections.FirstOrDefault(x => x != "createaccount" && model.Can(ViewPermission(x)));
                        if (first == null) return new HttpStatusCodeResult(403);
                        return RedirectToAction("Index", new { companyId = model.Company.Id, section = first });
                    }
                    if ((section == "permissions" || section == "settings" || section == "salesposting" || section == "inventoryposting") &&
                        !model.IsAdministrator) return new HttpStatusCodeResult(403);
                    if (!model.Can(ViewPermission(section))) return new HttpStatusCodeResult(403);
                    if (section=="customerstatement" || section=="customeroutstanding" || section=="advancereceipts" || section=="customeropening" || section=="creditinvoices" || section=="customerageing")
                        ViewData["UnlinkedCustomerCount"]=db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_CustomerLedger WHERE CompanyId=@company AND CustomerId IS NULL",Param("@company",model.Company.Id)).Single();
                    if (section == "chart" && editAccountId.HasValue)
                    {
                        if (!model.Can("COA_EDIT")) return new HttpStatusCodeResult(403);
                        return RedirectToAction("Index", new { companyId = model.Company.Id, section = "createaccount", editAccountId });
                    }
                    if (section == "createaccount" && !model.Can(editAccountId.HasValue ? "COA_EDIT" : "COA_ADD")) return new HttpStatusCodeResult(403);
                    if (section == "setup") model.CompanyProfile = ReadCompanyProfile(db);
                    if (section == "customerageing")
                    {
                        if (!OutstandingSchemaReady(db)) return new HttpStatusCodeResult(503,"Install AddNoteAllocationAR7.sql first.");
                        model.Accounts=ReadLedgerAccounts(db,model.Company.Id,"Customer");
                        var customers = ReadReportPosCustomers(db);
                        ViewData["AgeingPosCustomers"] = customers;
                        if (ledgerAccountId.HasValue && (ledgerAccountId < 0
                            ? !customers.Any(c => -c.id == ledgerAccountId.Value)
                            : !model.Accounts.Any(a => a.Id == ledgerAccountId.Value))) return HttpNotFound();
                        ViewData["LedgerAccountId"]=ledgerAccountId;
                        var ageing=ReadCustomerAgeing(db,model.Company.Id,ledgerAccountId,model.To);
                        if(ageing.Count>10000) return new HttpStatusCodeResult(400,"Select an individual customer (maximum 10,000 invoices).");
                        ViewData["CustomerAgeing"]=ageing;
                    }
                    if (section == "customeroutstanding")
                    {
                        if (!OutstandingSchemaReady(db)) return new HttpStatusCodeResult(503,"Install AddNoteAllocationAR7.sql first.");
                        model.Accounts=ReadLedgerAccounts(db,model.Company.Id,"Customer");
                        var customers = ReadReportPosCustomers(db);
                        ViewData["OutstandingPosCustomers"] = customers;
                        if (ledgerAccountId.HasValue && (ledgerAccountId < 0
                            ? !customers.Any(c => -c.id == ledgerAccountId.Value)
                            : !model.Accounts.Any(a => a.Id == ledgerAccountId.Value))) return HttpNotFound();
                        ViewData["LedgerAccountId"]=ledgerAccountId;
                        var outstanding=ReadCustomerOutstanding(db,model.Company.Id,ledgerAccountId,model.From,model.To);
                        if(outstanding.Count>10000) return new HttpStatusCodeResult(400,"Select an individual customer (maximum 10,000 customers).");
                        ViewData["CustomerOutstanding"]=outstanding;
                    }
                    if (section == "advancereceipts")
                    {
                        if (!model.Can("RV_VIEW")) return new HttpStatusCodeResult(403);
                        if (printAdvanceReceipts && !model.Can("AR_STMT_PRINT")) return new HttpStatusCodeResult(403);
                        if (db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_ActiveReceiptAllocation',N'V') IS NULL THEN 0 ELSE 1 END").Single()!=1)
                            return new HttpStatusCodeResult(503,"Install AddReceiptAllocationAR5.sql first.");
                        model.Accounts=ReadLedgerAccounts(db,model.Company.Id,"Customer");
                        // Keep linked customers on their ledger ID. Negative IDs identify POS-only customers.
                        var receiptCustomers = db.Database.SqlQuery<ReceiptCustomerOption>(@"
                            SELECT h.id AS CustomerId, h.Custno AS CustomerNo, h.CustomerName, h.MobileNo, m.AccountId
                            FROM dbo.POS_ShareHolder h
                            LEFT JOIN dbo.ACC_CustomerLedger m ON m.CustomerId=h.id AND m.CompanyId=@company
                            WHERE h.Custno > 0 ORDER BY h.Custno,h.id", Param("@company",model.Company.Id)).ToList();
                        var ledgers = model.Accounts.ToDictionary(a => a.Id);
                        var options = new List<LedgerAccount>();
                        foreach (var customer in receiptCustomers)
                        {
                            if (customer.AccountId.HasValue && !ledgers.Remove(customer.AccountId.Value)) continue;
                            var name = (customer.CustomerName + " " + customer.MobileNo).Trim();
                            options.Add(new LedgerAccount {
                                Id = customer.AccountId ?? -customer.CustomerId, Code = customer.CustomerNo.ToString(),
                                NameEn = name, NameAr = name
                            });
                        }
                        options.AddRange(model.Accounts.Where(a => ledgers.ContainsKey(a.Id)));
                        model.Accounts = options;
                        if(ledgerAccountId.HasValue && !model.Accounts.Any(a=>a.Id==ledgerAccountId.Value)) return HttpNotFound();
                        ViewData["LedgerAccountId"]=ledgerAccountId;
                        var advances=db.Database.SqlQuery<AdvanceReceiptRow>(@"WITH Eligible AS (
                            SELECT j.Id,j.JournalDate,COALESCE(j.VoucherNo,'#'+CONVERT(varchar(20),j.Id)) AS VoucherNo,
                            a.Id AS AccountId,a.Code,a.NameEn,a.NameAr,l.Credit AS OriginalAmount,
                            CONVERT(decimal(19,3),COALESCE(x.Allocated,0)) AS Allocated,
                            CONVERT(decimal(19,3),l.Credit-COALESCE(x.Allocated,0)) AS Available
                            FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                            JOIN dbo.ACC_CustomerLedger m ON m.CompanyId=l.CompanyId AND m.AccountId=l.AccountId
                            JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                            OUTER APPLY (SELECT CONVERT(decimal(19,3),SUM(z.Amount)) AS Allocated FROM dbo.ACC_ActiveReceiptAllocation z WHERE z.CompanyId=j.CompanyId AND z.ReceiptJournalId=j.Id) x
                            WHERE j.CompanyId=@company AND j.IsPosted=1 AND j.VoucherType='Receipt' AND j.ReversesId IS NULL
                            AND (m.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=m.CompanyId AND ci.AccountId=m.AccountId))
                            AND j.JournalDate BETWEEN @from AND @to AND (@account IS NULL OR l.AccountId=@account)
                            AND l.Credit>0 AND l.Credit>COALESCE(x.Allocated,0)
                            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
                            AND (SELECT COUNT(*) FROM dbo.ACC_JournalLine z WHERE z.CompanyId=j.CompanyId AND z.JournalId=j.Id AND z.Credit>0)=1
                        ) SELECT *,CONVERT(decimal(28,3),SUM(Available) OVER()) AS FilteredTotal FROM Eligible
                        ORDER BY JournalDate,Id OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY",
                        Param("@company",model.Company.Id),DateParam("@from",model.From),DateParam("@to",model.To),
                        new SqlParameter("@account",SqlDbType.Int){Value=ledgerAccountId.HasValue?(object)ledgerAccountId.Value:DBNull.Value},
                        Param("@offset",printAdvanceReceipts ? 0 : (model.Page-1)*25),Param("@limit",printAdvanceReceipts ? 10001 : 26)).ToList();
                        if (printAdvanceReceipts)
                        {
                            if (advances.Count > 10000)
                                return new HttpStatusCodeResult(400,"Narrow the date range or select a customer to print up to 10,000 receipts.");
                            return RenderAdvanceReceipts(db, model, advances);
                        }
                        ViewData["AdvanceReceipts"] = advances;
                    }
                    if (section == "creditinvoices" || section == "customerstatement")
                        ViewData["PosStatementCustomers"] = db.POS_ShareHolder.AsNoTracking()
                            .Where(c => c.Custno > 0).OrderBy(c => c.Custno).ThenBy(c => c.id).ToList();
                    if (section == "creditinvoices")
                    {
                        if (printCreditInvoices && !model.Can("AR_STMT_PRINT")) return new HttpStatusCodeResult(403);
                        if(db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_CreditInvoiceBalance',N'V') IS NULL OR OBJECT_ID(N'dbo.ACC_ActiveReceiptAllocation',N'V') IS NULL THEN 0 ELSE 1 END").Single()!=1)
                            return new HttpStatusCodeResult(503,"Install AddNoteAllocationAR7.sql before opening this report.");
                        model.Accounts=ReadLedgerAccounts(db,model.Company.Id,"Customer");
                        if (ledgerAccountId.HasValue && (ledgerAccountId < 0
                            ? !((List<POS_ShareHolder>)ViewData["PosStatementCustomers"]).Any(c => -c.id == ledgerAccountId.Value)
                            : !model.Accounts.Any(a => a.Id == ledgerAccountId.Value))) return HttpNotFound();
                        ViewData["LedgerAccountId"]=ledgerAccountId;
                        ViewData["CreditInvoices"]=db.Database.SqlQuery<CreditInvoiceRow>(@"SELECT c.InvoiceId,c.AccountId,c.InvoiceDate,c.DueDate,c.OriginalAmount,c.JournalId,
                            (SELECT b.Outstanding FROM dbo.ACC_CreditInvoiceBalance b WHERE b.CompanyId=c.CompanyId AND b.InvoiceId=c.InvoiceId) AS Outstanding,
                            a.Code,a.NameEn,a.NameAr,h.Store_No AS StoreCode,CONVERT(int,ISNULL(h.Ds_PosNo,0)) AS PosNo,CONVERT(int,ISNULL(h.Ds_InvoiceNo,0)) AS InvoiceNo,j.VoucherNo,
                            CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1) THEN 1 ELSE 0 END AS bit) AS IsReversed
                            FROM dbo.ACC_CreditInvoice c JOIN dbo.ACC_Account a ON a.CompanyId=c.CompanyId AND a.Id=c.AccountId
                            JOIN dbo.POS_DayMast h ON h.id=c.InvoiceId JOIN dbo.ACC_Journal j ON j.CompanyId=c.CompanyId AND j.Id=c.JournalId
                            WHERE c.CompanyId=@company AND c.InvoiceDate BETWEEN @from AND @to AND
                                (@account IS NULL OR c.AccountId=@account OR (@account<0 AND
                                    (h.PosCreditCustomerId=-CONVERT(bigint,@account) OR EXISTS (
                                        SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=c.CompanyId
                                            AND m.AccountId=c.AccountId AND m.CustomerId=-CONVERT(bigint,@account)))))
                            UNION ALL
                            SELECT h.id,0,d.InvoiceDate,NULL,CONVERT(decimal(19,3),h.Ds_Amount),0,
                                CONVERT(decimal(19,3),CASE WHEN h.Ds_Amount>ISNULL(p.Paid,0) THEN h.Ds_Amount-ISNULL(p.Paid,0) ELSE 0 END),
                                CONVERT(nvarchar(30),c.Custno),c.CustomerName,c.CustomerName,h.Store_No,
                                CONVERT(int,ISNULL(h.Ds_PosNo,0)),CONVERT(int,ISNULL(h.Ds_InvoiceNo,0)),NULL,CAST(0 AS bit)
                            FROM dbo.POS_DayMast h
                            JOIN dbo.POS_ShareHolder c ON c.id=h.PosCreditCustomerId
                            CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,CONVERT(char(8),h.Ds_DateNo),112),
                                TRY_CONVERT(date,h.Ds_Date,23),TRY_CONVERT(date,h.Ds_Date,105)) AS InvoiceDate) d
                            OUTER APPLY (SELECT CONVERT(decimal(19,3),SUM(a.Amount)) AS Paid
                                FROM dbo.POS_CustomerPaymentAllocation a JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId
                                WHERE a.InvoiceId=h.id AND r.ReversedUtc IS NULL) p
                            WHERE h.Store_No=@store AND h.Ds_PayMode='CREDIT' AND ISNULL(h.Ds_Cancel,0)=0 AND h.Ds_Amount>0
                                AND d.InvoiceDate BETWEEN @from AND @to
                                AND (@account IS NULL OR @account=-c.id)
                                AND NOT EXISTS (SELECT 1 FROM dbo.ACC_CreditInvoice posted WHERE posted.CompanyId=@company AND posted.InvoiceId=h.id)
                            ORDER BY InvoiceDate DESC,InvoiceId DESC OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY",
                            Param("@company",model.Company.Id),Param("@from",model.From),Param("@to",model.To),
                            Param("@store",Store),new SqlParameter("@account",SqlDbType.Int){Value=ledgerAccountId.HasValue?(object)ledgerAccountId.Value:DBNull.Value},Param("@offset",printCreditInvoices ? 0 : (model.Page-1)*25),Param("@limit",printCreditInvoices ? 10001 : 26)).ToList();
                        if (printCreditInvoices)
                        {
                            var invoices = (List<CreditInvoiceRow>)ViewData["CreditInvoices"];
                            if (invoices.Count > 10000)
                                return new HttpStatusCodeResult(400,"Narrow the date range or select a customer to print up to 10,000 invoices.");
                            return RenderCreditInvoices(db, model, invoices);
                        }
                        if(ledgerAccountId > 0 && model.Can("AR_ALLOCATE") && model.Can("RV_VIEW"))
                            ViewData["AllocationReceipts"]=db.Database.SqlQuery<AllocationReceiptRow>(@"SELECT TOP (200) j.Id,j.VoucherNo,j.JournalDate,
                                l.Credit-ISNULL((SELECT CONVERT(decimal(19,3),SUM(x.Amount)) FROM dbo.ACC_ActiveReceiptAllocation x WHERE x.CompanyId=j.CompanyId AND x.ReceiptJournalId=j.Id),0) AS Available
                                FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                                WHERE j.CompanyId=@company AND l.AccountId=@account AND l.Credit>0 AND j.IsPosted=1 AND j.VoucherType='Receipt' AND j.ReversesId IS NULL
                                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
                                AND (SELECT COUNT(*) FROM dbo.ACC_JournalLine z WHERE z.CompanyId=j.CompanyId AND z.JournalId=j.Id AND z.Credit>0)=1
                                AND l.Credit>ISNULL((SELECT CONVERT(decimal(19,3),SUM(x.Amount)) FROM dbo.ACC_ActiveReceiptAllocation x WHERE x.CompanyId=j.CompanyId AND x.ReceiptJournalId=j.Id),0)
                                ORDER BY j.JournalDate,j.Id",Param("@company",model.Company.Id),Param("@account",ledgerAccountId.Value)).ToList();
                        if(ledgerAccountId > 0 && model.Can("AR_NOTE_ALLOCATE"))
                            ViewData["AllocationNotes"]=ReadAllocationNotes(db,model.Company.Id,ledgerAccountId.Value,model.Can("DN_VIEW"),model.Can("CN_VIEW"),null);
                    }
                    if (section == "customeropening")
                    {
                        model.Accounts = ReadOpeningAccounts(db,model.Company.Id,true);
                        ViewData["OpeningOffsets"] = ReadOpeningAccounts(db,model.Company.Id,false);
                        ViewData["CustomerOpenings"] = ReadCustomerOpenings(db,model.Company.Id,model.Page);
                    }
                    if (section == "customers")
                    {
                        ViewData["LegacyCustomers"] = db.Database.SqlQuery<string>(@"SELECT a.Code+N' - '+a.NameEn FROM dbo.ACC_CustomerLedger m JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId WHERE m.CompanyId=@company AND m.CustomerId IS NULL ORDER BY a.Code",Param("@company",model.Company.Id)).ToList();
                        customerSearch=(customerSearch??"").Trim();
                        if(customerSearch.Length>100) return new HttpStatusCodeResult(400);
                        ViewData["CustomerSearch"]=customerSearch;
                        ViewData["Customers"] = ReadCustomerProfiles(db, model.Company.Id, model.Page, customerSearch);
                        if(model.IsAdministrator) ViewData["LegacyCustomerCandidates"]=ReadLegacyCustomerCandidates(db,model.Company.Id);
                    }
                    if (section == "ledger" || section == "cashbook" || section == "bankbook" || section == "customerstatement")
                    {
                        model.Accounts = ReadLedgerAccounts(db, model.Company.Id, BookAccountType(section));
                        if (section == "customerstatement")
                        {
                            if (ledgerAccountId < 0)
                            {
                                if (ledgerAccountId == int.MinValue) return HttpNotFound();
                                var statement = new CustomerStatementController.StatementPage { Store = Store };
                                if (!CustomerStatementController.LoadStatement(db, statement, -ledgerAccountId.Value, model.From, model.To))
                                    return HttpNotFound();
                                ViewData["PosCustomerStatement"] = statement;
                            }
                        }
                        if (ledgerAccountId.HasValue && !(section == "customerstatement" && ledgerAccountId < 0))
                        {
                            if (!model.Accounts.Any(a => a.Id == ledgerAccountId.Value)) return HttpNotFound();
                            var ledger = ReadGeneralLedger(db, model.Company.Id, ledgerAccountId.Value, model.From, model.To);
                            ViewData["GeneralLedger"] = ledger;
                        }
                        ViewData["LedgerAccountId"] = ledgerAccountId;
                    }
                    LoadSection(db, model, journalId);
                    if (section == "journals" && !journalId.HasValue && model.Can("JV_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "Journal");
                    if (section == "receipts" && !journalId.HasValue && model.Can("RV_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "Receipt");
                    if (section == "payments" && !journalId.HasValue && model.Can("PV_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "Payment");
                    if (section == "debitnotes" && !journalId.HasValue && model.Can("DN_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "DebitNote");
                    if (section == "creditnotes" && !journalId.HasValue && model.Can("CN_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "CreditNote");
                    if (section == "contras" && !journalId.HasValue && model.Can("CV_ADD"))
                        ViewData["JournalVoucherPreview"] = ReadVoucherNumberPreview(db, model.Company.Id, DateTime.Today, "Contra");
                    if ((section == "receipts" || section == "payments" || section == "contras" || section == "debitnotes" || section == "creditnotes") && (!journalId.HasValue || model.EditJournal))
                        {
                        var classified = db.Database.SqlQuery<ReceiptAccountClass>("SELECT Id, AccountType FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND CashBankType IN ('Cash','Bank')",Param("@company",model.Company.Id)).ToList();
                        ViewData["ReceiptCashIds"] = new HashSet<int>(classified.Where(a=>a.AccountType=="Asset").Select(a=>a.Id));
                        ViewData["ReceiptClassifiedIds"] = new HashSet<int>(classified.Select(a=>a.Id));
                    }
                    if (section == "debitnotes")
                    {
                        if (!journalId.HasValue || model.EditJournal)
                        {
                            ViewData["DebitNoteCustomerIds"] = DebitNotePartyIds(db, model.Company.Id, false);
                            ViewData["DebitNoteSupplierIds"] = DebitNotePartyIds(db, model.Company.Id, true);
                            ViewData["DebitNoteAdjustmentIds"] = DebitNoteAdjustmentIds(db, model.Company.Id);
                        }
                        if (model.Journal != null)
                            ViewData["DebitNoteReference"] = ReadDebitNoteReference(db, model.Company.Id, model.Journal.Id);
                    }
                    if (section == "creditnotes")
                    {
                        if (!journalId.HasValue || model.EditJournal)
                        {
                            ViewData["CreditNoteCustomerIds"] = DebitNotePartyIds(db, model.Company.Id, false);
                            ViewData["CreditNoteSupplierIds"] = DebitNotePartyIds(db, model.Company.Id, true);
                            ViewData["DebitNoteAdjustmentIds"] = DebitNoteAdjustmentIds(db, model.Company.Id);
                        }
                        if (model.Journal != null)
                            ViewData["CreditNoteReference"] = ReadCreditNoteReference(db, model.Company.Id, model.Journal.Id);
                    }
                    if (section == "setup" && editYearId.HasValue)
                    {
                        if (!model.Can("FY_EDIT")) return new HttpStatusCodeResult(403);
                        model.EditYear = model.FinancialYears.SingleOrDefault(y => y.Id == editYearId.Value);
                        if (model.EditYear == null) return HttpNotFound();
                    }
                    if (section == "createaccount" && editAccountId.HasValue)
                    {
                        model.EditAccount = model.ChartAccounts.SingleOrDefault(a => a.Id == editAccountId.Value);
                        if (model.EditAccount == null) return HttpNotFound();
                        if (!model.EditAccount.IsGroup)
                        {
                            ViewData["AccountBalances"] = db.Database.SqlQuery<LedgerAccount>(@"
SELECT CONVERT(decimal(28,3), COALESCE(SUM(CASE WHEN j.VoucherType = 'Opening' THEN l.Debit-l.Credit END), 0)) AS Opening,
       CONVERT(decimal(28,3), COALESCE(SUM(CASE WHEN j.VoucherType <> 'Opening' THEN l.Debit END), 0)) AS Debit,
       CONVERT(decimal(28,3), COALESCE(SUM(CASE WHEN j.VoucherType <> 'Opening' THEN l.Credit END), 0)) AS Credit
FROM dbo.ACC_JournalLine l
JOIN dbo.ACC_Journal j ON j.CompanyId=l.CompanyId AND j.Id=l.JournalId
WHERE l.CompanyId=@company AND l.AccountId=@account AND j.IsPosted=1 AND j.JournalDate<=@today",
                                Param("@company", model.Company.Id), Param("@account", model.EditAccount.Id),
                                DateParam("@today", DateTime.Today)).Single();
                        }
                    }
                }
                if ((section == "journals" || section == "receipts" || section == "payments" || section == "contras" || section == "debitnotes" || section == "creditnotes") && journalId.HasValue && model.Journal == null) return HttpNotFound();
                if (model.EditJournal && model.Journal.IsPosted) return new HttpStatusCodeResult(409);
                if (model.Journal != null && (section == "journals" || section == "receipts" || section == "payments" || section == "contras"))
                    ViewData["JournalManualReference"] = ReadJournalManualReference(db, model.Company.Id, model.Journal.Id);
                if (model.EditJournal) model.DraftVersion = DraftVersion(model.Journal, model.Lines, section == "creditnotes" ? Convert.ToString(ViewData["CreditNoteReference"]) : section == "debitnotes" ? Convert.ToString(ViewData["DebitNoteReference"]) : ViewData["JournalManualReference"] as string);
                return View("Index", model);
            }
        }

        [HttpGet]
        public ActionResult JournalVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null, string voucherFilter = null)
        {
            return Index(companyId, "journals", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch, voucherFilter: voucherFilter);
        }

        [HttpGet]
        public ActionResult ReceiptVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null)
        {
            return Index(companyId, "receipts", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch);
        }

        public sealed class ReceiptAccountClass { public int Id { get; set; } public string AccountType { get; set; } }
        private const string ReceiptPredicate = @"(VoucherType='Receipt' OR (VoucherType='Reversal' AND EXISTS(SELECT 1 FROM dbo.ACC_Journal src WHERE src.CompanyId=ACC_Journal.CompanyId AND src.Id=ACC_Journal.ReversesId AND src.VoucherType='Receipt')))";
        private static bool IsReceipt(POSDBMEntities db, int companyId, int id)
        {
            return db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + ReceiptPredicate, Param("@company",companyId),Param("@id",id)).Single() == 1;
        }

        [HttpGet]
        public ActionResult PrintReceipt(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, true);
        }

        [HttpGet]
        public ActionResult PaymentVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null)
        {
            return Index(companyId, "payments", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch);
        }

        private const string PaymentPredicate = @"(VoucherType='Payment' OR (VoucherType='Reversal' AND EXISTS(SELECT 1 FROM dbo.ACC_Journal src WHERE src.CompanyId=ACC_Journal.CompanyId AND src.Id=ACC_Journal.ReversesId AND src.VoucherType='Payment')))";
        private static bool IsPayment(POSDBMEntities db, int companyId, int id)
        {
            return db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + PaymentPredicate, Param("@company",companyId),Param("@id",id)).Single() == 1;
        }

        [HttpGet]
        public ActionResult PrintPayment(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, false, true);
        }

        [HttpGet]
        public ActionResult ContraVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null)
        {
            return Index(companyId, "contras", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch);
        }

        private const string ContraPredicate = @"(VoucherType='Contra' OR (VoucherType='Reversal' AND EXISTS(SELECT 1 FROM dbo.ACC_Journal src WHERE src.CompanyId=ACC_Journal.CompanyId AND src.Id=ACC_Journal.ReversesId AND src.VoucherType='Contra')))";
        private static bool IsContra(POSDBMEntities db, int companyId, int id)
        {
            return db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + ContraPredicate, Param("@company",companyId),Param("@id",id)).Single() == 1;
        }

        [HttpGet]
        public ActionResult PrintContra(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, false, false, true);
        }

        [HttpGet]
        public ActionResult DebitNoteVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null)
        {
            return Index(companyId, "debitnotes", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch);
        }

        private const string DebitNotePredicate = @"(VoucherType='DebitNote' OR (VoucherType='Reversal' AND EXISTS(SELECT 1 FROM dbo.ACC_Journal src WHERE src.CompanyId=ACC_Journal.CompanyId AND src.Id=ACC_Journal.ReversesId AND src.VoucherType='DebitNote')))";
        private static bool IsDebitNote(POSDBMEntities db, int companyId, int id)
        {
            return db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + DebitNotePredicate, Param("@company",companyId),Param("@id",id)).Single() == 1;
        }

        [HttpGet]
        public ActionResult PrintDebitNote(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, false, false, false, true);
        }

        [HttpGet]
        public ActionResult CreditNoteVoucher(int? companyId, int? journalId = null, int page = 1, bool editJournal = false, string voucherSearch = null)
        {
            return Index(companyId, "creditnotes", journalId, page: page, editJournal: editJournal, voucherSearch: voucherSearch);
        }

        private const string CreditNotePredicate = @"(VoucherType='CreditNote' OR (VoucherType='Reversal' AND EXISTS(SELECT 1 FROM dbo.ACC_Journal src WHERE src.CompanyId=ACC_Journal.CompanyId AND src.Id=ACC_Journal.ReversesId AND src.VoucherType='CreditNote')))";
        private static bool IsCreditNote(POSDBMEntities db, int companyId, int id)
        {
            return db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + CreditNotePredicate, Param("@company",companyId),Param("@id",id)).Single() == 1;
        }

        [HttpGet]
        public ActionResult PrintCreditNote(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, false, false, false, false, true);
        }

        [HttpGet]
        public ActionResult PrintJournal(int companyId, int journalId)
        {
            return PrintVoucher(companyId, journalId, false);
        }

        private ActionResult PrintVoucher(int companyId, int journalId, bool receipt, bool payment = false, bool contra = false, bool debitNote = false, bool creditNote = false)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if (Store.Length == 0) return HttpNotFound();
            var data = new DataTable();
            data.Columns.Add("Account", typeof(string));
            data.Columns.Add("Debit", typeof(decimal));
            data.Columns.Add("Credit", typeof(decimal));
            var arabic = Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            var parameters = new List<ReportParameter>();
            using (var db = new POSDBMEntities())
            using (var tx = db.Database.BeginTransaction())
            {
                var company = FindCompany(db);
                if (company == null || company.Id != companyId) return HttpNotFound();
                if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext))
                {
                    var grants = ReadPermissions(db, companyId);
                    if (!grants.Contains(creditNote ? "CN_VIEW" : debitNote ? "DN_VIEW" : contra ? "CV_VIEW" : payment ? "PV_VIEW" : receipt ? "RV_VIEW" : "JV_VIEW") || !grants.Contains(creditNote ? "CN_PRINT" : debitNote ? "DN_PRINT" : contra ? "CV_PRINT" : payment ? "PV_PRINT" : receipt ? "RV_PRINT" : "JV_PRINT")) return new HttpStatusCodeResult(403);
                }
                // Keep the header and lines consistent with concurrent accounting edits.
                var lockResult = db.Database.SqlQuery<int>(@"DECLARE @result int;
                    EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Shared',@LockOwner='Transaction',@LockTimeout=5000;
                    SELECT @result;",Param("@resource","Accounts:"+companyId)).Single();
                if (lockResult < 0) return new HttpStatusCodeResult(503, "Accounting update in progress. Please retry printing.");
                var journal = db.Database.SqlQuery<AccountingJournal>("SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id", Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                if (journal == null || IsReceipt(db,companyId,journalId) != receipt || IsPayment(db,companyId,journalId) != payment || IsContra(db,companyId,journalId) != contra || IsDebitNote(db,companyId,journalId) != debitNote || IsCreditNote(db,companyId,journalId) != creditNote) return HttpNotFound();
                // One read for the voucher's account names and amounts; never use submitted form amounts.
                var details = db.Database.SqlQuery<JournalPrintLine>(@"SELECT a.Code + N' - ' + CASE WHEN @arabic=1 THEN a.NameAr ELSE a.NameEn END AS Account, l.Debit,l.Credit
                    FROM dbo.ACC_JournalLine l JOIN dbo.ACC_Account a ON a.CompanyId=l.CompanyId AND a.Id=l.AccountId
                    WHERE l.CompanyId=@company AND l.JournalId=@id ORDER BY l.LineNumber",Param("@company",companyId),Param("@id",journalId),Param("@arabic",arabic)).ToList();
                if (details.Count == 0) return HttpNotFound();
                foreach (var line in details) data.Rows.Add(line.Account,line.Debit,line.Credit);
                var profile = ReadCompanyProfile(db);
                parameters.Add(new ReportParameter("CompanyAddress", profile == null ? "" : ((arabic ? profile.AddressAr : profile.AddressEn) ?? "")));
                parameters.Add(new ReportParameter("CompanyPhone", profile == null ? "" : (profile.Phone ?? "")));
                parameters.Add(new ReportParameter("PrintedBy", (arabic ? "طبع بواسطة: " : "Printed by: ") + Actor + " / " + DateTime.Now.ToString("dd-MM-yyyy HH:mm")));
                parameters.Add(new ReportParameter("Company", (arabic ? company.NameAr : company.NameEn) ?? ""));
                parameters.Add(new ReportParameter("Title", creditNote ? (arabic ? "إشعار دائن" : "Credit Note Voucher") : debitNote ? (arabic ? "إشعار مدين" : "Debit Note Voucher") : contra ? (arabic ? "سند تحويل نقدي" : "Contra Voucher") : payment ? (arabic ? "سند صرف" : "Payment Voucher") : receipt ? (arabic ? "سند قبض" : "Receipt Voucher") : (arabic ? "سند قيد" : "Journal Voucher")));
                parameters.Add(new ReportParameter("Voucher", (journal.VoucherNo ?? ("#"+journal.Id)) + " / " + journal.VoucherType));
                parameters.Add(new ReportParameter("Date", journal.JournalDate.ToString("dd-MM-yyyy",CultureInfo.InvariantCulture)));
                parameters.Add(new ReportParameter("Status", journal.IsPosted ? (arabic ? "مرحل" : "POSTED") : (arabic ? "مسودة - غير مرحل" : "DRAFT - NOT POSTED")));
                var printNarration = journal.Narration ?? "";
                if (!debitNote && !creditNote)
                {
                    var manualReference = ReadJournalManualReference(db, companyId, journalId);
                    if (!string.IsNullOrEmpty(manualReference))
                        printNarration = (arabic ? "رقم السند اليدوي: " : "Manual voucher no.: ") + manualReference + "\n" + printNarration;
                }
                if (debitNote || creditNote)
                {
                    var reference = creditNote ? ReadCreditNoteReference(db, companyId, journalId) : ReadDebitNoteReference(db, companyId, journalId);
                    if (!string.IsNullOrEmpty(reference)) printNarration += "\n" + (arabic ? "مرجع الفاتورة: " : "Invoice reference: ") + reference;
                }
                parameters.Add(new ReportParameter("Narration", printNarration));
                parameters.Add(new ReportParameter("AccountLabel", arabic ? "الحساب" : "Ledger account"));
                parameters.Add(new ReportParameter("DebitLabel", arabic ? "مدين (د.ك)" : "Debit (KWD)"));
                parameters.Add(new ReportParameter("CreditLabel", arabic ? "دائن (د.ك)" : "Credit (KWD)"));
                parameters.Add(new ReportParameter("TotalLabel", arabic ? "الإجمالي" : "Total"));
                parameters.Add(new ReportParameter("Signatures", arabic ? "أعد بواسطة                         راجع بواسطة                         اعتماد" : "Prepared by                         Checked by                         Authorized by"));
                tx.Commit();
            }
            using (var report = new LocalReport())
            {
                report.ReportPath = Server.MapPath(creditNote ? "~/Reports/CreditNoteVoucher.rdlc" : debitNote ? "~/Reports/DebitNoteVoucher.rdlc" : contra ? "~/Reports/ContraVoucher.rdlc" : payment ? "~/Reports/PaymentVoucher.rdlc" : receipt ? "~/Reports/ReceiptVoucher.rdlc" : "~/Reports/JournalVoucher.rdlc");
                report.DataSources.Add(new ReportDataSource("JournalLines", data));
                report.SetParameters(parameters);
                Response.Cache.SetNoStore();
                Response.AppendHeader("Content-Disposition", "inline; filename=" + (creditNote ? "CreditNoteVoucher-" : debitNote ? "DebitNoteVoucher-" : contra ? "ContraVoucher-" : payment ? "PaymentVoucher-" : receipt ? "ReceiptVoucher-" : "JournalVoucher-") + journalId + ".pdf");
                return File(report.Render("PDF"), "application/pdf");
            }
        }

        public sealed class GeneralLedgerLine
        {
            public int JournalId { get; set; }
            public int LineNumber { get; set; }
            public DateTime JournalDate { get; set; }
            public string VoucherNo { get; set; }
            public string VoucherType { get; set; }
            public string Narration { get; set; }
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
            public decimal Balance { get; set; }
        }

        public sealed class GeneralLedgerResult
        {
            public decimal Opening { get; set; }
            public List<GeneralLedgerLine> Lines { get; set; }
            public bool TooLarge { get; set; }
            public decimal Debit { get { return Lines.Sum(l => l.Debit); } }
            public decimal Credit { get { return Lines.Sum(l => l.Credit); } }
            public decimal Closing { get { return Opening + Debit - Credit; } }
        }

        private static string BookAccountType(string section)
        {
            return section == "cashbook" ? "Cash" : section == "bankbook" ? "Bank" : section == "customerstatement" ? "Customer" : "";
        }

        private static List<LedgerAccount> ReadLedgerAccounts(POSDBMEntities db, int companyId, string bookType = "")
        {
            return db.Database.SqlQuery<LedgerAccount>(@"SELECT Id,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,IsActive,
                CAST(0 AS decimal(19,3)) AS Opening,CAST(0 AS decimal(19,3)) AS Debit,CAST(0 AS decimal(19,3)) AS Credit
                FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0
                AND (@bookType='' OR (AccountType='Asset' AND CashBankType=@bookType)
                  OR (@bookType='Customer' AND EXISTS (SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=ACC_Account.CompanyId AND m.AccountId=ACC_Account.Id AND (m.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=m.CompanyId AND ci.AccountId=m.AccountId))))
)
                ORDER BY Code,Id",Param("@company",companyId),Param("@bookType",bookType)).ToList();
        }

        // One statement reads opening and period movements. Reversals are ordinary posted lines.
        private static GeneralLedgerResult ReadGeneralLedger(POSDBMEntities db, int companyId, int accountId, DateTime from, DateTime to)
        {
            var rows = db.Database.SqlQuery<GeneralLedgerLine>(@"WITH Movements AS (
                SELECT j.Id AS JournalId,CONVERT(int,l.LineNumber) AS LineNumber,j.JournalDate,
                COALESCE(j.VoucherNo,'#'+CONVERT(varchar(20),j.Id)) AS VoucherNo,j.VoucherType,COALESCE(j.Narration,N'') AS Narration,l.Debit,l.Credit
                FROM dbo.ACC_JournalLine l JOIN dbo.ACC_Journal j ON j.CompanyId=l.CompanyId AND j.Id=l.JournalId
                WHERE l.CompanyId=@company AND l.AccountId=@account AND j.IsPosted=1 AND j.JournalDate<=@to
            ), Opening AS (
                SELECT CAST(COALESCE(SUM(Debit-Credit),0) AS decimal(28,3)) AS Balance FROM Movements WHERE JournalDate<@from
            ), PeriodRows AS (
                SELECT TOP (10001) * FROM Movements WHERE JournalDate>=@from ORDER BY JournalDate,JournalId,LineNumber
            )
            SELECT 0 AS JournalId,0 AS LineNumber,@from AS JournalDate,CAST('' AS varchar(50)) AS VoucherNo,
                   CAST('' AS varchar(16)) AS VoucherType,CAST(N'' AS nvarchar(500)) AS Narration,
                   CAST(0 AS decimal(19,3)) AS Debit,CAST(0 AS decimal(19,3)) AS Credit,Balance FROM Opening
            UNION ALL
            SELECT JournalId,LineNumber,JournalDate,VoucherNo,VoucherType,Narration,Debit,Credit,CAST(0 AS decimal(28,3)) FROM PeriodRows
            ORDER BY JournalDate,JournalId,LineNumber",Param("@company",companyId),Param("@account",accountId),DateParam("@from",from),DateParam("@to",to)).ToList();
            var opening = rows[0].Balance;
            rows.RemoveAt(0);
            if (rows.Count > 10000) return new GeneralLedgerResult { Opening=opening, Lines=new List<GeneralLedgerLine>(), TooLarge=true };
            decimal balance = opening;
            foreach (var row in rows) { balance += row.Debit-row.Credit; row.Balance=balance; }
            return new GeneralLedgerResult { Opening=opening, Lines=rows };
        }

        public static string GeneralLedgerBalance(decimal value)
        {
            return Math.Abs(value).ToString("N3",CultureInfo.InvariantCulture) + (value>0 ? " Dr" : value<0 ? " Cr" : "");
        }

        public static string GeneralLedgerType(string value, bool arabic)
        {
            if (!arabic) return value;
            switch(value) {
                case "Journal": return "قيد يومية"; case "Opening": return "افتتاحي"; case "Receipt": return "سند قبض";
                case "Payment": return "سند صرف"; case "Contra": return "تحويل نقدي"; case "DebitNote": return "إشعار مدين";
                case "CreditNote": return "إشعار دائن"; case "Reversal": return "عكس"; case "Sales": return "مبيعات";
                case "SalesReturn": return "مرتجع مبيعات"; case "Purchase": return "مشتريات"; case "PurchaseReturn": return "مرتجع مشتريات";
                case "StockTransfer": return "تحويل مخزون"; case "OpeningStock": return "مخزون افتتاحي"; case "StockDamage": return "تلف مخزون";
                case "Adjustment": return "تسوية"; case "Accrual": return "استحقاق"; case "Prepayment": return "دفعة مقدمة";
                case "Depreciation": return "إهلاك"; case "Closing": return "إقفال"; default: return value;
            }
        }

        [HttpGet]
        public ActionResult GeneralLedger(int? companyId, int? ledgerAccountId = null, string from = null, string to = null)
        {
            return Index(companyId,"ledger",from:from,to:to,ledgerAccountId:ledgerAccountId);
        }

        [HttpGet]
        public ActionResult PrintGeneralLedger(int companyId, int ledgerAccountId, string from, string to)
        {
            return PrintLedgerBook(companyId,ledgerAccountId,from,to,"ledger");
        }

        [HttpGet]
        public ActionResult CashBook(int? companyId, int? ledgerAccountId = null, string from = null, string to = null)
        {
            return Index(companyId,"cashbook",from:from,to:to,ledgerAccountId:ledgerAccountId);
        }

        [HttpGet]
        public ActionResult BankBook(int? companyId, int? ledgerAccountId = null, string from = null, string to = null)
        {
            return Index(companyId,"bankbook",from:from,to:to,ledgerAccountId:ledgerAccountId);
        }

        [HttpGet]
        public ActionResult PrintCashBook(int companyId, int ledgerAccountId, string from, string to)
        {
            return PrintLedgerBook(companyId,ledgerAccountId,from,to,"cashbook");
        }

        [HttpGet]
        public ActionResult PrintBankBook(int companyId, int ledgerAccountId, string from, string to)
        {
            return PrintLedgerBook(companyId,ledgerAccountId,from,to,"bankbook");
        }

        public sealed class CustomerProfileRow
        {
            public int AccountId { get; set; }
            public int CustomerNo { get; set; }
            public string CivilId { get; set; }
            public string Address { get; set; }
            public string Code { get; set; }
            public string NameEn { get; set; }
            public string NameAr { get; set; }
            public bool IsActive { get; set; }
            public string Phone { get; set; }
            public string Email { get; set; }
            public decimal CreditLimit { get; set; }
            public int PaymentDays { get; set; }
        }
        private static List<CustomerProfileRow> ReadCustomerProfiles(POSDBMEntities db,int companyId,int page,string search)
        {
            return db.Database.SqlQuery<CustomerProfileRow>(@"SELECT a.Id AS AccountId,h.Custno AS CustomerNo,a.Code,h.CustomerName AS NameEn,a.NameAr,a.IsActive,
                h.CivilId,h.Address,COALESCE(h.MobileNo,N'') AS Phone,COALESCE(p.Email,N'') AS Email,
                COALESCE(p.CreditLimit,0) AS CreditLimit,COALESCE(p.PaymentDays,0) AS PaymentDays
                FROM dbo.ACC_CustomerLedger m JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                JOIN dbo.POS_ShareHolder h ON h.id=m.CustomerId
                JOIN dbo.ACC_CustomerProfile p ON p.CompanyId=m.CompanyId AND p.AccountId=m.AccountId
                WHERE m.CompanyId=@company AND (@search=N'' OR CHARINDEX(@search,CONVERT(nvarchar(20),h.Custno))>0 OR CHARINDEX(@search,h.CustomerName)>0 OR CHARINDEX(@search,h.MobileNo)>0)
                ORDER BY h.Custno,a.Id OFFSET @offset ROWS FETCH NEXT 26 ROWS ONLY",
                Param("@company",companyId),Param("@search",search),Param("@offset",(page-1)*25)).ToList();
        }
        [HttpGet]
        public ActionResult CustomerMaster(int? companyId,int page=1,string customerSearch=null) { return Index(companyId,"customers",page:page,customerSearch:customerSearch); }
        public sealed class ExistingPosCustomerRow
        {
            public int CustomerId { get; set; }
            public string Name { get; set; }
            public string Phone { get; set; }
            public string CivilId { get; set; }
            public string Address { get; set; }
            public int? LinkedCompanyId { get; set; }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult LookupExistingPosCustomer(int companyId, int customerNo)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if (Store.Length == 0 || customerNo <= 0) return new HttpStatusCodeResult(400);
            using (var db = new POSDBMEntities())
            {
                var company = FindCompany(db);
                if (company == null || company.Id != companyId) return HttpNotFound();
                if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext))
                {
                    var grants = ReadPermissions(db, companyId);
                    if (!grants.Contains("AR_VIEW") || !grants.Contains("AR_ADD")) return new HttpStatusCodeResult(403);
                }
                var rows = db.Database.SqlQuery<ExistingPosCustomerRow>(@"SELECT TOP (2) h.id CustomerId,
                    h.CustomerName Name,h.MobileNo Phone,h.CivilId,h.Address,m.CompanyId LinkedCompanyId
                    FROM dbo.POS_ShareHolder h LEFT JOIN dbo.ACC_CustomerLedger m ON m.CustomerId=h.id
                    WHERE h.Custno=@no ORDER BY h.id", Param("@no",customerNo)).ToList();
                if (rows.Count == 0) return Json(new { status = "notfound" });
                if (rows.Count != 1) return Json(new { status = "duplicate" });
                var row = rows[0];
                if (row.LinkedCompanyId.HasValue) return Json(new { status = "linked" });
                return Json(new { status = "ok", name = row.Name ?? "", phone = row.Phone ?? "", civilId = row.CivilId ?? "", address = row.Address ?? "" });
            }
        }

        [HttpGet]
        public ActionResult CustomerStatement(int? companyId,int? ledgerAccountId=null,string from=null,string to=null)
        { return Index(companyId,"customerstatement",from:from,to:to,ledgerAccountId:ledgerAccountId); }
        [HttpGet]
        public ActionResult PrintCustomerStatement(int companyId,int ledgerAccountId,string from,string to)
        {
            if (ledgerAccountId >= 0)
                return PrintLedgerBook(companyId,ledgerAccountId,from,to,"customerstatement");
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if (Store.Length == 0 || ledgerAccountId == int.MinValue) return HttpNotFound();
            var start = ParseDate(from);
            var end = ParseDate(to);
            if (!start.HasValue || !end.HasValue || start.Value > end.Value) return new HttpStatusCodeResult(400);
            using (var db = new POSDBMEntities())
            {
                var company = FindCompany(db);
                if (company == null || company.Id != companyId) return HttpNotFound();
                if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext))
                {
                    var grants = ReadPermissions(db, companyId);
                    if (!grants.Contains("AR_STMT_VIEW") || !grants.Contains("AR_STMT_PRINT"))
                        return new HttpStatusCodeResult(403);
                }
                var statement = new CustomerStatementController.StatementPage { Store = Store };
                if (!CustomerStatementController.LoadStatement(db, statement, -ledgerAccountId, start, end))
                    return HttpNotFound();
                return CustomerStatementController.PrintStatement(statement, Session, Response);
            }
        }
        // Only existing unlinked registrations may be reviewed for migration; never expose arbitrary asset ledgers.
        private const string LegacyCustomerPredicate = @"m.CustomerId IS NULL AND a.IsActive=1 AND a.IsGroup=0 AND a.IsControl=0 AND a.AccountType='Asset' AND a.CashBankType='None'
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_InventoryPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_InventoryPosting x JOIN dbo.ACC_JournalLine l ON l.CompanyId=x.CompanyId AND l.JournalId=x.JournalId WHERE l.CompanyId=a.CompanyId AND l.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_TransferPosting x JOIN dbo.ACC_JournalLine l ON l.CompanyId=x.CompanyId AND l.JournalId=x.JournalId WHERE l.CompanyId=a.CompanyId AND l.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPosting x JOIN dbo.ACC_JournalLine l ON l.CompanyId=x.CompanyId AND l.JournalId=x.JournalId WHERE l.CompanyId=a.CompanyId AND l.AccountId=a.Id AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=x.CompanyId AND ci.JournalId=x.JournalId AND ci.AccountId=a.Id))";
        private static List<CustomerProfileRow> ReadLegacyCustomerCandidates(POSDBMEntities db,int companyId)
        {
            return db.Database.SqlQuery<CustomerProfileRow>(@"SELECT a.Id AccountId,0 CustomerNo,a.Code,a.NameEn,a.NameAr,a.IsActive,CAST(NULL AS nvarchar(12)) CivilId,CAST(NULL AS nvarchar(500)) Address,
              COALESCE(p.Phone,N'') Phone,COALESCE(p.Email,N'') Email,COALESCE(p.CreditLimit,0) CreditLimit,COALESCE(p.PaymentDays,0) PaymentDays
              FROM dbo.ACC_CustomerLedger m JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId LEFT JOIN dbo.ACC_CustomerProfile p ON p.CompanyId=m.CompanyId AND p.AccountId=m.AccountId
              WHERE m.CompanyId=@company AND "+LegacyCustomerPredicate+" ORDER BY a.Code,a.Id",Param("@company",companyId)).ToList();
        }

        private static void ValidateCustomerDetails(string name,string phone,string civilId,string address,string email,decimal creditLimit,int paymentDays)
        {
            Require(!string.IsNullOrWhiteSpace(name) && name.Trim().Length<=50,"Customer name is required (maximum 50 characters).");
            Require(!string.IsNullOrWhiteSpace(phone) && System.Text.RegularExpressions.Regex.IsMatch(phone.Trim(),@"^[0-9]{1,10}$"),"Enter a mobile number of up to 10 digits.");
            Require(string.IsNullOrWhiteSpace(civilId) || System.Text.RegularExpressions.Regex.IsMatch(civilId.Trim(),@"^[0-9]{12}$"),"Civil ID must contain 12 digits when provided.");
            Text(address,500,false); Text(email,150,false);
            Require(creditLimit>=0 && creditLimit<=9999999999999999.999m && decimal.Round(creditLimit,3)==creditLimit && paymentDays>=0 && paymentDays<=3650,"Invalid credit limit or payment terms.");
            if(!string.IsNullOrWhiteSpace(email)) { try { var e=new System.Net.Mail.MailAddress(email.Trim()); Require(e.Address==email.Trim(),"Invalid email address."); } catch(FormatException) { Require(false,"Invalid email address."); } }
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateCustomer(int companyId,string name,string phone,string civilId,string address,string email,decimal creditLimit,int paymentDays,int? existingCustomerNo=null,int? legacyAccountId=null,bool confirmLegacy=false)
        {
            return Change(companyId,"customers","AR_ADD",db=>{
                ValidateCustomerDetails(name,phone,civilId,address,email,creditLimit,paymentDays);
                name=name.Trim(); phone=phone.Trim();
                if(legacyAccountId.HasValue)
                {
                    Require(POS.Services.ModuleAccess.IsAdministrator(HttpContext) && confirmLegacy,"Only an administrator may confirm a genuine legacy customer ledger migration.");
                    var legacy=ReadLegacyCustomerCandidates(db,companyId).SingleOrDefault(x=>x.AccountId==legacyAccountId.Value);
                    Require(legacy!=null && (string.Equals((legacy.NameEn??"").Trim(),name,StringComparison.OrdinalIgnoreCase) || string.Equals((legacy.NameAr??"").Trim(),name,StringComparison.OrdinalIgnoreCase)),"Legacy ledger must be eligible and its name must match the verified customer name exactly.");
                    Require(string.IsNullOrWhiteSpace(legacy.Phone) || string.Equals(legacy.Phone.Trim(),phone,StringComparison.Ordinal),"Legacy ledger phone does not match. Reconcile the identity before migration.");
                }
                // Global POS customer numbers share the legacy namespace. Serialize number allocation with a table lock.
                var maxNo=db.Database.SqlQuery<int>("SELECT ISNULL(MAX(Custno),0) FROM dbo.POS_ShareHolder WITH (TABLOCKX,HOLDLOCK)").Single();
                int customerId,customerNo;
                if(existingCustomerNo.HasValue)
                {
                    Require(existingCustomerNo.Value>0,"Invalid existing customer number.");
                    var matches=db.Database.SqlQuery<int>("SELECT id FROM dbo.POS_ShareHolder WHERE Custno=@no",Param("@no",existingCustomerNo.Value)).ToList();
                    Require(matches.Count==1,"Existing POS customer number must identify exactly one record.");
                    customerId=matches[0]; customerNo=existingCustomerNo.Value;
                    Require(db.Database.SqlQuery<int>("SELECT id FROM dbo.POS_ShareHolder WHERE id=@id AND MobileNo=@phone",Param("@id",customerId),Param("@phone",phone)).Any(),"Existing customer mobile must match the POS record.");
                    Require(!db.Database.SqlQuery<int>("SELECT AccountId FROM dbo.ACC_CustomerLedger WHERE CustomerId=@id",Param("@id",customerId)).Any(),"This POS customer is already linked to an accounting company.");
                }
                else
                {
                    Require(maxNo<int.MaxValue,"Customer number range exhausted.");
                    Require(!db.Database.SqlQuery<int>("SELECT id FROM dbo.POS_ShareHolder WHERE MobileNo=@phone",Param("@phone",phone)).Any(),"Mobile already exists. Enter the existing POS customer number to register it.");
                    customerNo=Math.Max(0,maxNo)+1;
                    customerId=db.Database.SqlQuery<int>(@"INSERT dbo.POS_ShareHolder(Custno,Purchaseamt,CustomerName,MobileNo,CivilId,Address) OUTPUT INSERTED.id VALUES(@no,0,@name,@phone,@civil,@address)",Param("@no",customerNo),Param("@name",name),Param("@phone",phone),Param("@civil",Text(civilId,12,false)),Param("@address",Text(address,500,false))).Single();
                }
                Require(!db.Database.SqlQuery<int>("SELECT id FROM dbo.POS_ShareHolder WHERE id<>@id AND (MobileNo=@phone OR (NULLIF(@civil,N'') IS NOT NULL AND CivilId=@civil))",Param("@id",customerId),Param("@phone",phone),Param("@civil",Text(civilId,12,false))).Any(),"Duplicate mobile or Civil ID.");
                int accountId;
                if(legacyAccountId.HasValue)
                {
                    accountId=legacyAccountId.Value;
                    Require(db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_CustomerLedger SET CustomerId=@id WHERE CompanyId=@company AND AccountId=@account AND CustomerId IS NULL",Param("@id",customerId),Param("@company",companyId),Param("@account",accountId))==1,"Legacy customer mapping changed. Reload and try again.");
                }
                else
                {
                    var group=db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND Code=N'AR-CUSTOMERS' AND AccountType='Asset' AND IsGroup=1 AND IsActive=1 AND IsControl=0 AND CashBankType='None'",Param("@company",companyId)).SingleOrDefault();
                    if(group==0)
                    {
                        Require(!db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND Code=N'AR-CUSTOMERS'",Param("@company",companyId)).Any(),"Reserved customer group code is already used by an incompatible account. Review Chart of Accounts.");
                        // Prefer the standard Current Assets group, then the Assets group; never put children under a detail ledger.
                        var parent=db.Database.SqlQuery<int?>(@"SELECT TOP (1) CAST(Id AS int) FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=1 AND IsActive=1 AND AccountType='Asset' AND Code IN (N'1100',N'1000') ORDER BY CASE WHEN Code=N'1100' THEN 0 ELSE 1 END",Param("@company",companyId)).SingleOrDefault();
                        group=db.Database.SqlQuery<int>(@"INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,IsActive,NormalBalance,IsControl,CashBankType) OUTPUT INSERTED.Id VALUES(@company,N'AR-CUSTOMERS',N'Customer Receivables',N'ذمم العملاء','Asset',@parent,1,1,'Debit',0,'None')",Param("@company",companyId),Param("@parent",parent)).Single();
                        Audit(db,companyId,"Account",group,"Created","Customer Receivables group");
                    }
                    accountId=db.Database.SqlQuery<int>(@"INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,IsActive,NormalBalance,IsControl,CashBankType) OUTPUT INSERTED.Id VALUES(@company,@code,@name,@name,'Asset',@parent,0,1,'Debit',0,'None')",Param("@company",companyId),Param("@code","AR-C-"+customerNo),Param("@name",name),Param("@parent",group)).Single();
                    db.Database.ExecuteSqlCommand("INSERT dbo.ACC_CustomerLedger(CompanyId,AccountId,CustomerId) VALUES(@company,@account,@id)",Param("@company",companyId),Param("@account",accountId),Param("@id",customerId));
                    Audit(db,companyId,"Account",accountId,"Created","Customer ledger");
                }
                db.Database.ExecuteSqlCommand(@"UPDATE dbo.POS_ShareHolder SET CustomerName=@name,MobileNo=@phone,CivilId=@civil,Address=@address WHERE id=@id;
                    UPDATE dbo.ACC_CustomerProfile SET Phone=@phone,Email=@email,CreditLimit=@limit,PaymentDays=@days WHERE CompanyId=@company AND AccountId=@account;
                    IF @@ROWCOUNT=0 INSERT dbo.ACC_CustomerProfile(CompanyId,AccountId,Phone,Email,CreditLimit,PaymentDays) VALUES(@company,@account,@phone,@email,@limit,@days);",
                    Param("@id",customerId),Param("@company",companyId),Param("@account",accountId),Param("@name",name),Param("@phone",phone),Param("@civil",Text(civilId,12,false)),Param("@address",Text(address,500,false)),Param("@email",Text(email,150,false)),Param("@limit",creditLimit),Param("@days",paymentDays));
                Audit(db,companyId,"Customer",accountId,legacyAccountId.HasValue?"Linked":"Created","POS customer no: "+customerNo); return null;
            });
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveCustomerProfile(int companyId,int accountId,string name,string phone,string civilId,string address,string email,decimal creditLimit,int paymentDays)
        {
            return Change(companyId,"customers","AR_EDIT",db=>{
                ValidateCustomerDetails(name,phone,civilId,address,email,creditLimit,paymentDays);
                name=name.Trim(); phone=phone.Trim();
                var customerId=db.Database.SqlQuery<int>("SELECT CustomerId FROM dbo.ACC_CustomerLedger WHERE CompanyId=@company AND AccountId=@account AND CustomerId IS NOT NULL",Param("@company",companyId),Param("@account",accountId)).SingleOrDefault();
                Require(customerId>0,"Customer is not linked to a POS customer record.");
                Require(!db.Database.SqlQuery<int>("SELECT id FROM dbo.POS_ShareHolder WITH (UPDLOCK,HOLDLOCK) WHERE id<>@id AND (MobileNo=@phone OR (NULLIF(@civil,N'') IS NOT NULL AND CivilId=@civil))",Param("@id",customerId),Param("@phone",phone),Param("@civil",Text(civilId,12,false))).Any(),"Duplicate mobile or Civil ID.");
                db.Database.ExecuteSqlCommand(@"UPDATE dbo.POS_ShareHolder SET CustomerName=@name,MobileNo=@phone,CivilId=@civil,Address=@address WHERE id=@id;
                    UPDATE dbo.ACC_Account SET NameEn=@name,NameAr=@name WHERE CompanyId=@company AND Id=@account;
                    UPDATE dbo.ACC_CustomerProfile SET Phone=@phone,Email=@email,CreditLimit=@limit,PaymentDays=@days WHERE CompanyId=@company AND AccountId=@account;",
                    Param("@id",customerId),Param("@company",companyId),Param("@account",accountId),Param("@name",name),Param("@phone",phone),Param("@civil",Text(civilId,12,false)),Param("@address",Text(address,500,false)),Param("@email",Text(email,150,false)),Param("@limit",creditLimit),Param("@days",paymentDays));
                Audit(db,companyId,"Customer",accountId,"Profile saved"); return null;
            });
        }

        public sealed class CreditInvoiceRow
        {
            public int InvoiceId {get;set;} public int AccountId {get;set;} public int JournalId {get;set;}
            public DateTime InvoiceDate {get;set;} public DateTime? DueDate {get;set;} public decimal OriginalAmount {get;set;} public decimal Outstanding {get;set;}
            public string Code {get;set;} public string NameEn {get;set;} public string NameAr {get;set;}
            public string StoreCode {get;set;} public int PosNo {get;set;} public int InvoiceNo {get;set;}
            public string VoucherNo {get;set;} public bool IsReversed {get;set;}
            public string StatusText(Func<string, string, string> tr)
            {
                if (IsReversed) return tr("Reversed", "معكوس");
                if (Outstanding == 0) return tr("Settled", "مسدد");
                if (Outstanding < OriginalAmount) return tr("Partial", "جزئي");
                if (Outstanding > OriginalAmount) return tr("Adjusted", "معدل");
                return tr("Unpaid", "غير مسدد");
            }
        }

        private ActionResult RenderCreditInvoices(POSDBMEntities db, AccountingPage model, List<CreditInvoiceRow> invoices)
        {
            var arabic = Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            Func<string, string, string> tr = (en, ar) => arabic ? ar : en;
            var data = new DataTable();
            foreach (var column in new[] { "TxnDate", "VoucherNo", "VoucherType", "Narration", "Debit", "Credit", "Balance" })
                data.Columns.Add(column, typeof(string));
            foreach (var r in invoices)
            {
                data.Rows.Add(r.InvoiceDate.ToString("dd-MM-yyyy") + Environment.NewLine + (r.DueDate?.ToString("dd-MM-yyyy") ?? "-"),
                    r.StoreCode + " / " + r.PosNo + " / " + r.InvoiceNo, r.VoucherNo ?? "-",
                    r.Code + " - " + (arabic ? r.NameAr : r.NameEn), r.OriginalAmount.ToString("N3"),
                    (r.IsReversed ? 0m : r.Outstanding).ToString("N3"), r.StatusText(tr));
            }
            var labels = new[] { tr("Date / Due", "التاريخ / الاستحقاق"), tr("Invoice", "الفاتورة"), tr("Voucher", "السند"),
                tr("Customer", "العميل"), tr("Original", "الأصلي"), tr("Outstanding", "المستحق"), tr("Status", "الحالة") };
            return RenderReceivablesReport(db, model, data, labels, arabic, "CreditInvoices.pdf",
                tr("Credit Sales Invoices (KWD)", "فواتير المبيعات الآجلة (د.ك)"), tr("Invoice dates", "تواريخ الفواتير"),
                tr("Invoices: ", "عدد الفواتير: ") + invoices.Count, invoices.Count == 0 ? tr("No invoices found.", "لا توجد فواتير.") : "",
                invoices.Sum(r => r.OriginalAmount), invoices.Where(r => !r.IsReversed).Sum(r => r.Outstanding), null);
        }

        [HttpGet]
        public ActionResult PrintTrialBalance(int companyId, string from, string to)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts))
                return new HttpStatusCodeResult(403);
            if (Store.Length == 0) return HttpNotFound();

            var start = ParseDate(from);
            var end = ParseDate(to);
            if (!start.HasValue || !end.HasValue || start.Value > end.Value)
                return new HttpStatusCodeResult(400, "Enter a valid date range in dd-MM-yyyy format.");

            using (var db = new POSDBMEntities())
            {
                var company = FindCompany(db);
                if (company == null || company.Id != companyId) return HttpNotFound();
                var model = new AccountingPage
                {
                    Company = company, Section = "trial", Page = 1, From = start.Value.Date, To = end.Value.Date,
                    IsAdministrator = POS.Services.ModuleAccess.IsAdministrator(HttpContext),
                    GrantedPermissions = ReadPermissions(db, company.Id)
                };
                if (!model.Can("TB_VIEW")) return new HttpStatusCodeResult(403);

                LoadSection(db, model, null);
                bool arabic = Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
                Func<string, string, string> tr = (en, ar) => arabic ? ar : en;
                var data = new DataTable();
                foreach (var column in new[] { "TxnDate", "VoucherNo", "VoucherType", "Narration", "Debit", "Credit", "Balance" })
                    data.Columns.Add(column, typeof(string));
                foreach (var account in model.Accounts)
                    data.Rows.Add(account.Code, (arabic ? account.NameAr : account.NameEn) ?? "",
                        "", account.Opening.ToString("N3"), account.Debit.ToString("N3"), account.Credit.ToString("N3"),
                        (account.Opening + account.Debit - account.Credit).ToString("N3"));

                var opening = model.Accounts.Sum(a => a.Opening);
                var debit = model.Accounts.Sum(a => a.Debit);
                var credit = model.Accounts.Sum(a => a.Credit);
                var labels = new[] { tr("Code", "الرمز"), tr("Account", "الحساب"), "",
                    tr("Opening (Dr - Cr)", "الرصيد الافتتاحي"), tr("Debit", "مدين"),
                    tr("Credit", "دائن"), tr("Closing (Dr - Cr)", "الرصيد الختامي") };

                return RenderReceivablesReport(db, model, data, labels, arabic, "TrialBalance.pdf",
                    tr("Trial Balance (KWD)", "ميزان المراجعة (د.ك)"),
                    tr("Period", "الفترة"), model.Accounts.Count == 0
                        ? tr("No posted balances", "لا توجد أرصدة مرحّلة") : "",
                    tr("Total opening balance: ", "إجمالي الرصيد الافتتاحي: ") + opening.ToString("N3"),
                    debit, credit, opening + debit - credit);
            }
        }

        private ActionResult RenderReceivablesReport(POSDBMEntities db, AccountingPage model, DataTable data, string[] labels,
            bool arabic, string filename, string title, string dateLabel, string status, string narration,
            decimal original, decimal secondTotal, decimal? closing)
        {
            var profile = ReadCompanyProfile(db);
            var parameters = new List<ReportParameter>
            {
                new ReportParameter("Company", (arabic ? model.Company.NameAr : model.Company.NameEn) ?? ""),
                new ReportParameter("CompanyAddress", profile == null ? "" : ((arabic ? profile.AddressAr : profile.AddressEn) ?? "")),
                new ReportParameter("CompanyPhone", profile?.Phone ?? ""),
                new ReportParameter("Title", title),
                new ReportParameter("Voucher", dateLabel),
                new ReportParameter("Date", model.From.ToString("dd-MM-yyyy") + " - " + model.To.ToString("dd-MM-yyyy")),
                new ReportParameter("Status", status),
                new ReportParameter("Narration", narration),
                new ReportParameter("TotalLabel", arabic ? "الإجماليات" : "Totals"),
                new ReportParameter("TotalDebit", original.ToString("N3")),
                new ReportParameter("TotalCredit", secondTotal.ToString("N3")),
                new ReportParameter("Closing", closing?.ToString("N3") ?? ""),
                new ReportParameter("Signatures", ""),
                new ReportParameter("PrintedBy", Actor + " / " + DateTime.Now.ToString("dd-MM-yyyy HH:mm"))
            };
            for (int i = 0; i < labels.Length; i++)
                parameters.Add(new ReportParameter("Label" + i, labels[i]));
            using (var report = new LocalReport())
            {
                report.ReportPath = Server.MapPath("~/Reports/GeneralLedger.rdlc");
                report.DataSources.Add(new ReportDataSource("JournalLines", data));
                report.SetParameters(parameters);
                var pdf = report.Render("PDF");
                Response.Cache.SetNoStore();
                Response.AppendHeader("Content-Disposition", "inline; filename=" + filename);
                return File(pdf, "application/pdf");
            }
        }
        [HttpGet]
        public ActionResult CreditInvoices(int? companyId,string from=null,string to=null,int? ledgerAccountId=null,int page=1)
        { return Index(companyId,"creditinvoices",from:from,to:to,page:page,ledgerAccountId:ledgerAccountId); }
        [HttpGet]
        public ActionResult PrintCreditInvoices(int companyId, string from, string to, int? ledgerAccountId)
        {
            return Index(companyId, "creditinvoices", from: from, to: to, ledgerAccountId: ledgerAccountId, printCreditInvoices: true);
        }

        public sealed class CustomerOutstandingRow
        {
            public int AccountId {get;set;}
            public string Code {get;set;} public string NameEn {get;set;} public string NameAr {get;set;}
            public decimal Original {get;set;} public decimal DebitNotes {get;set;} public decimal CreditNotes {get;set;}
            public decimal Receipts {get;set;} public decimal Outstanding {get;set;} public decimal AllOutstanding {get;set;}
            public decimal Available {get;set;} public decimal Ledger {get;set;}
            public decimal Difference {get{return AccountId < 0 ? 0 : Ledger-AllOutstanding+Available;}}
        }
        private static bool OutstandingSchemaReady(POSDBMEntities db)
        {
            return db.Database.SqlQuery<int>(@"SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_CreditInvoiceBalance',N'V') IS NOT NULL
                AND OBJECT_ID(N'dbo.ACC_ActiveReceiptAllocation',N'V') IS NOT NULL AND OBJECT_ID(N'dbo.ACC_ActiveNoteAllocation',N'V') IS NOT NULL THEN 1 ELSE 0 END").Single()==1;
        }
        // Current posted position; invoice dates filter a cohort, not a historical balance.
        private static List<POS_ShareHolder> ReadReportPosCustomers(POSDBMEntities db)
        {
            return db.POS_ShareHolder.AsNoTracking().Where(c => c.Custno > 0)
                .OrderBy(c => c.Custno).ThenBy(c => c.id).ToList();
        }

        private List<CustomerOutstandingRow> ReadCustomerOutstanding(POSDBMEntities db,int companyId,int? accountId,DateTime from,DateTime to)
        {
            return db.Database.SqlQuery<CustomerOutstandingRow>(@"WITH Customers AS (
                SELECT a.Id AccountId,a.Code,a.NameEn,a.NameAr FROM dbo.ACC_CustomerLedger m
                JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                WHERE m.CompanyId=@company AND a.IsGroup=0 AND (m.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=m.CompanyId AND ci.AccountId=m.AccountId)) AND (@account IS NULL OR a.Id=@account)
            ), Notes AS (
                SELECT InvoiceId,SUM(CASE WHEN VoucherType='DebitNote' THEN Amount ELSE 0 END) DebitNotes,
                SUM(CASE WHEN VoucherType='CreditNote' THEN Amount ELSE 0 END) CreditNotes
                FROM dbo.ACC_ActiveNoteAllocation WHERE CompanyId=@company GROUP BY InvoiceId
            ), ReceiptByInvoice AS (
                SELECT InvoiceId,SUM(Amount) Paid FROM dbo.ACC_ActiveReceiptAllocation WHERE CompanyId=@company GROUP BY InvoiceId
            ), Invoices AS (
                SELECT c.AccountId,
                SUM(CASE WHEN c.InvoiceDate BETWEEN @from AND @to THEN c.OriginalAmount ELSE 0 END) Original,
                SUM(CASE WHEN c.InvoiceDate BETWEEN @from AND @to THEN ISNULL(n.DebitNotes,0) ELSE 0 END) DebitNotes,
                SUM(CASE WHEN c.InvoiceDate BETWEEN @from AND @to THEN ISNULL(n.CreditNotes,0) ELSE 0 END) CreditNotes,
                SUM(CASE WHEN c.InvoiceDate BETWEEN @from AND @to THEN ISNULL(r.Paid,0) ELSE 0 END) Receipts,
                SUM(CASE WHEN c.InvoiceDate BETWEEN @from AND @to THEN b.Outstanding ELSE 0 END) Outstanding,
                SUM(b.Outstanding) AllOutstanding
                FROM dbo.ACC_CreditInvoice c JOIN Customers a ON a.AccountId=c.AccountId
                JOIN dbo.ACC_CreditInvoiceBalance b ON b.CompanyId=c.CompanyId AND b.InvoiceId=c.InvoiceId
                JOIN dbo.ACC_Journal j ON j.CompanyId=c.CompanyId AND j.Id=c.JournalId
                LEFT JOIN Notes n ON n.InvoiceId=c.InvoiceId LEFT JOIN ReceiptByInvoice r ON r.InvoiceId=c.InvoiceId
                WHERE c.CompanyId=@company AND j.IsPosted=1 AND j.ReversesId IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal z WHERE z.CompanyId=j.CompanyId AND z.ReversesId=j.Id AND z.IsPosted=1)
                GROUP BY c.AccountId
            ), ReceiptUse AS (
                SELECT ReceiptJournalId,SUM(Amount) Used FROM dbo.ACC_ActiveReceiptAllocation WHERE CompanyId=@company GROUP BY ReceiptJournalId
            ), Advances AS (
                SELECT l.AccountId,SUM(CONVERT(decimal(28,3),l.Credit)-CONVERT(decimal(28,3),ISNULL(u.Used,0))) Available
                FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                JOIN Customers a ON a.AccountId=l.AccountId LEFT JOIN ReceiptUse u ON u.ReceiptJournalId=j.Id
                WHERE j.CompanyId=@company AND j.IsPosted=1 AND j.VoucherType='Receipt' AND j.ReversesId IS NULL AND l.Credit>0
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal z WHERE z.CompanyId=j.CompanyId AND z.ReversesId=j.Id AND z.IsPosted=1)
                AND (SELECT COUNT(*) FROM dbo.ACC_JournalLine z WHERE z.CompanyId=j.CompanyId AND z.JournalId=j.Id AND z.Credit>0)=1
                GROUP BY l.AccountId
            ), Ledger AS (
                SELECT l.AccountId,SUM(l.Debit-l.Credit) Ledger
                FROM dbo.ACC_JournalLine l JOIN dbo.ACC_Journal j ON j.CompanyId=l.CompanyId AND j.Id=l.JournalId
                JOIN Customers a ON a.AccountId=l.AccountId WHERE l.CompanyId=@company AND j.IsPosted=1 GROUP BY l.AccountId
            ), PosInvoices AS (
                SELECT h.id, h.PosCreditCustomerId CustomerId, h.Ds_Amount Amount,
                    COALESCE(TRY_CONVERT(date,CONVERT(char(8),h.Ds_DateNo),112),
                        TRY_CONVERT(date,h.Ds_Date,23),TRY_CONVERT(date,h.Ds_Date,105)) InvoiceDate
                FROM dbo.POS_DayMast h
                WHERE h.Store_No=@store AND h.Ds_PayMode='CREDIT' AND ISNULL(h.Ds_Cancel,0)=0
                    AND h.Ds_Amount>0 AND h.PosCreditCustomerId IS NOT NULL
                    AND (@account IS NULL OR @account=-h.PosCreditCustomerId)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice c WHERE c.CompanyId=@company AND c.InvoiceId=h.id)
            ), PosTotals AS (
                SELECT i.CustomerId,
                    SUM(CASE WHEN i.InvoiceDate BETWEEN @from AND @to THEN i.Amount ELSE 0 END) Original,
                    SUM(CASE WHEN i.InvoiceDate BETWEEN @from AND @to THEN ISNULL(p.Paid,0) ELSE 0 END) Receipts,
                    SUM(CASE WHEN i.InvoiceDate BETWEEN @from AND @to THEN b.Due ELSE 0 END) Outstanding,
                    SUM(b.Due) AllOutstanding
                FROM PosInvoices i
                OUTER APPLY (SELECT CONVERT(decimal(28,3),SUM(a.Amount)) Paid
                    FROM dbo.POS_CustomerPaymentAllocation a JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId
                    WHERE a.InvoiceId=i.id AND r.ReversedUtc IS NULL) p
                CROSS APPLY (SELECT CASE WHEN i.Amount>ISNULL(p.Paid,0) THEN i.Amount-ISNULL(p.Paid,0) ELSE 0 END Due) b
                GROUP BY i.CustomerId
            ), Results AS (
                SELECT a.*,CAST(ISNULL(i.Original,0) AS decimal(28,3)) Original,
                CAST(ISNULL(i.DebitNotes,0) AS decimal(28,3)) DebitNotes,CAST(ISNULL(i.CreditNotes,0) AS decimal(28,3)) CreditNotes,
                CAST(ISNULL(i.Receipts,0) AS decimal(28,3)) Receipts,CAST(ISNULL(i.Outstanding,0) AS decimal(28,3)) Outstanding,
                CAST(ISNULL(i.AllOutstanding,0) AS decimal(28,3)) AllOutstanding,CAST(ISNULL(v.Available,0) AS decimal(28,3)) Available,
                CAST(ISNULL(l.Ledger,0) AS decimal(28,3)) Ledger
                FROM Customers a LEFT JOIN Invoices i ON i.AccountId=a.AccountId LEFT JOIN Advances v ON v.AccountId=a.AccountId
                LEFT JOIN Ledger l ON l.AccountId=a.AccountId
                UNION ALL
                SELECT -c.id,CONVERT(nvarchar(30),c.Custno),c.CustomerName,c.CustomerName,
                    ISNULL(p.Original,0),0,0,ISNULL(p.Receipts,0),ISNULL(p.Outstanding,0),ISNULL(p.AllOutstanding,0),0,0
                FROM dbo.POS_ShareHolder c LEFT JOIN PosTotals p ON p.CustomerId=c.id
                WHERE c.Custno>0 AND (p.CustomerId IS NOT NULL OR @account=-c.id)
            )
            SELECT TOP (10001) * FROM Results ORDER BY Code,AccountId",
                Param("@company",companyId),new SqlParameter("@account",SqlDbType.Int){Value=accountId.HasValue?(object)accountId.Value:DBNull.Value},DateParam("@from",from),DateParam("@to",to),Param("@store",Store)).ToList();
        }
        [HttpGet]
        public ActionResult CustomerOutstanding(int? companyId,string from=null,string to=null,int? ledgerAccountId=null,int page=1)
        { return Index(companyId,"customeroutstanding",from:from,to:to,page:page,ledgerAccountId:ledgerAccountId); }
        [HttpGet]
        public ActionResult PrintCustomerOutstanding(int companyId,string from,string to,int? ledgerAccountId=null)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext,POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if(Store.Length==0) return HttpNotFound();
            var start=ParseDate(from); var end=ParseDate(to);
            if(!start.HasValue || !end.HasValue || start.Value>end.Value) return new HttpStatusCodeResult(400);
            var arabic=Convert.ToString(Session["lang"]).StartsWith("ar",StringComparison.OrdinalIgnoreCase);
            Func<string,string,string> tr=(en,ar)=>arabic?ar:en;
            var data=new DataTable();
            foreach(var column in new[]{"TxnDate","VoucherNo","VoucherType","Narration","Debit","Credit","Balance"}) data.Columns.Add(column,typeof(string));
            var parameters=new List<ReportParameter>();
            using(var db=new POSDBMEntities())
            {
                var company=FindCompany(db); if(company==null || company.Id!=companyId) return HttpNotFound();
                if(!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) {
                    var grants=ReadPermissions(db,companyId);
                    if(!grants.Contains("AR_STMT_VIEW") || !grants.Contains("AR_STMT_PRINT")) return new HttpStatusCodeResult(403);
                }
                if(!OutstandingSchemaReady(db)) return new HttpStatusCodeResult(503,"Install AddNoteAllocationAR7.sql first.");
                var rows=ReadCustomerOutstanding(db,companyId,ledgerAccountId,start.Value,end.Value);
                if(ledgerAccountId.HasValue && !rows.Any()) return HttpNotFound();
                if(rows.Count>10000) return new HttpStatusCodeResult(400,"Select an individual customer (maximum 10,000 customers).");
                foreach(var r in rows) data.Rows.Add(r.Code,(arabic?r.NameAr:r.NameEn)??"",r.Outstanding.ToString("N3"),
                    tr("Original: ","الأصلي: ")+r.Original.ToString("N3")+" | "+tr("DN: ","مدين: ")+r.DebitNotes.ToString("N3")+" | "+tr("CN: ","دائن: ")+r.CreditNotes.ToString("N3")+" | "+tr("Receipts: ","المقبوضات: ")+r.Receipts.ToString("N3")+" | "+tr("All invoices: ","كل الفواتير: ")+r.AllOutstanding.ToString("N3"),
                    r.Available.ToString("N3"),GeneralLedgerBalance(r.Ledger),r.Difference.ToString("N3"));
                var profile=ReadCompanyProfile(db);
                parameters.Add(new ReportParameter("Company",(arabic?company.NameAr:company.NameEn)??""));
                parameters.Add(new ReportParameter("CompanyAddress",profile==null?"":((arabic?profile.AddressAr:profile.AddressEn)??"")));
                parameters.Add(new ReportParameter("CompanyPhone",profile==null?"":(profile.Phone??"")));
                parameters.Add(new ReportParameter("Title",tr("Customer Outstanding (KWD)","أرصدة العملاء المستحقة (د.ك)")));
                parameters.Add(new ReportParameter("Voucher",tr("Invoice dates","تواريخ الفواتير")));
                parameters.Add(new ReportParameter("Date",start.Value.ToString("dd-MM-yyyy")+" - "+end.Value.ToString("dd-MM-yyyy")));
                parameters.Add(new ReportParameter("Status",tr("Current balances; unlinked ledger-only registrations excluded; dates filter invoices only","الأرصدة الحالية؛ الحسابات غير المرتبطة دون فواتير مستبعدة؛ التواريخ لتصفية الفواتير فقط")));
                parameters.Add(new ReportParameter("Narration",tr("Filtered outstanding: ","المستحق حسب التصفية: ")+rows.Sum(r=>r.Outstanding).ToString("N3")+" | "+tr("All invoice outstanding: ","مستحق كل الفواتير: ")+rows.Sum(r=>r.AllOutstanding).ToString("N3")));
                parameters.Add(new ReportParameter("TotalLabel",tr("Totals","الإجماليات")));
                parameters.Add(new ReportParameter("TotalDebit",rows.Sum(r=>r.Available).ToString("N3")));
                parameters.Add(new ReportParameter("TotalCredit",GeneralLedgerBalance(rows.Sum(r=>r.Ledger))));
                parameters.Add(new ReportParameter("Closing",rows.Sum(r=>r.Difference).ToString("N3")));
                parameters.Add(new ReportParameter("Signatures",tr("Residual = ledger - all invoice outstanding + unallocated receipts; review other postings.","الفرق = الأستاذ - مستحق كل الفواتير + المقبوضات غير المخصصة؛ راجع القيود الأخرى.")));
                parameters.Add(new ReportParameter("PrintedBy",Actor+" / "+DateTime.Now.ToString("dd-MM-yyyy HH:mm")));
                string[] labels={tr("Code","الرمز"),tr("Customer","العميل"),tr("Filtered due","المستحق"),tr("Invoice breakdown","تفاصيل الفواتير"),tr("Unallocated","غير مخصص"),tr("Net ledger","صافي الأستاذ"),tr("Residual","الفرق")};
                for(int i=0;i<labels.Length;i++) parameters.Add(new ReportParameter("Label"+i,labels[i]));
            }
            using(var report=new LocalReport()) {
                report.ReportPath=Server.MapPath("~/Reports/GeneralLedger.rdlc");
                report.DataSources.Add(new ReportDataSource("JournalLines",data)); report.SetParameters(parameters);
                Response.Cache.SetNoStore(); Response.AppendHeader("Content-Disposition","inline; filename=CustomerOutstanding.pdf");
                return File(report.Render("PDF"),"application/pdf");
            }
        }
        public sealed class CustomerAgeingRow
        {
            public int AccountId {get;set;} public int InvoiceId {get;set;}
            public int? InvoiceNo {get;set;} public int? PosNo {get;set;} public string StoreCode {get;set;}
            public string Code {get;set;} public string NameEn {get;set;} public string NameAr {get;set;}
            public DateTime InvoiceDate {get;set;} public DateTime DueDate {get;set;}
            public int Days {get;set;} public decimal Outstanding {get;set;}
        }
        public sealed class AgeingSummary
        {
            public int AccountId {get;set;} public string Code {get;set;} public string NameEn {get;set;} public string NameAr {get;set;}
            public decimal Current {get;set;} public decimal Days30 {get;set;} public decimal Days60 {get;set;}
            public decimal Days90 {get;set;} public decimal Older {get;set;} public decimal Total {get{return Current+Days30+Days60+Days90+Older;}}
        }
        public static List<AgeingSummary> SummarizeAgeing(IEnumerable<CustomerAgeingRow> rows)
        {
            return rows.GroupBy(r=>new {r.AccountId,r.Code,r.NameEn,r.NameAr}).Select(g=>new AgeingSummary {
                AccountId=g.Key.AccountId,Code=g.Key.Code,NameEn=g.Key.NameEn,NameAr=g.Key.NameAr,
                Current=g.Where(r=>r.Days<=0).Sum(r=>r.Outstanding),Days30=g.Where(r=>r.Days>0&&r.Days<=30).Sum(r=>r.Outstanding),
                Days60=g.Where(r=>r.Days>30&&r.Days<=60).Sum(r=>r.Outstanding),Days90=g.Where(r=>r.Days>60&&r.Days<=90).Sum(r=>r.Outstanding),
                Older=g.Where(r=>r.Days>90).Sum(r=>r.Outstanding)}).OrderBy(r=>r.Code).ThenBy(r=>r.AccountId).ToList();
        }
        private List<CustomerAgeingRow> ReadCustomerAgeing(POSDBMEntities db,int companyId,int? accountId,DateTime asOf)
        {
            return db.Database.SqlQuery<CustomerAgeingRow>(@"WITH ActiveJournal AS (
                SELECT j.Id,j.VoucherType FROM dbo.ACC_Journal j WHERE j.CompanyId=@company AND j.IsPosted=1 AND j.ReversesId IS NULL AND j.JournalDate<=@asOf
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal z WHERE z.CompanyId=j.CompanyId AND z.ReversesId=j.Id AND z.IsPosted=1 AND z.JournalDate<=@asOf)
            ), Receipts AS (
                SELECT r.InvoiceId,SUM(r.Amount) Paid FROM dbo.ACC_ReceiptAllocation r JOIN ActiveJournal j ON j.Id=r.ReceiptJournalId AND j.VoucherType='Receipt'
                WHERE r.CompanyId=@company AND r.AllocationDate<=@asOf GROUP BY r.InvoiceId
            ), Notes AS (
                SELECT n.InvoiceId,SUM(CASE WHEN j.VoucherType='DebitNote' THEN n.Amount ELSE -n.Amount END) Adjusted
                FROM dbo.ACC_NoteAllocation n JOIN ActiveJournal j ON j.Id=n.NoteJournalId AND j.VoucherType IN ('DebitNote','CreditNote')
                WHERE n.CompanyId=@company AND n.AllocationDate<=@asOf GROUP BY n.InvoiceId
            ), Balances AS (
                SELECT c.AccountId,c.InvoiceId,CONVERT(int,h.Ds_InvoiceNo) InvoiceNo,CONVERT(int,h.Ds_PosNo) PosNo,h.Store_No StoreCode,a.Code,a.NameEn,a.NameAr,c.InvoiceDate,c.DueDate,DATEDIFF(day,c.DueDate,@asOf) Days,
                CONVERT(decimal(28,3),CONVERT(decimal(28,3),c.OriginalAmount)+CONVERT(decimal(28,3),ISNULL(n.Adjusted,0))-CONVERT(decimal(28,3),ISNULL(r.Paid,0))) Outstanding
                FROM dbo.ACC_CreditInvoice c JOIN ActiveJournal j ON j.Id=c.JournalId
                JOIN dbo.ACC_CustomerLedger m ON m.CompanyId=c.CompanyId AND m.AccountId=c.AccountId
                JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                LEFT JOIN dbo.POS_DayMast h ON h.id=c.InvoiceId
                LEFT JOIN Receipts r ON r.InvoiceId=c.InvoiceId LEFT JOIN Notes n ON n.InvoiceId=c.InvoiceId
                WHERE c.CompanyId=@company AND a.IsGroup=0 AND c.InvoiceDate<=@asOf AND (@account IS NULL OR c.AccountId=@account)
                UNION ALL
                SELECT -c.id,h.id,CONVERT(int,h.Ds_InvoiceNo),CONVERT(int,h.Ds_PosNo),h.Store_No,
                    CONVERT(nvarchar(30),c.Custno),c.CustomerName,c.CustomerName,d.InvoiceDate,d.InvoiceDate,
                    DATEDIFF(day,d.InvoiceDate,@asOf),
                    CONVERT(decimal(28,3),CASE WHEN h.Ds_Amount>ISNULL(p.Paid,0) THEN h.Ds_Amount-ISNULL(p.Paid,0) ELSE 0 END)
                FROM dbo.POS_DayMast h JOIN dbo.POS_ShareHolder c ON c.id=h.PosCreditCustomerId
                CROSS APPLY (SELECT COALESCE(TRY_CONVERT(date,CONVERT(char(8),h.Ds_DateNo),112),
                    TRY_CONVERT(date,h.Ds_Date,23),TRY_CONVERT(date,h.Ds_Date,105)) InvoiceDate) d
                OUTER APPLY (SELECT CONVERT(decimal(28,3),SUM(a.Amount)) Paid
                    FROM dbo.POS_CustomerPaymentAllocation a JOIN dbo.POS_CustomerPayment r ON r.Id=a.PaymentId
                    WHERE a.InvoiceId=h.id AND r.PaidUtc<@cutoffUtc
                    AND (r.ReversedUtc IS NULL OR r.ReversedUtc>=@cutoffUtc)) p
                WHERE h.Store_No=@store AND h.Ds_PayMode='CREDIT' AND ISNULL(h.Ds_Cancel,0)=0
                    AND h.Ds_Amount>0 AND c.Custno>0 AND d.InvoiceDate<=@asOf
                    AND (@account IS NULL OR @account=-c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=@company AND ci.InvoiceId=h.id)
            ) SELECT TOP (10001) * FROM Balances WHERE Outstanding<>0 ORDER BY Code,AccountId,DueDate,InvoiceId",
                Param("@company",companyId),new SqlParameter("@account",SqlDbType.Int){Value=accountId.HasValue?(object)accountId.Value:DBNull.Value},DateParam("@asOf",asOf),Param("@store",Store),
                Param("@cutoffUtc",asOf.Date.AddHours(21))).ToList();
        }
        [HttpGet]
        public ActionResult CustomerAgeing(int? companyId,string to=null,int? ledgerAccountId=null,int page=1)
        { return Index(companyId,"customerageing",to:to,page:page,ledgerAccountId:ledgerAccountId); }
        [HttpGet]
        public ActionResult PrintCustomerAgeing(int companyId,string to,int? ledgerAccountId=null)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext,POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if(Store.Length==0) return HttpNotFound();
            var end=ParseDate(to);
            if(!end.HasValue) return new HttpStatusCodeResult(400);
            var arabic=Convert.ToString(Session["lang"]).StartsWith("ar",StringComparison.OrdinalIgnoreCase);
            Func<string,string,string> tr=(en,ar)=>arabic?ar:en;
            var data=new DataTable();
            foreach(var column in new[]{"TxnDate","VoucherNo","VoucherType","Narration","Debit","Credit","Balance"}) data.Columns.Add(column,typeof(string));
            var parameters=new List<ReportParameter>();
            using(var db=new POSDBMEntities())
            {
                var company=FindCompany(db); if(company==null || company.Id!=companyId) return HttpNotFound();
                if(!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) {
                    var grants=ReadPermissions(db,companyId);
                    if(!grants.Contains("AR_STMT_VIEW") || !grants.Contains("AR_STMT_PRINT")) return new HttpStatusCodeResult(403);
                }
                if(!OutstandingSchemaReady(db)) return new HttpStatusCodeResult(503,"Install AddNoteAllocationAR7.sql first.");
                var detail=ReadCustomerAgeing(db,companyId,ledgerAccountId,end.Value);
                if(detail.Count>10000) return new HttpStatusCodeResult(400,"Maximum 10,000 invoices; select a customer.");
                var rows=SummarizeAgeing(detail);
                if (ledgerAccountId.HasValue && (ledgerAccountId < 0
                    ? !db.POS_ShareHolder.Any(c => c.Custno > 0 && -c.id == ledgerAccountId.Value)
                    : !ReadLedgerAccounts(db,companyId,"Customer").Any(a=>a.Id==ledgerAccountId.Value))) return HttpNotFound();
                if(rows.Count>10000) return new HttpStatusCodeResult(400,"Select an individual customer (maximum 10,000 customers).");
                foreach(var r in rows) data.Rows.Add(r.Code+" - "+(arabic?r.NameAr:r.NameEn),r.Current.ToString("N3"),r.Days30.ToString("N3"),r.Days60.ToString("N3"),r.Days90.ToString("N3"),r.Older.ToString("N3"),r.Total.ToString("N3"));
                var profile=ReadCompanyProfile(db);
                parameters.Add(new ReportParameter("Company",(arabic?company.NameAr:company.NameEn)??""));
                parameters.Add(new ReportParameter("CompanyAddress",profile==null?"":((arabic?profile.AddressAr:profile.AddressEn)??"")));
                parameters.Add(new ReportParameter("CompanyPhone",profile==null?"":(profile.Phone??"")));
                parameters.Add(new ReportParameter("Title",tr("Customer Ageing (KWD)","أعمار ديون العملاء (د.ك)")));
                parameters.Add(new ReportParameter("Voucher",tr("As of date","كما في تاريخ")));
                parameters.Add(new ReportParameter("Date",end.Value.ToString("dd-MM-yyyy")));
                parameters.Add(new ReportParameter("Status",tr("Effective accounting dates; not an audit-time snapshot","حسب التواريخ المحاسبية وليس وقت التسجيل")));
                parameters.Add(new ReportParameter("Narration",tr("Current: ","غير متأخر: ")+rows.Sum(r=>r.Current).ToString("N3")+" | 1-30: "+rows.Sum(r=>r.Days30).ToString("N3")+" | 31-60: "+rows.Sum(r=>r.Days60).ToString("N3")+" | 61-90: "+rows.Sum(r=>r.Days90).ToString("N3")+" | 91+: "+rows.Sum(r=>r.Older).ToString("N3")));
                parameters.Add(new ReportParameter("TotalLabel",tr("Total outstanding","إجمالي المستحق")));
                parameters.Add(new ReportParameter("TotalDebit",""));
                parameters.Add(new ReportParameter("TotalCredit",""));
                parameters.Add(new ReportParameter("Closing",rows.Sum(r=>r.Total).ToString("N3")));
                parameters.Add(new ReportParameter("Signatures",tr("Invoice allocations only; excludes unallocated receipts and opening balances. Negative balances require review.","تخصيصات الفواتير فقط؛ لا تشمل الأرصدة الافتتاحية والمقبوضات غير المخصصة. راجع الأرصدة السالبة.")));
                parameters.Add(new ReportParameter("PrintedBy",Actor+" / "+DateTime.Now.ToString("dd-MM-yyyy HH:mm")));
                string[] labels={tr("Customer","العميل"),tr("Current","غير متأخر"),"1-30","31-60","61-90","91+",tr("Total","الإجمالي")};
                for(int i=0;i<labels.Length;i++) parameters.Add(new ReportParameter("Label"+i,labels[i]));
            }
            using(var report=new LocalReport()) {
                report.ReportPath=Server.MapPath("~/Reports/GeneralLedger.rdlc");
                report.DataSources.Add(new ReportDataSource("JournalLines",data)); report.SetParameters(parameters);
                Response.Cache.SetNoStore(); Response.AppendHeader("Content-Disposition","inline; filename=CustomerAgeing.pdf");
                return File(report.Render("PDF"),"application/pdf");
            }
        }
        public sealed class ReceiptCustomerOption
        {
            public int CustomerId { get; set; }
            public int CustomerNo { get; set; }
            public string CustomerName { get; set; }
            public string MobileNo { get; set; }
            public int? AccountId { get; set; }
        }
        public sealed class AdvanceReceiptRow
        {
            public int Id {get;set;} public int AccountId {get;set;}
            public DateTime JournalDate {get;set;} public string VoucherNo {get;set;}
            public string Code {get;set;} public string NameEn {get;set;} public string NameAr {get;set;}
            public decimal OriginalAmount {get;set;} public decimal Allocated {get;set;}
            public decimal Available {get;set;} public decimal FilteredTotal {get;set;}
        }
        [HttpGet]
        public ActionResult AdvanceReceipts(int? companyId,string from=null,string to=null,int? ledgerAccountId=null,int page=1)
        { return Index(companyId,"advancereceipts",from:from,to:to,page:page,ledgerAccountId:ledgerAccountId); }
        [HttpGet]
        public ActionResult PrintAdvanceReceipts(int companyId, string from, string to, int? ledgerAccountId)
        {
            return Index(companyId, "advancereceipts", from: from, to: to, ledgerAccountId: ledgerAccountId, printAdvanceReceipts: true);
        }

        private ActionResult RenderAdvanceReceipts(POSDBMEntities db, AccountingPage model, List<AdvanceReceiptRow> rows)
        {
            var arabic = Convert.ToString(Session["lang"]).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            Func<string, string, string> tr = (en, ar) => arabic ? ar : en;
            var data = new DataTable();
            foreach (var column in new[] { "TxnDate", "VoucherNo", "VoucherType", "Narration", "Debit", "Credit", "Balance" })
                data.Columns.Add(column, typeof(string));
            foreach (var r in rows)
                data.Rows.Add(r.JournalDate.ToString("dd-MM-yyyy"), r.VoucherNo, r.Code, arabic ? r.NameAr : r.NameEn,
                    r.OriginalAmount.ToString("N3"), r.Allocated.ToString("N3"), r.Available.ToString("N3"));
            var labels = new[] { tr("Date", "التاريخ"), tr("Receipt", "السند"), tr("Code", "الرمز"), tr("Customer", "العميل"),
                tr("Original credit", "المبلغ الأصلي"), tr("Allocated", "المخصص"), tr("Available", "المتاح") };
            return RenderReceivablesReport(db, model, data, labels, arabic, "AdvanceReceipts.pdf",
                tr("Advance Receipts / Unallocated Payments (KWD)", "المقبوضات المقدمة / الدفعات غير المخصصة (د.ك)"),
                tr("Receipt dates", "تواريخ السندات"), tr("Receipts: ", "عدد السندات: ") + rows.Count,
                rows.Count == 0 ? tr("No eligible unallocated receipts.", "لا توجد مقبوضات غير مخصصة مؤهلة.")
                    : tr("Available amounts reflect current unallocated credit.", "المبالغ المتاحة تمثل الرصيد الحالي غير المخصص."),
                rows.Sum(r => r.OriginalAmount), rows.Sum(r => r.Allocated), rows.Sum(r => r.Available));
        }
        public sealed class AllocationReceiptRow
        {
            public int Id {get;set;} public string VoucherNo {get;set;}
            public DateTime JournalDate {get;set;} public decimal Available {get;set;}
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult AllocateReceipt(int companyId, int invoiceId, int receiptJournalId, decimal amount, string allocationDate, string requestToken)
        {
            return Change(companyId,"creditinvoices","AR_ALLOCATE",db =>
            {
                Require(POS.Services.ModuleAccess.IsAdministrator(HttpContext) || ReadPermissions(db,companyId).Contains("RV_VIEW"), "Receipt view permission is required.");
                Require(db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_CreditInvoiceBalance',N'V') IS NULL THEN 0 ELSE 1 END").Single()==1,"Install AddNoteAllocationAR7.sql first.");
                Guid token;
                Require(Guid.TryParse(requestToken,out token) && token!=Guid.Empty,"Invalid allocation request.");
                Require(amount>0 && amount<=9999999999999999.999m && decimal.Round(amount,3)==amount,"Enter a positive amount with up to three decimals.");
                var date=ParseDate(allocationDate);
                Require(date.HasValue && date.Value.Date<=DateTime.Today,"Enter a valid allocation date.");
                OpenPeriod(db,companyId,date.Value);
                var invoice=db.Database.SqlQuery<CreditInvoiceRow>(@"SELECT c.InvoiceId,c.AccountId,c.JournalId,c.InvoiceDate,c.DueDate,c.OriginalAmount,
                    (SELECT b.Outstanding FROM dbo.ACC_CreditInvoiceBalance b WHERE b.CompanyId=c.CompanyId AND b.InvoiceId=c.InvoiceId) AS Outstanding,
                    a.Code,a.NameEn,a.NameAr,h.Store_No AS StoreCode,CONVERT(int,ISNULL(h.Ds_PosNo,0)) AS PosNo,CONVERT(int,ISNULL(h.Ds_InvoiceNo,0)) AS InvoiceNo,j.VoucherNo,CAST(0 AS bit) AS IsReversed
                    FROM dbo.ACC_CreditInvoice c JOIN dbo.ACC_Journal j ON j.CompanyId=c.CompanyId AND j.Id=c.JournalId
                    JOIN dbo.ACC_Account a ON a.CompanyId=c.CompanyId AND a.Id=c.AccountId JOIN dbo.POS_DayMast h ON h.id=c.InvoiceId
                    WHERE c.CompanyId=@company AND c.InvoiceId=@invoice AND j.IsPosted=1
                    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)",Param("@company",companyId),Param("@invoice",invoiceId)).SingleOrDefault();
                Require(invoice!=null,"Select an active posted credit invoice.");
                Require(date.Value.Date>=invoice.InvoiceDate.Date && amount<=invoice.Outstanding,"Allocation exceeds invoice outstanding or predates invoice.");
                var receipt=db.Database.SqlQuery<AllocationReceiptRow>(@"SELECT j.Id,j.VoucherNo,j.JournalDate,l.Credit-ISNULL((SELECT CONVERT(decimal(19,3),SUM(x.Amount)) FROM dbo.ACC_ActiveReceiptAllocation x WHERE x.CompanyId=j.CompanyId AND x.ReceiptJournalId=j.Id),0) AS Available
                    FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                    WHERE j.CompanyId=@company AND j.Id=@receipt AND l.AccountId=@account AND l.Credit>0 AND j.IsPosted=1 AND j.VoucherType='Receipt' AND j.ReversesId IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
                    AND (SELECT COUNT(*) FROM dbo.ACC_JournalLine z WHERE z.CompanyId=j.CompanyId AND z.JournalId=j.Id AND z.Credit>0)=1",Param("@company",companyId),Param("@receipt",receiptJournalId),Param("@account",invoice.AccountId)).SingleOrDefault();
                Require(receipt!=null && date.Value.Date>=receipt.JournalDate.Date && amount<=receipt.Available,"Receipt must be posted, unreversed, for the same customer and have enough unallocated credit.");
                db.Database.ExecuteSqlCommand(@"INSERT dbo.ACC_ReceiptAllocation(CompanyId,InvoiceId,ReceiptJournalId,Amount,AllocationDate,RequestToken,CreatedBy) VALUES(@company,@invoice,@receipt,@amount,@date,@token,@actor)",Param("@company",companyId),Param("@invoice",invoiceId),Param("@receipt",receiptJournalId),Param("@amount",amount),Param("@date",date.Value.Date),Param("@token",token),Param("@actor",Text(Actor,128)));
                Audit(db,companyId,"Journal",receiptJournalId,"Receipt allocated","Invoice ID: "+invoiceId+"; Amount: "+amount.ToString("0.000",CultureInfo.InvariantCulture));
                return new {companyId,section="creditinvoices",ledgerAccountId=invoice.AccountId,from=invoice.InvoiceDate.ToString("dd-MM-yyyy"),to=DateTime.Today.ToString("dd-MM-yyyy")};
            });
        }
        public sealed class AllocationNoteRow
        {
            public int Id {get;set;} public string VoucherNo {get;set;} public string VoucherType {get;set;}
            public DateTime JournalDate {get;set;} public decimal Available {get;set;}
        }
        private static List<AllocationNoteRow> ReadAllocationNotes(POSDBMEntities db,int companyId,int accountId,bool debit,bool credit,int? noteId)
        {
            return db.Database.SqlQuery<AllocationNoteRow>(@"SELECT TOP (200) j.Id,j.VoucherNo,j.VoucherType,j.JournalDate,
                CASE WHEN j.VoucherType='DebitNote' THEN l.Debit ELSE l.Credit END-ISNULL(x.Allocated,0) Available
                FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id AND l.LineNumber=1
                JOIN dbo.ACC_CustomerLedger c ON c.CompanyId=l.CompanyId AND c.AccountId=l.AccountId
                OUTER APPLY(SELECT CONVERT(decimal(28,3),SUM(a.Amount)) Allocated FROM dbo.ACC_ActiveNoteAllocation a WHERE a.CompanyId=j.CompanyId AND a.NoteJournalId=j.Id) x
                WHERE j.CompanyId=@company AND l.AccountId=@account AND j.IsPosted=1 AND j.ReversesId IS NULL
                AND (@note IS NULL OR j.Id=@note)
                AND ((@debit=1 AND j.VoucherType='DebitNote' AND l.Debit>0 AND l.Credit=0) OR (@credit=1 AND j.VoucherType='CreditNote' AND l.Credit>0 AND l.Debit=0))
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_JournalLine z JOIN dbo.ACC_CustomerLedger q ON q.CompanyId=z.CompanyId AND q.AccountId=z.AccountId WHERE z.CompanyId=j.CompanyId AND z.JournalId=j.Id AND z.LineNumber<>1 AND (q.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=q.CompanyId AND ci.AccountId=q.AccountId)))
                AND CASE WHEN j.VoucherType='DebitNote' THEN l.Debit ELSE l.Credit END>ISNULL(x.Allocated,0)
                ORDER BY j.JournalDate,j.Id",Param("@company",companyId),Param("@account",accountId),Param("@debit",debit),Param("@credit",credit),new SqlParameter("@note",SqlDbType.Int){Value=noteId.HasValue?(object)noteId.Value:DBNull.Value}).ToList();
        }
        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult AllocateNote(int companyId,int invoiceId,int noteJournalId,decimal amount,string allocationDate,string requestToken)
        {
            return Change(companyId,"creditinvoices","AR_NOTE_ALLOCATE",db=>{
                Require(db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID('dbo.ACC_CreditInvoiceBalance','V') IS NULL THEN 0 ELSE 1 END").Single()==1,"Install AddNoteAllocationAR7.sql first.");
                Guid token;
                Require(Guid.TryParse(requestToken,out token)&&token!=Guid.Empty,"Invalid allocation request.");
                Require(amount>0 && amount<=9999999999999999.999m && decimal.Round(amount,3)==amount,"Enter a positive amount with up to three decimals.");
                var date=ParseDate(allocationDate);
                Require(date.HasValue && date.Value.Date<=DateTime.Today,"Enter a valid allocation date.");
                OpenPeriod(db,companyId,date.Value);
                var invoice=db.Database.SqlQuery<CreditInvoiceRow>(@"SELECT c.InvoiceId,c.AccountId,c.JournalId,c.InvoiceDate,c.DueDate,c.OriginalAmount,b.Outstanding,a.Code,a.NameEn,a.NameAr,h.Store_No StoreCode,ISNULL(h.Ds_PosNo,0) PosNo,ISNULL(h.Ds_InvoiceNo,0) InvoiceNo,j.VoucherNo,CAST(0 AS bit) IsReversed
                    FROM dbo.ACC_CreditInvoice c JOIN dbo.ACC_CreditInvoiceBalance b ON b.CompanyId=c.CompanyId AND b.InvoiceId=c.InvoiceId
                    JOIN dbo.ACC_Journal j ON j.CompanyId=c.CompanyId AND j.Id=c.JournalId JOIN dbo.ACC_Account a ON a.CompanyId=c.CompanyId AND a.Id=c.AccountId JOIN dbo.POS_DayMast h ON h.id=c.InvoiceId
                    WHERE c.CompanyId=@company AND c.InvoiceId=@invoice AND j.IsPosted=1 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1)",Param("@company",companyId),Param("@invoice",invoiceId)).SingleOrDefault();
                Require(invoice!=null && date.Value.Date>=invoice.InvoiceDate.Date,"Select a posted invoice and valid date.");
                var admin=POS.Services.ModuleAccess.IsAdministrator(HttpContext);
                var grants=ReadPermissions(db,companyId);
                var note=ReadAllocationNotes(db,companyId,invoice.AccountId,admin||grants.Contains("DN_VIEW"),admin||grants.Contains("CN_VIEW"),noteJournalId).SingleOrDefault();
                Require(note!=null && date.Value.Date>=note.JournalDate.Date && amount<=note.Available,"Note is not eligible or amount exceeds available balance.");
                Require(note.VoucherType!="CreditNote" || amount<=invoice.Outstanding,"Credit note allocation exceeds invoice outstanding.");
                db.Database.ExecuteSqlCommand(@"INSERT dbo.ACC_NoteAllocation(CompanyId,InvoiceId,NoteJournalId,Amount,AllocationDate,RequestToken,CreatedBy) VALUES(@company,@invoice,@note,@amount,@date,@token,@actor)",Param("@company",companyId),Param("@invoice",invoiceId),Param("@note",noteJournalId),Param("@amount",amount),DateParam("@date",date.Value),Param("@token",token),Param("@actor",Text(Actor,128)));
                Audit(db,companyId,"Journal",noteJournalId,"Note allocated","Invoice ID: "+invoiceId+"; Amount: "+amount.ToString("0.000",CultureInfo.InvariantCulture));
                return new {companyId,section="creditinvoices",ledgerAccountId=invoice.AccountId,from=invoice.InvoiceDate.ToString("dd-MM-yyyy"),to=DateTime.Today.ToString("dd-MM-yyyy")};
            });
        }
        private static void ValidateNoteAllocationReversal(POSDBMEntities db,int companyId,int journalId,DateTime date,bool debit)
        {
            if(db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID('dbo.ACC_NoteAllocation','U') IS NULL THEN 0 ELSE 1 END").Single()==0) return;
            Require(!db.Database.SqlQuery<int>("SELECT TOP (1) 1 FROM dbo.ACC_NoteAllocation WHERE CompanyId=@company AND NoteJournalId=@id AND AllocationDate>@date",Param("@company",companyId),Param("@id",journalId),DateParam("@date",date)).Any(),"Reversal date cannot precede note allocation.");
            if(debit) Require(!db.Database.SqlQuery<int>(@"SELECT TOP (1) 1 FROM dbo.ACC_ActiveNoteAllocation a JOIN dbo.ACC_CreditInvoiceBalance b ON b.CompanyId=a.CompanyId AND b.InvoiceId=a.InvoiceId WHERE a.CompanyId=@company AND a.NoteJournalId=@id GROUP BY a.InvoiceId,b.Outstanding HAVING SUM(a.Amount)>b.Outstanding",Param("@company",companyId),Param("@id",journalId)).Any(),"Reverse dependent receipt or credit note settlements before reversing this debit note.");
        }
        public sealed class CustomerOpeningRow
        {
            public int JournalId { get; set; }
            public int AccountId { get; set; }
            public string Code { get; set; }
            public string NameEn { get; set; }
            public string NameAr { get; set; }
            public string VoucherNo { get; set; }
            public DateTime JournalDate { get; set; }
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
            public bool IsPosted { get; set; }
            public bool IsReversed { get; set; }
        }

        // Initial migration only: no existing journal activity (including drafts) on the customer ledger.
        private const string OpeningCustomerPredicate = @"a.AccountType='Asset' AND a.IsActive=1 AND a.IsGroup=0
            AND a.CashBankType='None' AND a.IsControl=0
            AND EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id AND m.CustomerId IS NOT NULL)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_JournalLine l WHERE l.CompanyId=a.CompanyId AND l.AccountId=a.Id)";
        private const string OpeningOffsetPredicate = @"a.AccountType='Equity' AND a.IsActive=1 AND a.IsGroup=0
            AND a.CashBankType='None' AND a.IsControl=0
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id)
            AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id)";

        private static List<LedgerAccount> ReadOpeningAccounts(POSDBMEntities db,int companyId,bool customer)
        {
            return db.Database.SqlQuery<LedgerAccount>(@"SELECT a.Id,a.Code,a.NameEn,a.NameAr,a.AccountType,a.ParentId,a.IsGroup,a.IsActive,
                CAST(0 AS decimal(19,3)) AS Opening,CAST(0 AS decimal(19,3)) AS Debit,CAST(0 AS decimal(19,3)) AS Credit
                FROM dbo.ACC_Account a WHERE a.CompanyId=@company AND " + (customer ? OpeningCustomerPredicate : OpeningOffsetPredicate)
                + " ORDER BY a.Code,a.Id",Param("@company",companyId)).ToList();
        }
        private static List<CustomerOpeningRow> ReadCustomerOpenings(POSDBMEntities db,int companyId,int page)
        {
            return db.Database.SqlQuery<CustomerOpeningRow>(@"SELECT j.Id AS JournalId,a.Id AS AccountId,a.Code,a.NameEn,a.NameAr,
                COALESCE(j.VoucherNo,'#'+CONVERT(varchar(20),j.Id)) AS VoucherNo,j.JournalDate,l.Debit,l.Credit,j.IsPosted,
                CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ACC_Journal r WHERE r.CompanyId=j.CompanyId AND r.ReversesId=j.Id AND r.IsPosted=1) THEN 1 ELSE 0 END AS bit) AS IsReversed
                FROM dbo.ACC_Journal j JOIN dbo.ACC_JournalLine l ON l.CompanyId=j.CompanyId AND l.JournalId=j.Id
                JOIN dbo.ACC_CustomerLedger m ON m.CompanyId=l.CompanyId AND m.AccountId=l.AccountId
                JOIN dbo.ACC_Account a ON a.CompanyId=m.CompanyId AND a.Id=m.AccountId
                WHERE j.CompanyId=@company AND j.VoucherType='Opening' AND (m.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=m.CompanyId AND ci.AccountId=m.AccountId))
                ORDER BY j.Id DESC,l.LineNumber OFFSET @offset ROWS FETCH NEXT 26 ROWS ONLY",
                Param("@company",companyId),Param("@offset",(page-1)*25)).ToList();
        }
        [HttpGet]
        public ActionResult CustomerOpeningBalance(int? companyId,int page=1)
        { return Index(companyId,"customeropening",page:page); }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostCustomerOpening(int companyId,int accountId,int offsetAccountId,string openingDate,string balanceSide,string amount,string narration,bool printAfterSave=false)
        {
            return Change(companyId,"customeropening","AR_OPEN_POST",db=>{
                var date=ParseDate(openingDate);
                decimal value;
                Require(date.HasValue && date.Value.Date<=DateTime.Today,"Enter a valid opening date on or before today.");
                Require(decimal.TryParse(amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) && value>0 && value<=9999999999999999.999m && decimal.Round(value,3)==value,"Enter a positive opening amount with up to three decimals.");
                Require(balanceSide=="Debit" || balanceSide=="Credit","Select Debit or Credit balance.");
                Require(accountId!=offsetAccountId && db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Account a WITH (UPDLOCK,HOLDLOCK) WHERE a.CompanyId=@company AND a.Id=@account AND " + OpeningCustomerPredicate,
                    Param("@company",companyId),Param("@account",accountId)).Single()==1,"Select a registered active customer with no existing accounting activity.");
                Require(db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.ACC_Account a WITH (UPDLOCK,HOLDLOCK) WHERE a.CompanyId=@company AND a.Id=@account AND " + OpeningOffsetPredicate,
                    Param("@company",companyId),Param("@account",offsetAccountId)).Single()==1,"Select a valid opening balance equity ledger.");
                var period=OpenPeriod(db,companyId,date.Value);
                var lines=new List<AccountingJournalLine>{
                    new AccountingJournalLine{AccountId=accountId,Debit=balanceSide=="Debit"?value:0,Credit=balanceSide=="Credit"?value:0},
                    new AccountingJournalLine{AccountId=offsetAccountId,Debit=balanceSide=="Credit"?value:0,Credit=balanceSide=="Debit"?value:0}
                };
                Require(lines.All(ValidLine),"Enter valid opening balance lines.");
                var id=InsertJournal(db,companyId,period,date.Value,"Opening",Text(narration,500),null);
                WriteJournalLines(db,companyId,id,lines);
                MarkPosted(db,companyId,id,false);
                Audit(db,companyId,"Journal",id,"Opening posted","Customer ledger: "+accountId+"; Offset: "+offsetAccountId+"; "+balanceSide+" "+value.ToString("0.000",CultureInfo.InvariantCulture));
                return new {companyId,section="customeropening",journalId=id};
            },printAfterSave);
        }

        private ActionResult PrintLedgerBook(int companyId, int ledgerAccountId, string from, string to, string section)
        {
            var prefix=section=="cashbook"?"CB":section=="bankbook"?"BB":section=="customerstatement"?"AR_STMT":"GL";
            var reportName=section=="cashbook"?"CashBook":section=="bankbook"?"BankBook":section=="customerstatement"?"CustomerStatement":"GeneralLedger";
            if (!POS.Services.ModuleAccess.Has(HttpContext,POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if (Store.Length==0) return HttpNotFound();
            var start=ParseDate(from); var end=ParseDate(to);
            if (!start.HasValue || !end.HasValue || start.Value>end.Value) return new HttpStatusCodeResult(400);
            var arabic=Convert.ToString(Session["lang"]).StartsWith("ar",StringComparison.OrdinalIgnoreCase);
            Func<string,string,string> tr=(en,ar)=>arabic?ar:en;
            var data=new DataTable();
            foreach(var column in new[]{"TxnDate","VoucherNo","VoucherType","Narration","Debit","Credit","Balance"}) data.Columns.Add(column,typeof(string));
            var parameters=new List<ReportParameter>();
            using(var db=new POSDBMEntities())
            {
                var company=FindCompany(db);
                if(company==null || company.Id!=companyId) return HttpNotFound();
                if(!POS.Services.ModuleAccess.IsAdministrator(HttpContext)) {
                    var grants=ReadPermissions(db,companyId);
                    if(!grants.Contains(prefix+"_VIEW") || !grants.Contains(prefix+"_PRINT")) return new HttpStatusCodeResult(403);
                }
                var account=ReadLedgerAccounts(db,companyId,BookAccountType(section)).SingleOrDefault(a=>a.Id==ledgerAccountId);
                if(account==null) return HttpNotFound();
                var ledger=ReadGeneralLedger(db,companyId,ledgerAccountId,start.Value,end.Value);
                if(ledger.TooLarge) return new HttpStatusCodeResult(400,"Select a shorter date range (maximum 10,000 entries).");
                foreach(var line in ledger.Lines) data.Rows.Add(line.JournalDate.ToString("dd-MM-yyyy"),line.VoucherNo,GeneralLedgerType(line.VoucherType,arabic),line.Narration,line.Debit.ToString("N3"),line.Credit.ToString("N3"),GeneralLedgerBalance(line.Balance));
                var profile=ReadCompanyProfile(db);
                parameters.Add(new ReportParameter("Company",(arabic?company.NameAr:company.NameEn)??""));
                parameters.Add(new ReportParameter("CompanyAddress",profile==null?"":((arabic?profile.AddressAr:profile.AddressEn)??"")));
                parameters.Add(new ReportParameter("CompanyPhone",profile==null?"":(profile.Phone??"")));
                parameters.Add(new ReportParameter("Title",section=="cashbook"?tr("Cash Book (KWD)","دفتر الصندوق (د.ك)"):section=="bankbook"?tr("Bank Book (KWD)","دفتر البنك (د.ك)"):section=="customerstatement"?tr("Customer Statement (KWD)","كشف حساب العميل (د.ك)"):tr("General Ledger (KWD)","دفتر الأستاذ العام (د.ك)")));
                parameters.Add(new ReportParameter("Voucher",account.Code+" - "+(arabic?account.NameAr:account.NameEn)));
                parameters.Add(new ReportParameter("Date",start.Value.ToString("dd-MM-yyyy")+" - "+end.Value.ToString("dd-MM-yyyy")));
                parameters.Add(new ReportParameter("Status",tr("Posted transactions only","القيود المرحلة فقط")));
                parameters.Add(new ReportParameter("Narration",tr("Opening balance: ","الرصيد الافتتاحي: ")+GeneralLedgerBalance(ledger.Opening)));
                parameters.Add(new ReportParameter("TotalLabel",tr("Total / Closing","الإجمالي / الختامي")));
                parameters.Add(new ReportParameter("TotalDebit",ledger.Debit.ToString("N3")));
                parameters.Add(new ReportParameter("TotalCredit",ledger.Credit.ToString("N3")));
                parameters.Add(new ReportParameter("Closing",GeneralLedgerBalance(ledger.Closing)));
                parameters.Add(new ReportParameter("Signatures",tr("Closing balance: ","الرصيد الختامي: ")+GeneralLedgerBalance(ledger.Closing)));
                parameters.Add(new ReportParameter("PrintedBy",Actor+" / "+DateTime.Now.ToString("dd-MM-yyyy HH:mm")));
                string[] labels={tr("Date","التاريخ"),tr("Voucher No.","رقم السند"),tr("Type","النوع"),tr("Narration","البيان"),(section=="ledger"||section=="customerstatement")?tr("Debit","مدين"):tr("Inflow","وارد"),(section=="ledger"||section=="customerstatement")?tr("Credit","دائن"):tr("Outflow","صادر"),tr("Balance","الرصيد")};
                for(int i=0;i<labels.Length;i++) parameters.Add(new ReportParameter("Label"+i,labels[i]));
            }
            using(var report=new LocalReport()) {
                report.ReportPath=Server.MapPath("~/Reports/GeneralLedger.rdlc");
                report.DataSources.Add(new ReportDataSource("JournalLines",data)); report.SetParameters(parameters);
                Response.Cache.SetNoStore();
                Response.AppendHeader("Content-Disposition","inline; filename="+reportName+"-"+ledgerAccountId+".pdf");
                return File(report.Render("PDF"),"application/pdf");
            }
        }

        public sealed class JournalPrintLine
        {
            public string Account { get; set; }
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
        }

        private static void LoadSection(POSDBMEntities db, AccountingPage model, int? journalId)
        {
            var companyId = model.Company.Id;
            switch (model.Section)
            {
                case "salesposting":
                    model.SalesPostingEnabled = db.Database.SqlQuery<bool>(
                        "SELECT IsEnabled FROM dbo.ACC_SalesPostingSetup WHERE CompanyId=@company", Param("@company", companyId)).SingleOrDefault();
                    model.PostingAccounts = db.Database.SqlQuery<PostingAccountMapping>(
                        "SELECT PostingRole,AccountId FROM dbo.ACC_SalesPostingAccount WHERE CompanyId=@company",
                        Param("@company", companyId)).ToList().ToDictionary(x => x.PostingRole, x => x.AccountId);
                    model.ChartAccounts = ReadPostingChart(db, companyId);
                    break;
                case "inventoryposting":
                    var hasInventorySetup = db.Database.SqlQuery<int>(
                        "SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_InventoryPostingAccount',N'U') IS NULL THEN 0 ELSE 1 END").Single() == 1;
                    model.InventoryPostingSchemaInstalled = hasInventorySetup;
                    if (hasInventorySetup)
                        model.PostingAccounts = db.Database.SqlQuery<PostingAccountMapping>(
                            "SELECT PostingRole,AccountId FROM dbo.ACC_InventoryPostingAccount WHERE CompanyId=@company",
                            Param("@company", companyId)).ToList().ToDictionary(x => x.PostingRole, x => x.AccountId);
                    model.ChartAccounts = ReadPostingChart(db, companyId);
                    break;
                case "settings":
                    model.Settings = db.Database.SqlQuery<AccountingSettings>(
                        "SELECT LegalForm, RegistrationNo, TaxIdentifier, ReportingBasis, ReportingLanguage FROM dbo.ACC_CompanySettings WHERE CompanyId=@company", Param("@company", companyId)).SingleOrDefault() ?? new AccountingSettings();
                    break;
                case "permissions":
                    model.RolePermissions = db.Database.SqlQuery<AccountingRolePermission>(
                        "SELECT Id AS RoleId,Name FROM dbo.POS_UserRoles WHERE (Permissions & 64)=64 ORDER BY Name").ToList();
                    var selectedRole = model.RolePermissions.FirstOrDefault(r => r.RoleId == model.SelectedRoleId) ?? model.RolePermissions.FirstOrDefault();
                    model.SelectedRoleId = selectedRole == null ? (int?)null : selectedRole.RoleId;
                    model.PermissionDefinitions = ReadPermissionDefinitions(db);
                    if (selectedRole != null) model.SelectedRoleGrants = ReadRoleGrants(db, companyId, selectedRole.RoleId);
                    break;
                case "setup":
                    model.FinancialYears = db.Database.SqlQuery<AccountingFinancialYear>(
                        "SELECT Id, NameEn, NameAr, StartDate, EndDate FROM dbo.ACC_FinancialYear WHERE CompanyId=@company ORDER BY StartDate DESC", Param("@company", companyId)).ToList();
                    model.Periods = db.Database.SqlQuery<AccountingPeriod>(
                        "SELECT Id, Name, StartDate, EndDate, IsLocked, FinancialYearId FROM dbo.ACC_Period WHERE CompanyId=@company ORDER BY StartDate DESC",
                        Param("@company", companyId)).ToList();
                    break;
                case "createaccount":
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
                case "creditnotes":
                case "debitnotes":
                case "contras":
                case "payments":
                case "receipts":
                case "journals":
                    var receipt = model.Section == "receipts";
                    var payment = model.Section == "payments";
                    var contra = model.Section == "contras";
                    var debitNote = model.Section == "debitnotes";
                    var creditNote = model.Section == "creditnotes";
                    var typeFilter = creditNote ? CreditNotePredicate : debitNote ? DebitNotePredicate : contra ? ContraPredicate : payment ? PaymentPredicate : receipt ? ReceiptPredicate : "NOT " + ReceiptPredicate + " AND NOT " + PaymentPredicate + " AND NOT " + ContraPredicate + " AND NOT " + DebitNotePredicate + " AND NOT " + CreditNotePredicate;
                    model.Accounts = journalId.HasValue ? new List<LedgerAccount>() : (model.Can(creditNote ? "CN_ADD" : debitNote ? "DN_ADD" : contra ? "CV_ADD" : payment ? "PV_ADD" : receipt ? "RV_ADD" : "JV_ADD") ? ReadAccounts(db, companyId) : new List<LedgerAccount>());
                    model.Journals = db.Database.SqlQuery<AccountingJournal>(
                        @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                          WHERE CompanyId=@company AND " + typeFilter + @" AND (@voucherFilter='' OR VoucherType=@voucherFilter)
                          AND (@search='' OR VoucherNo LIKE @prefix ESCAPE '~' OR Id=TRY_CONVERT(int,@search)" +
                          ((receipt || payment || contra) && model.VoucherSearch.Length > 0 && HasJournalManualReference(db)
                              ? " OR JournalManualReference LIKE @prefix ESCAPE '~'" : "") + @")
                          ORDER BY Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",
                        Param("@company", companyId), Param("@search", model.VoucherSearch), Param("@voucherFilter", model.VoucherFilter),
                        Param("@prefix", model.VoucherSearch.Replace("~", "~~").Replace("%", "~%").Replace("_", "~_").Replace("[", "~[")+"%"),
                        Param("@offset", (model.Page - 1) * PageSize), Param("@size", PageSize + 1)).ToList();
                    if (journalId.HasValue)
                    {
                        model.Journal = db.Database.SqlQuery<AccountingJournal>(
                            "SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id AND " + typeFilter,
                            Param("@company", companyId), Param("@id", journalId.Value)).SingleOrDefault();
                        if (model.Journal != null)
                        {
                            model.Lines = db.Database.SqlQuery<AccountingJournalLine>(
                                "SELECT AccountId, Debit, Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",
                                Param("@company", companyId), Param("@id", journalId.Value)).ToList();
                            model.Accounts = model.EditJournal ? ReadAccounts(db, companyId) : db.Database.SqlQuery<LedgerAccount>(@"SELECT a.Id,a.Code,a.NameEn,a.NameAr,a.AccountType,a.ParentId,a.IsGroup,a.IsActive,
                                CAST(0 AS decimal) AS Opening,CAST(0 AS decimal) AS Debit,CAST(0 AS decimal) AS Credit FROM dbo.ACC_Account a
                                WHERE a.CompanyId=@company AND EXISTS(SELECT 1 FROM dbo.ACC_JournalLine l WHERE l.CompanyId=a.CompanyId AND l.AccountId=a.Id AND l.JournalId=@id)",Param("@company",companyId),Param("@id",journalId.Value)).ToList();
                        }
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

        private static List<ChartAccount> ReadPostingChart(POSDBMEntities db,int companyId)
        {
            var customers=new HashSet<int>(db.Database.SqlQuery<int>("SELECT AccountId FROM dbo.ACC_CustomerLedger WHERE CompanyId=@company AND CustomerId IS NOT NULL",Param("@company",companyId)).ToList());
            return ReadChart(db,companyId).Where(a=>!customers.Contains(a.Id)).ToList();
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
                  FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 ORDER BY Code", Param("@company", companyId)).ToList();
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
            var start = ParseDate(startDate);
            var end = ParseDate(endDate);
            return Change(companyId, "setup", "FY_ADD", db =>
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
            var start = ParseDate(startDate); var end = ParseDate(endDate);
            return Change(companyId, "setup", "FY_EDIT", db =>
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
            return Change(companyId, "setup", "PERIOD_ADD", db =>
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
            return Change(companyId, "setup", "PERIOD_GENERATE", db =>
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
            return Change(companyId, "setup", "PERIOD_LOCK", db =>
            {
                var changed = db.Database.ExecuteSqlCommand(
                    "UPDATE dbo.ACC_Period SET IsLocked=@locked WHERE CompanyId=@company AND Id=@id AND IsLocked<>@locked",
                    Param("@locked", locked), Param("@company", companyId), Param("@id", periodId));
                if (changed == 1) Audit(db, companyId, "Period", periodId, locked ? "Locked" : "Reopened");
                return null;
            });
        }

        public static string SuggestAccountCode(string accountType, string parentCode, IEnumerable<string> existingCodes)
        {
            int typeIndex = Array.IndexOf(AccountTypes.ToArray(), accountType);
            if (typeIndex < 0) return null;

            bool root = string.IsNullOrEmpty(parentCode);
            string prefix = root ? (typeIndex + 1).ToString(CultureInfo.InvariantCulture) : parentCode;
            int digits = root ? 2 : 3;
            if (prefix.Length + digits > 30) return null;

            int last = 0;
            foreach (string existing in existingCodes)
            {
                if (existing == null || existing.Length != prefix.Length + digits ||
                    !existing.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                int serial;
                if (int.TryParse(existing.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out serial))
                    last = Math.Max(last, serial);
            }

            return last >= (digits == 2 ? 99 : 999) ? null :
                prefix + (last + 1).ToString(digits == 2 ? "D2" : "D3", CultureInfo.InvariantCulture);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateAccount(int companyId, string code, string nameEn, string nameAr, string accountType, int? parentId, bool isGroup = false, string normalBalance = null, bool isControl = false, string cashBankType = null, string taxTreatment = null)
        {
            return Change(companyId, "createaccount", "COA_ADD", db =>
            {
                Require(AccountTypes.Contains(accountType), "Select a valid account type.");
                ValidateAccountAttributes(accountType, isGroup, normalBalance, isControl, cashBankType);
                Require(isGroup || parentId.HasValue, "Select a parent group for a posting account.");
                string parentCode = null;
                if (parentId.HasValue)
                {
                    parentCode = db.Database.SqlQuery<string>(
                        "SELECT Code FROM dbo.ACC_Account WHERE CompanyId=@company AND Id=@parent AND IsGroup=1 AND IsActive=1 AND AccountType=@type",
                        Param("@company", companyId), Param("@parent", parentId), Param("@type", accountType)).SingleOrDefault();
                    Require(parentCode != null, "Select an active parent group of the same account type.");
                }

                string accountCode = string.IsNullOrWhiteSpace(code)
                    ? SuggestAccountCode(accountType, parentCode, db.Database.SqlQuery<string>(
                        "SELECT Code FROM dbo.ACC_Account WHERE CompanyId=@company", Param("@company", companyId)).ToList())
                    : Text(code, 30);
                Require(accountCode != null, "No automatic code is available. Enter a unique account code.");
                var id = db.Database.SqlQuery<int>(
                    @"INSERT dbo.ACC_Account(CompanyId,Code,NameEn,NameAr,AccountType,ParentId,IsGroup,NormalBalance,IsControl,CashBankType,TaxTreatment)
                      OUTPUT INSERTED.Id VALUES(@company,@code,@en,@ar,@type,@parent,@group,@balance,@control,@cash,@tax)",
                    Param("@company", companyId), Param("@code", accountCode), Param("@en", Text(nameEn, 150)),
                    Param("@ar", Text(nameAr, 150)), Param("@type", accountType), Param("@parent", parentId), Param("@group", isGroup),
                    Param("@balance", normalBalance), Param("@control", isControl), Param("@cash", cashBankType), Param("@tax", Text(taxTreatment, 80, false))).Single();
                Audit(db, companyId, "Account", id, "Created", accountCode);
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CreateStarterChart(int companyId)
        {
            return Change(companyId, "chart", "COA_STARTER", db =>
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
            return Change(companyId, "chart", "COA_EDIT", db =>
            {
                var old = ReadChart(db, companyId).SingleOrDefault(a => a.Id == accountId);
                Require(old != null, "Account not found.");
                ValidateAccountAttributes(old.AccountType, old.IsGroup, normalBalance, isControl, cashBankType);
                var en = Text(nameEn, 150); var ar = Text(nameAr, 150); var tax = Text(taxTreatment, 80, false);
                if(db.Database.SqlQuery<int>("SELECT AccountId FROM dbo.ACC_CustomerLedger WHERE CompanyId=@company AND AccountId=@id AND CustomerId IS NOT NULL",Param("@company",companyId),Param("@id",accountId)).Any())
                    Require(en==old.NameEn && ar==old.NameAr && normalBalance=="Debit" && !isControl && cashBankType=="None","Use Customer Master to change a customer name. A customer ledger must remain an individual debit receivable ledger.");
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
            return Change(companyId, "chart", "COA_STATUS", db =>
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
            return Change(companyId, "currency", "CURRENCY_MANAGE", db =>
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
            return Change(companyId,"currency","RATE_ADD", db =>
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
            return Change(companyId,"costcentre","CENTRE_MANAGE", db =>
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
        public ActionResult SaveJournal(int companyId, string journalDate, string voucherType, string narration, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            voucherType = "Journal";
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "journals", "JV_ADD", db =>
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
                SaveJournalManualReference(db, companyId, id, manualReference);
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created");
                return new { companyId, section = "journals", journalId = id };
            }, printAfterSave);
        }

        private static bool HasJournalManualReference(POSDBMEntities db)
        {
            return db.Database.SqlQuery<int>(
                "SELECT CASE WHEN COL_LENGTH(N'dbo.ACC_Journal', N'JournalManualReference') IS NULL THEN 0 ELSE 1 END").Single() == 1;
        }

        private static string ReadJournalManualReference(POSDBMEntities db, int companyId, int journalId)
        {
            if (!HasJournalManualReference(db)) return null;

            return db.Database.SqlQuery<string>(
                "SELECT JournalManualReference FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
        }

        private static void SaveJournalManualReference(POSDBMEntities db, int companyId, int journalId, string reference)
        {
            reference = Text(reference, 100, false);
            if (!HasJournalManualReference(db))
            {
                Require(reference == null, "Apply AddJournalManualReference.sql to the connected database before saving a voucher with a manual reference.");
                return;
            }

            if (reference != null)
            {
                var duplicate = db.Database.SqlQuery<int>(@"
SELECT TOP (1) other.Id
FROM dbo.ACC_Journal currentJournal
JOIN dbo.ACC_Period currentPeriod ON currentPeriod.CompanyId=currentJournal.CompanyId AND currentPeriod.Id=currentJournal.PeriodId
JOIN dbo.ACC_Journal other ON other.CompanyId=currentJournal.CompanyId AND other.Id<>currentJournal.Id
JOIN dbo.ACC_Period otherPeriod ON otherPeriod.CompanyId=other.CompanyId AND otherPeriod.Id=other.PeriodId
WHERE currentJournal.CompanyId=@company AND currentJournal.Id=@id
AND other.VoucherType=currentJournal.VoucherType AND other.JournalManualReference=@reference
AND (otherPeriod.FinancialYearId=currentPeriod.FinancialYearId
     OR (currentPeriod.FinancialYearId IS NULL AND otherPeriod.FinancialYearId IS NULL
         AND YEAR(other.JournalDate)=YEAR(currentJournal.JournalDate)));",
                    Param("@company", companyId), Param("@id", journalId), Param("@reference", reference)).Any();
                Require(!duplicate, "This manual voucher number already exists in the financial year.");
            }
            db.Database.ExecuteSqlCommand(
                "UPDATE dbo.ACC_Journal SET JournalManualReference=@reference WHERE CompanyId=@company AND Id=@id",
                Param("@reference", reference), Param("@company", companyId), Param("@id", journalId));
        }

        private static void WriteJournalLines(POSDBMEntities db, int companyId, int id, List<AccountingJournalLine> used)
        {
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
        }

        private static string DraftVersion(AccountingJournal journal, IEnumerable<AccountingJournalLine> lines, string reference = null)
        {
            using (var stream = new System.IO.MemoryStream())
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(journal.Id);
                writer.Write(journal.Narration ?? "");
                if (reference != null) writer.Write(reference);
                foreach (var line in lines)
                {
                    writer.Write(line.AccountId);
                    writer.Write(line.Debit.ToString("0.000", CultureInfo.InvariantCulture));
                    writer.Write(line.Credit.ToString("0.000", CultureInfo.InvariantCulture));
                }
                writer.Flush();
                return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditJournalDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            return Change(companyId, "journals", "JV_EDIT", db =>
            {
                Require(!IsReceipt(db,companyId,journalId) && !IsPayment(db,companyId,journalId) && !IsContra(db,companyId,journalId) && !IsDebitNote(db,companyId,journalId) && !IsCreditNote(db,companyId,journalId), "Use the dedicated voucher page.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadJournalManualReference(db, companyId, journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)));
                Require(changed == 1,"The draft must be in an open period.");
                SaveJournalManualReference(db, companyId, journalId, manualReference);
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture));
                return new { companyId, section="journals", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostJournal(int companyId, int journalId)
        {
            return Change(companyId, "journals", "JV_POST", db =>
            {
                Require(!IsReceipt(db,companyId,journalId) && !IsPayment(db,companyId,journalId) && !IsContra(db,companyId,journalId) && !IsDebitNote(db,companyId,journalId) && !IsCreditNote(db,companyId,journalId), "Use the dedicated voucher page.");
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "journals", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseJournal(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "journals", "JV_REVERSE", db =>
            {
                Require(!IsReceipt(db,companyId,journalId) && !IsPayment(db,companyId,journalId) && !IsContra(db,companyId,journalId) && !IsDebitNote(db,companyId,journalId) && !IsCreditNote(db,companyId,journalId), "Use the dedicated voucher page.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                      WHERE CompanyId=@company AND Id=@id AND IsPosted=1 AND ReversesId IS NULL
                      AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal WHERE CompanyId=@company AND ReversesId=@id)",
                    Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
                Require(source != null && reversalDateValue.HasValue && reversalDateValue.Value.Date >= source.JournalDate,
                    "Choose an unreversed posted voucher and a reversal date on or after its voucher date.");
                if(source.VoucherType=="Sales" && db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_CreditInvoice',N'U') IS NULL THEN 0 ELSE 1 END").Single()==1)
                    Require(!db.Database.SqlQuery<int>("SELECT InvoiceId FROM dbo.ACC_CreditInvoice WHERE CompanyId=@company AND JournalId=@journal",Param("@company",companyId),Param("@journal",journalId)).Any(),
                        "Credit sales must be reversed through the receivables return workflow, not through Journal Voucher.");
                Require(source.VoucherType != "StockTransfer" && !InventorySourceVoucherTypes.Contains(source.VoucherType),
                    "Use the original inventory document to reverse its stock and accounting entries together.");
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

        private static void ValidateReceipt(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines)
        {
            var cash = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND AccountType='Asset' AND CashBankType IN ('Cash','Bank')",Param("@company",companyId)).ToList());
            var classified = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND CashBankType IN ('Cash','Bank')",Param("@company",companyId)).ToList());
            Require(lines.Count >= 2 && lines.All(ValidLine) && lines[0].Debit > 0 && cash.Contains(lines[0].AccountId) && lines.Skip(1).All(l => l.Credit > 0 && !classified.Contains(l.AccountId)) && lines.Sum(l=>l.Debit)==lines.Sum(l=>l.Credit), "Receipt requires one cash/bank debit followed by non-cash/bank credits with equal totals.");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveReceipt(int companyId, string journalDate, string narration, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "receipts", "RV_ADD", db =>
            {
                Require(!string.IsNullOrWhiteSpace(manualReference), "Enter a manual voucher number.");
                Require(journalDateValue.HasValue, "Enter a voucher date and type.");
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var available = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",
                    Param("@company", companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateReceipt(db,companyId,used);
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, "Receipt", Text(narration, 500), null);
                SaveJournalManualReference(db, companyId, id, manualReference);
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created");
                return new { companyId, section = "receipts", journalId = id };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditReceiptDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            return Change(companyId, "receipts", "RV_EDIT", db =>
            {
                Require(IsReceipt(db,companyId,journalId), "Select a receipt voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadJournalManualReference(db, companyId, journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                Require(string.IsNullOrEmpty(oldReference) || !string.IsNullOrWhiteSpace(manualReference), "Enter a manual voucher number.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateReceipt(db,companyId,used);
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)));
                Require(changed == 1,"The draft must be in an open period.");
                SaveJournalManualReference(db, companyId, journalId, manualReference);
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture));
                return new { companyId, section="receipts", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostReceipt(int companyId, int journalId)
        {
            return Change(companyId, "receipts", "RV_POST", db =>
            {
                Require(IsReceipt(db,companyId,journalId), "Select a receipt voucher.");
                ValidateReceipt(db,companyId,db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList());
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "receipts", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseReceipt(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "receipts", "RV_REVERSE", db =>
            {
                Require(IsReceipt(db,companyId,journalId), "Select a receipt voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                      WHERE CompanyId=@company AND Id=@id AND IsPosted=1 AND ReversesId IS NULL
                      AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal WHERE CompanyId=@company AND ReversesId=@id)",
                    Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
                Require(source != null && reversalDateValue.HasValue && reversalDateValue.Value.Date >= source.JournalDate,
                    "Choose an unreversed posted voucher and a reversal date on or after its voucher date.");
                if(db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_ReceiptAllocation',N'U') IS NULL THEN 0 ELSE 1 END").Single()==1)
                    Require(!db.Database.SqlQuery<int>("SELECT TOP (1) 1 FROM dbo.ACC_ReceiptAllocation WHERE CompanyId=@company AND ReceiptJournalId=@id AND AllocationDate>@date",Param("@company",companyId),Param("@id",journalId),Param("@date",reversalDateValue.Value.Date)).Any(),"Reversal date cannot precede an invoice allocation.");
                var period = OpenPeriod(db, companyId, reversalDateValue.Value);
                var id = InsertJournal(db, companyId, period, reversalDateValue.Value, "Reversal", "Reversal of voucher " + journalId, journalId);
                db.Database.ExecuteSqlCommand(
                    @"INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
                      SELECT CompanyId,@newId,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
                      WHERE CompanyId=@company AND JournalId=@sourceId",
                    Param("@newId", id), Param("@company", companyId), Param("@sourceId", journalId));
                MarkPosted(db, companyId, id, true);
                Audit(db, companyId, "Journal", id, "Reversal posted", "Original voucher " + journalId);
                return new { companyId, section = "receipts", journalId = id };
            });
        }

        private static void ValidatePayment(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines)
        {
            var cash = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND AccountType='Asset' AND CashBankType IN ('Cash','Bank')",Param("@company",companyId)).ToList());
            var classified = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND CashBankType IN ('Cash','Bank')",Param("@company",companyId)).ToList());
            Require(lines.Count >= 2 && lines.All(ValidLine) && lines[0].Credit > 0 && cash.Contains(lines[0].AccountId) && lines.Skip(1).All(l => l.Debit > 0 && !classified.Contains(l.AccountId)) && lines.Sum(l=>l.Debit)==lines.Sum(l=>l.Credit), "Payment requires one cash/bank credit followed by non-cash/bank debits with equal totals.");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SavePayment(int companyId, string journalDate, string narration, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "payments", "PV_ADD", db =>
            {
                Require(!string.IsNullOrWhiteSpace(manualReference), "Enter a manual voucher number.");
                Require(journalDateValue.HasValue, "Enter a voucher date and type.");
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var available = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",
                    Param("@company", companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidatePayment(db,companyId,used);
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, "Payment", Text(narration, 500), null);
                SaveJournalManualReference(db, companyId, id, manualReference);
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created");
                return new { companyId, section = "payments", journalId = id };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditPaymentDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            return Change(companyId, "payments", "PV_EDIT", db =>
            {
                Require(IsPayment(db,companyId,journalId), "Select a payment voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadJournalManualReference(db, companyId, journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                Require(string.IsNullOrEmpty(oldReference) || !string.IsNullOrWhiteSpace(manualReference), "Enter a manual voucher number.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count >= 2 && used.Count <= 40 && used.All(ValidLine), "Enter 2–40 valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidatePayment(db,companyId,used);
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)));
                Require(changed == 1,"The draft must be in an open period.");
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                SaveJournalManualReference(db, companyId, journalId, manualReference);
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture));
                return new { companyId, section="payments", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostPayment(int companyId, int journalId)
        {
            return Change(companyId, "payments", "PV_POST", db =>
            {
                Require(IsPayment(db,companyId,journalId), "Select a payment voucher.");
                ValidatePayment(db,companyId,db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList());
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "payments", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReversePayment(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "payments", "PV_REVERSE", db =>
            {
                Require(IsPayment(db,companyId,journalId), "Select a payment voucher.");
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
                return new { companyId, section = "payments", journalId = id };
            });
        }

        private static void ValidateContra(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines)
        {
            var cash = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND AccountType='Asset' AND CashBankType IN ('Cash','Bank')",Param("@company",companyId)).ToList());
            Require(lines.Count == 2 && lines.All(ValidLine) && lines[0].Credit > 0 && lines[1].Debit > 0 && lines[0].AccountId != lines[1].AccountId && lines.All(l => cash.Contains(l.AccountId)) && lines[0].Credit == lines[1].Debit, "Contra requires two distinct active cash/bank asset ledgers with equal debit and credit amounts.");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveContra(int companyId, string journalDate, string narration, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "contras", "CV_ADD", db =>
            {
                Require(journalDateValue.HasValue, "Enter a voucher date and type.");
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count == 2 && used.All(ValidLine), "Enter exactly two valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var available = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",
                    Param("@company", companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateContra(db,companyId,used);
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, "Contra", Text(narration, 500), null);
                SaveJournalManualReference(db, companyId, id, manualReference);
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created");
                return new { companyId, section = "contras", journalId = id };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditContraDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, bool printAfterSave = false, string manualReference = null)
        {
            return Change(companyId, "contras", "CV_EDIT", db =>
            {
                Require(IsContra(db,companyId,journalId), "Select a contra voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadJournalManualReference(db, companyId, journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = (lines ?? new List<AccountingJournalLine>()).Where(l => l.AccountId != 0 || l.Debit != 0 || l.Credit != 0).ToList();
                Require(used.Count == 2 && used.All(ValidLine), "Enter exactly two valid lines, each with a debit or credit and up to three decimals.");
                Require(used.Sum(l => l.Debit) == used.Sum(l => l.Credit), "Debit and credit totals must match.");
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateContra(db,companyId,used);
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)));
                Require(changed == 1,"The draft must be in an open period.");
                SaveJournalManualReference(db, companyId, journalId, manualReference);
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture));
                return new { companyId, section="contras", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostContra(int companyId, int journalId)
        {
            return Change(companyId, "contras", "CV_POST", db =>
            {
                Require(IsContra(db,companyId,journalId), "Select a contra voucher.");
                ValidateContra(db,companyId,db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList());
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "contras", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseContra(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "contras", "CV_REVERSE", db =>
            {
                Require(IsContra(db,companyId,journalId), "Select a contra voucher.");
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
                return new { companyId, section = "contras", journalId = id };
            });
        }

        private static string ReadDebitNoteReference(POSDBMEntities db, int companyId, int journalId)
        {
            return db.Database.SqlQuery<string>("SELECT DebitNoteInvoiceRef FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id", Param("@company",companyId),Param("@id",journalId)).SingleOrDefault() ?? "";
        }

        private static string ReadCreditNoteReference(POSDBMEntities db, int companyId, int journalId)
        {
            return db.Database.SqlQuery<string>("SELECT CreditNoteInvoiceRef FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id", Param("@company",companyId),Param("@id",journalId)).SingleOrDefault() ?? "";
        }

        private static HashSet<int> DebitNotePartyIds(POSDBMEntities db, int companyId, bool supplier)
        {
            var mapping = supplier ? "dbo.ACC_SupplierAccount" : "dbo.ACC_CustomerLedger";
            var type = supplier ? "Liability" : "Asset";
            return new HashSet<int>(db.Database.SqlQuery<int>(@"SELECT a.Id FROM dbo.ACC_Account a WHERE a.CompanyId=@company AND a.IsActive=1 AND a.IsGroup=0 AND a.CashBankType='None' AND a.AccountType=@type AND (@supplier=1 OR a.IsControl=0) AND EXISTS(SELECT 1 FROM " + mapping + @" m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id" + (supplier ? "" : " AND m.CustomerId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.ACC_InventoryPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id) AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SalesPostingAccount x WHERE x.CompanyId=a.CompanyId AND x.AccountId=a.Id)") + ")", Param("@company",companyId),Param("@type",type),Param("@supplier",supplier)).ToList());
        }

        private static HashSet<int> DebitNoteAdjustmentIds(POSDBMEntities db, int companyId)
        {
            return new HashSet<int>(db.Database.SqlQuery<int>(@"SELECT a.Id FROM dbo.ACC_Account a WHERE a.CompanyId=@company AND a.IsActive=1 AND a.IsGroup=0 AND a.IsControl=0 AND a.CashBankType='None'
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_SupplierAccount m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id)
                AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id AND (m.CustomerId IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.ACC_CreditInvoice ci WHERE ci.CompanyId=m.CompanyId AND ci.AccountId=m.AccountId)))",Param("@company",companyId)).ToList());
        }

        private static void ValidateDebitNote(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines)
        {
            var customers = DebitNotePartyIds(db,companyId,false);
            var suppliers = DebitNotePartyIds(db,companyId,true);
            var adjustments = DebitNoteAdjustmentIds(db,companyId);
            Require(lines.Count >= 2 && lines.Count <= 40 && lines.All(ValidLine) && lines[0].Debit > 0 && (customers.Contains(lines[0].AccountId) || suppliers.Contains(lines[0].AccountId)) && lines.Skip(1).All(l=>l.Credit > 0 && adjustments.Contains(l.AccountId)) && lines.Sum(l=>l.Debit)==lines.Sum(l=>l.Credit), "Debit note requires one registered customer/supplier debit and 1–39 valid adjustment credits with equal totals.");
        }

        private static void PrepareDebitNote(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines, string partyType)
        {
            Require(lines.Count >= 2 && lines.Count <= 40 && (partyType == "Customer" || partyType == "Supplier"), "Select a party type and 1–39 adjustment rows.");
            Require(DebitNotePartyIds(db,companyId,partyType == "Supplier").Contains(lines[0].AccountId), "Select a registered party account matching the party type.");
            Require(lines[0].Credit == 0 && lines.Skip(1).All(l=>ValidLine(l) && l.Credit > 0), "Enter valid positive credit adjustment amounts.");
            lines[0].Debit = lines.Skip(1).Sum(l=>l.Credit);
            ValidateDebitNote(db,companyId,lines);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveDebitNote(int companyId, string journalDate, string narration, List<AccountingJournalLine> lines, string partyType, string invoiceReference, bool printAfterSave = false)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "debitnotes", "DN_ADD", db =>
            {
                Require(journalDateValue.HasValue, "Enter a voucher date and type.");
                var used = lines ?? new List<AccountingJournalLine>();
                PrepareDebitNote(db,companyId,used,partyType);
                var reference = Text(invoiceReference,100,false);
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, "DebitNote", Text(narration, 500), null);
                db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_Journal SET DebitNoteInvoiceRef=@reference WHERE CompanyId=@company AND Id=@id",Param("@reference",reference),Param("@company",companyId),Param("@id",id));
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created", "Invoice reference: " + (reference ?? ""));
                return new { companyId, section = "debitnotes", journalId = id };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditDebitNoteDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, string partyType, string invoiceReference, bool printAfterSave = false)
        {
            return Change(companyId, "debitnotes", "DN_EDIT", db =>
            {
                Require(IsDebitNote(db,companyId,journalId), "Select a debit note voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadDebitNoteReference(db,companyId,journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = lines ?? new List<AccountingJournalLine>();
                PrepareDebitNote(db,companyId,used,partyType);
                var reference = Text(invoiceReference,100,false);
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateDebitNote(db,companyId,used);
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration, DebitNoteInvoiceRef=@reference FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)),Param("@reference",reference));
                Require(changed == 1,"The draft must be in an open period.");
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + "; Invoice reference: " + oldReference + " -> " + (reference ?? ""));
                return new { companyId, section="debitnotes", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostDebitNote(int companyId, int journalId)
        {
            return Change(companyId, "debitnotes", "DN_POST", db =>
            {
                Require(IsDebitNote(db,companyId,journalId), "Select a debit note voucher.");
                ValidateDebitNote(db,companyId,db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList());
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "debitnotes", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseDebitNote(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "debitnotes", "DN_REVERSE", db =>
            {
                Require(IsDebitNote(db,companyId,journalId), "Select a debit note voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                      WHERE CompanyId=@company AND Id=@id AND IsPosted=1 AND ReversesId IS NULL
                      AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal WHERE CompanyId=@company AND ReversesId=@id)",
                    Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
                Require(source != null && reversalDateValue.HasValue && reversalDateValue.Value.Date >= source.JournalDate,
                    "Choose an unreversed posted voucher and a reversal date on or after its voucher date.");
                ValidateNoteAllocationReversal(db,companyId,journalId,reversalDateValue.Value,true);
                var period = OpenPeriod(db, companyId, reversalDateValue.Value);
                var id = InsertJournal(db, companyId, period, reversalDateValue.Value, "Reversal", "Reversal of voucher " + journalId, journalId);
                db.Database.ExecuteSqlCommand(
                    @"INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
                      SELECT CompanyId,@newId,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
                      WHERE CompanyId=@company AND JournalId=@sourceId",
                    Param("@newId", id), Param("@company", companyId), Param("@sourceId", journalId));
                db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_Journal SET DebitNoteInvoiceRef=@reference WHERE CompanyId=@company AND Id=@id",Param("@reference",Text(ReadDebitNoteReference(db,companyId,journalId),100,false)),Param("@company",companyId),Param("@id",id));
                MarkPosted(db, companyId, id, true);
                Audit(db, companyId, "Journal", id, "Reversal posted", "Original voucher " + journalId);
                return new { companyId, section = "debitnotes", journalId = id };
            });
        }

        private static void ValidateCreditNote(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines)
        {
            var customers = DebitNotePartyIds(db,companyId,false);
            var suppliers = DebitNotePartyIds(db,companyId,true);
            var adjustments = DebitNoteAdjustmentIds(db,companyId);
            Require(lines.Count >= 2 && lines.Count <= 40 && lines.All(ValidLine) && lines[0].Credit > 0 && (customers.Contains(lines[0].AccountId) || suppliers.Contains(lines[0].AccountId)) && lines.Skip(1).All(l=>l.Debit > 0 && adjustments.Contains(l.AccountId)) && lines.Sum(l=>l.Credit)==lines.Sum(l=>l.Debit), "Credit note requires one registered customer/supplier credit and 1–39 valid adjustment debits with equal totals.");
        }

        private static void PrepareCreditNote(POSDBMEntities db, int companyId, List<AccountingJournalLine> lines, string partyType)
        {
            Require(lines.Count >= 2 && lines.Count <= 40 && (partyType == "Customer" || partyType == "Supplier"), "Select a party type and 1–39 adjustment rows.");
            Require(DebitNotePartyIds(db,companyId,partyType == "Supplier").Contains(lines[0].AccountId), "Select a registered party account matching the party type.");
            Require(lines[0].Debit == 0 && lines.Skip(1).All(l=>ValidLine(l) && l.Debit > 0), "Enter valid positive debit adjustment amounts.");
            lines[0].Credit = lines.Skip(1).Sum(l=>l.Debit);
            ValidateCreditNote(db,companyId,lines);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveCreditNote(int companyId, string journalDate, string narration, List<AccountingJournalLine> lines, string partyType, string invoiceReference, bool printAfterSave = false)
        {
            var journalDateValue = ParseDate(journalDate);
            return Change(companyId, "creditnotes", "CN_ADD", db =>
            {
                Require(journalDateValue.HasValue, "Enter a voucher date and type.");
                var used = lines ?? new List<AccountingJournalLine>();
                PrepareCreditNote(db,companyId,used,partyType);
                var reference = Text(invoiceReference,100,false);
                var period = OpenPeriod(db, companyId, journalDateValue.Value);
                var id = InsertJournal(db, companyId, period, journalDateValue.Value, "CreditNote", Text(narration, 500), null);
                db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_Journal SET CreditNoteInvoiceRef=@reference WHERE CompanyId=@company AND Id=@id",Param("@reference",reference),Param("@company",companyId),Param("@id",id));
                WriteJournalLines(db, companyId, id, used);
                Audit(db, companyId, "Journal", id, "Draft created", "Invoice reference: " + (reference ?? ""));
                return new { companyId, section = "creditnotes", journalId = id };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult EditCreditNoteDraft(int companyId, int journalId, string narration, string draftVersion, List<AccountingJournalLine> lines, string partyType, string invoiceReference, bool printAfterSave = false)
        {
            return Change(companyId, "creditnotes", "CN_EDIT", db =>
            {
                Require(IsCreditNote(db,companyId,journalId), "Select a credit note voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    "SELECT Id,JournalDate,VoucherType,Narration,IsPosted,ReversesId,VoucherNo FROM dbo.ACC_Journal WHERE CompanyId=@company AND Id=@id",
                    Param("@company",companyId),Param("@id",journalId)).SingleOrDefault();
                Require(source != null && !source.IsPosted && !source.ReversesId.HasValue, "Only an unposted draft can be edited.");
                var oldLines = db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList();
                var oldReference = ReadCreditNoteReference(db,companyId,journalId);
                Require(string.Equals(draftVersion,DraftVersion(source,oldLines,oldReference),StringComparison.Ordinal), "The draft has changed. Reopen it before editing.");
                OpenPeriod(db,companyId,source.JournalDate);
                var used = lines ?? new List<AccountingJournalLine>();
                PrepareCreditNote(db,companyId,used,partyType);
                var reference = Text(invoiceReference,100,false);
                var available = new HashSet<int>(db.Database.SqlQuery<int>("SELECT Id FROM dbo.ACC_Account WHERE CompanyId=@company AND IsGroup=0 AND IsActive=1",Param("@company",companyId)).ToList());
                Require(used.All(l => available.Contains(l.AccountId)), "Use only active ledger accounts for this company.");
                ValidateCreditNote(db,companyId,used);
                var changed = db.Database.ExecuteSqlCommand(@"UPDATE j SET Narration=@narration, CreditNoteInvoiceRef=@reference FROM dbo.ACC_Journal j
                    JOIN dbo.ACC_Period p ON p.CompanyId=j.CompanyId AND p.Id=j.PeriodId
                    WHERE j.CompanyId=@company AND j.Id=@id AND j.IsPosted=0 AND p.IsLocked=0 AND j.JournalDate BETWEEN p.StartDate AND p.EndDate",
                    Param("@company",companyId),Param("@id",journalId),Param("@narration",Text(narration,500)),Param("@reference",reference));
                Require(changed == 1,"The draft must be in an open period.");
                db.Database.ExecuteSqlCommand("DELETE FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id",Param("@company",companyId),Param("@id",journalId));
                WriteJournalLines(db,companyId,journalId,used);
                Audit(db,companyId,"Journal",journalId,"Draft edited", "Lines: " + oldLines.Count + " -> " + used.Count + "; Debit: " + oldLines.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + " -> " + used.Sum(l=>l.Debit).ToString("0.000",CultureInfo.InvariantCulture) + "; Invoice reference: " + oldReference + " -> " + (reference ?? ""));
                return new { companyId, section="creditnotes", journalId };
            }, printAfterSave);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PostCreditNote(int companyId, int journalId)
        {
            return Change(companyId, "creditnotes", "CN_POST", db =>
            {
                Require(IsCreditNote(db,companyId,journalId), "Select a credit note voucher.");
                ValidateCreditNote(db,companyId,db.Database.SqlQuery<AccountingJournalLine>("SELECT AccountId,Debit,Credit FROM dbo.ACC_JournalLine WHERE CompanyId=@company AND JournalId=@id ORDER BY LineNumber",Param("@company",companyId),Param("@id",journalId)).ToList());
                MarkPosted(db, companyId, journalId, false);
                Audit(db, companyId, "Journal", journalId, "Posted");
                return new { companyId, section = "creditnotes", journalId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ReverseCreditNote(int companyId, int journalId, string reversalDate)
        {
            var reversalDateValue = ParseDate(reversalDate);
            return Change(companyId, "creditnotes", "CN_REVERSE", db =>
            {
                Require(IsCreditNote(db,companyId,journalId), "Select a credit note voucher.");
                var source = db.Database.SqlQuery<AccountingJournal>(
                    @"SELECT Id, JournalDate, VoucherType, Narration, IsPosted, ReversesId, VoucherNo FROM dbo.ACC_Journal
                      WHERE CompanyId=@company AND Id=@id AND IsPosted=1 AND ReversesId IS NULL
                      AND NOT EXISTS (SELECT 1 FROM dbo.ACC_Journal WHERE CompanyId=@company AND ReversesId=@id)",
                    Param("@company", companyId), Param("@id", journalId)).SingleOrDefault();
                Require(source != null && reversalDateValue.HasValue && reversalDateValue.Value.Date >= source.JournalDate,
                    "Choose an unreversed posted voucher and a reversal date on or after its voucher date.");
                ValidateNoteAllocationReversal(db,companyId,journalId,reversalDateValue.Value,false);
                var period = OpenPeriod(db, companyId, reversalDateValue.Value);
                var id = InsertJournal(db, companyId, period, reversalDateValue.Value, "Reversal", "Reversal of voucher " + journalId, journalId);
                db.Database.ExecuteSqlCommand(
                    @"INSERT dbo.ACC_JournalLine(CompanyId,JournalId,LineNumber,AccountId,Debit,Credit)
                      SELECT CompanyId,@newId,LineNumber,AccountId,Credit,Debit FROM dbo.ACC_JournalLine
                      WHERE CompanyId=@company AND JournalId=@sourceId",
                    Param("@newId", id), Param("@company", companyId), Param("@sourceId", journalId));
                db.Database.ExecuteSqlCommand("UPDATE dbo.ACC_Journal SET CreditNoteInvoiceRef=@reference WHERE CompanyId=@company AND Id=@id",Param("@reference",Text(ReadCreditNoteReference(db,companyId,journalId),100,false)),Param("@company",companyId),Param("@id",id));
                MarkPosted(db, companyId, id, true);
                Audit(db, companyId, "Journal", id, "Reversal posted", "Original voucher " + journalId);
                return new { companyId, section = "creditnotes", journalId = id };
            });
        }

        [HttpGet]
        public ActionResult JournalVoucherNumberPreview(int companyId, string journalDate, bool receipt = false, bool payment = false, bool contra = false, string noteType = null)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
            if (Store.Length == 0) return HttpNotFound();
            using (var db = new POSDBMEntities())
            {
                var company = FindCompany(db);
                if (company == null || company.Id != companyId) return HttpNotFound();
                var permission = contra ? "CV_ADD" : payment ? "PV_ADD" : receipt ? "RV_ADD" : "JV_ADD";
                var voucherType = contra ? "Contra" : payment ? "Payment" : receipt ? "Receipt" : "Journal";
                switch (noteType)
                {
                    case "DebitNote": permission = "DN_ADD"; voucherType = noteType; break;
                    case "CreditNote": permission = "CN_ADD"; voucherType = noteType; break;
                    case null: break;
                    default: return HttpNotFound();
                }
                if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext) && !ReadPermissions(db, companyId).Contains(permission))
                    return new HttpStatusCodeResult(403);

                var date = ParseDate(journalDate);
                return Json(new { number = date.HasValue ? ReadVoucherNumberPreview(db, companyId, date.Value, voucherType) : null }, JsonRequestBehavior.AllowGet);
            }
        }

        private static string ReadVoucherNumberPreview(POSDBMEntities db, int companyId, DateTime date, string type)
        {
            var preview = db.Database.SqlQuery<VoucherNumberPreview>(@"
                SELECT y.Id AS FinancialYearId, ISNULL(s.LastNumber, 0) + 1 AS NextNumber
                FROM dbo.ACC_Period p
                JOIN dbo.ACC_FinancialYear y ON y.CompanyId=p.CompanyId AND y.Id=p.FinancialYearId
                LEFT JOIN dbo.ACC_VoucherSequence s ON s.CompanyId=y.CompanyId AND s.FinancialYearId=y.Id AND s.VoucherType=@type
                WHERE p.CompanyId=@company AND p.IsLocked=0 AND @date BETWEEN p.StartDate AND p.EndDate
                    AND @date BETWEEN y.StartDate AND y.EndDate",
                Param("@company", companyId), DateParam("@date", date), Param("@type", type)).SingleOrDefault();
            return preview == null ? null : FormatVoucherNumber(type, preview.FinancialYearId, preview.NextNumber);
        }

        private sealed class VoucherNumberPreview
        {
            public int FinancialYearId { get; set; }
            public int NextNumber { get; set; }
        }

        private static string FormatVoucherNumber(string type, int year, int sequence)
        {
            return type.ToUpperInvariant() + "-FY" + year.ToString(CultureInfo.InvariantCulture) + "-" + sequence.ToString("D6", CultureInfo.InvariantCulture);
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
            var voucherNo = FormatVoucherNumber(type, year, seq);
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

        private ActionResult Change(int companyId, string section, string permission, Func<POSDBMEntities, object> change, bool printAfterSave = false)
        {
            if (!POS.Services.ModuleAccess.Has(HttpContext, POS.Services.PosModule.Accounts)) return new HttpStatusCodeResult(403);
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
                    if (!POS.Services.ModuleAccess.IsAdministrator(HttpContext))
                    {
                        var grants = ReadPermissions(db, companyId);
                        if (section == "customeropening" && printAfterSave && !grants.Contains("JV_VIEW")) return new HttpStatusCodeResult(403);
                        if (permission == "ADMIN_ONLY" || !grants.Contains(permission) || !grants.Contains(ViewPermission(section)) || (printAfterSave && !grants.Contains(section == "creditnotes" ? "CN_PRINT" : section == "debitnotes" ? "DN_PRINT" : section == "contras" ? "CV_PRINT" : section == "payments" ? "PV_PRINT" : section == "receipts" ? "RV_PRINT" : "JV_PRINT")))
                            return new HttpStatusCodeResult(403);
                    }
                    var route = change(db);
                    tx.Commit();
                    TempData["AccountingSuccess"] = "Saved.";
                    if (section == "customeropening" && printAfterSave)
                    {
                        var values = new RouteValueDictionary(route);
                        values.Remove("section");
                        return RedirectToAction("PrintJournal",values);
                    }
                    if (section == "journals" || section == "receipts" || section == "payments" || section == "contras" || section == "debitnotes" || section == "creditnotes")
                    {
                        var values = new RouteValueDictionary(route ?? new { companyId });
                        values.Remove("section");
                        return RedirectToAction(section == "creditnotes" ? (printAfterSave ? "PrintCreditNote" : "CreditNoteVoucher") : section == "debitnotes" ? (printAfterSave ? "PrintDebitNote" : "DebitNoteVoucher") : section == "contras" ? (printAfterSave ? "PrintContra" : "ContraVoucher") : section == "payments" ? (printAfterSave ? "PrintPayment" : "PaymentVoucher") : section == "receipts" ? (printAfterSave ? "PrintReceipt" : "ReceiptVoucher") : (printAfterSave ? "PrintJournal" : "JournalVoucher"), values);
                    }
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
            if (section == "creditnotes") return RedirectToAction("CreditNoteVoucher", new { companyId });
            if (section == "debitnotes") return RedirectToAction("DebitNoteVoucher", new { companyId });
            if (section == "contras") return RedirectToAction("ContraVoucher", new { companyId });
            if (section == "payments") return RedirectToAction("PaymentVoucher", new { companyId });
            if (section == "receipts") return RedirectToAction("ReceiptVoucher", new { companyId });
            return section == "journals" ? RedirectToAction("JournalVoucher", new { companyId }) : RedirectToAction("Index", new { companyId, section });
        }

        [HttpPost, ValidateAntiForgeryToken]
    public ActionResult SaveSalesPosting(int companyId, bool enabled = false, int[] accountIds = null)
        {
            return Change(companyId, "salesposting", "ADMIN_ONLY", db =>
            {
                Require(accountIds != null && accountIds.Length == SalesPostingRoles.Count,
                    "Select valid sales posting accounts.");
                var validIds = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account a WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id AND m.CustomerId IS NOT NULL)",
                    Param("@company", companyId)));
                Require(accountIds.All(id => id == 0 || validIds.Contains(id)), "Select active detail ledgers from this store.");
        // Keep this setup page mapping-only until automatic posting is explicitly re-enabled.
        // Retain the enabled parameter for compatibility with existing form posts, but never persist it.
        db.Database.ExecuteSqlCommand(@"UPDATE dbo.ACC_SalesPostingSetup SET IsEnabled=0 WHERE CompanyId=@company;
            IF @@ROWCOUNT=0 INSERT dbo.ACC_SalesPostingSetup(CompanyId,IsEnabled) VALUES(@company,0);",
            Param("@company", companyId));
                for (int i = 0; i < SalesPostingRoles.Count; i++)
                {
                    db.Database.ExecuteSqlCommand(@"
                        IF @account=0
                            DELETE dbo.ACC_SalesPostingAccount WHERE CompanyId=@company AND PostingRole=@role;
                        ELSE
                        BEGIN
                            UPDATE dbo.ACC_SalesPostingAccount SET AccountId=@account WHERE CompanyId=@company AND PostingRole=@role;
                            IF @@ROWCOUNT=0 INSERT dbo.ACC_SalesPostingAccount(CompanyId,PostingRole,AccountId) VALUES(@company,@role,@account);
                        END;",
                        Param("@company", companyId), Param("@role", SalesPostingRoles[i]), Param("@account", accountIds[i]));
                }
        Audit(db, companyId, "SalesPostingSetup", companyId, "DISABLED",
                    string.Join(", ", SalesPostingRoles.Select((role, i) => role + "=" + accountIds[i])));
                return null;
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveInventoryPosting(int companyId, int[] accountIds)
        {
            return Change(companyId, "inventoryposting", "ADMIN_ONLY", db =>
            {
                Require(accountIds != null && accountIds.Length == InventoryPostingRoles.Count,
                    "Select valid inventory posting accounts.");
                Require(db.Database.SqlQuery<int>(
                    "SELECT CASE WHEN OBJECT_ID(N'dbo.ACC_InventoryPostingAccount',N'U') IS NULL THEN 0 ELSE 1 END").Single() == 1,
                    "Install the inventory posting accounts SQL script first.");
                var validIds = new HashSet<int>(db.Database.SqlQuery<int>(
                    "SELECT Id FROM dbo.ACC_Account a WHERE CompanyId=@company AND IsActive=1 AND IsGroup=0 AND NOT EXISTS(SELECT 1 FROM dbo.ACC_CustomerLedger m WHERE m.CompanyId=a.CompanyId AND m.AccountId=a.Id AND m.CustomerId IS NOT NULL)",
                    Param("@company", companyId)));
                Require(accountIds.All(id => id == 0 || validIds.Contains(id)), "Select active detail ledgers from this store.");

                db.Database.ExecuteSqlCommand("DELETE dbo.ACC_InventoryPostingAccount WHERE CompanyId=@company",
                    Param("@company", companyId));
                for (var i = 0; i < InventoryPostingRoles.Count; i++)
                {
                    if (accountIds[i] == 0) continue;
                    db.Database.ExecuteSqlCommand(@"INSERT dbo.ACC_InventoryPostingAccount(CompanyId,PostingRole,AccountId)
                        VALUES(@company,@role,@account)", Param("@company", companyId),
                        Param("@role", InventoryPostingRoles[i]), Param("@account", accountIds[i]));
                }
                Audit(db, companyId, "InventoryPosting", companyId, "SETUP_SAVE",
                    string.Join(", ", InventoryPostingRoles.Select((role, i) => role + "=" + accountIds[i])));
                return null;
            });
        }

        private static string ViewPermission(string section)
        {
            switch (section)
            {
                case "setup": return "SETUP_VIEW";
                case "createaccount":
                case "chart": return "COA_VIEW";
                case "currency": return "CURRENCY_VIEW";
                case "costcentre": return "CENTRE_VIEW";
                case "journals": return "JV_VIEW";
                case "receipts": return "RV_VIEW";
                case "payments": return "PV_VIEW";
                case "creditnotes": return "CN_VIEW";
                case "debitnotes": return "DN_VIEW";
                case "contras": return "CV_VIEW";
                case "ledger": return "GL_VIEW";
                case "cashbook": return "CB_VIEW";
                case "bankbook": return "BB_VIEW";
                case "customers": return "AR_VIEW";
                case "customerstatement": case "creditinvoices": case "advancereceipts": case "customeroutstanding": case "customerageing": return "AR_STMT_VIEW";
                case "customeropening": return "AR_OPEN_VIEW";
                case "trial": return "TB_VIEW";
                case "audit": return "AUDIT_VIEW";
                default: return "ADMIN_ONLY";
            }
        }

        private HashSet<string> ReadPermissions(POSDBMEntities db, int companyId)
        {
            if (POS.Services.ModuleAccess.IsAdministrator(HttpContext) || !(Session[POS.Services.ModuleAccess.UserSessionKey] is int))
                return new HashSet<string>(StringComparer.Ordinal);
            return new HashSet<string>(db.Database.SqlQuery<string>(@"SELECT m.PermissionCode
                FROM dbo.POS_Users u JOIN dbo.POS_UserRoles r ON r.Id=u.RoleId
                JOIN dbo.ACC_RolePermission p ON p.RoleId=r.Id AND p.CompanyId=@company AND p.IsAllowed=1
                JOIN dbo.ACC_PermissionMaster m ON m.Id=p.PermissionId AND m.IsActive=1
                WHERE u.id=@user AND (r.Permissions & 64)=64",
                Param("@company",companyId),Param("@user",Session[POS.Services.ModuleAccess.UserSessionKey])).ToList(), StringComparer.Ordinal);
        }

        private static List<AccountingPermissionDefinition> ReadPermissionDefinitions(POSDBMEntities db)
        {
            return db.Database.SqlQuery<AccountingPermissionDefinition>(@"SELECT PermissionCode,ModuleName,ModuleNameAr,ActionName,ActionNameAr
                FROM dbo.ACC_PermissionMaster WHERE IsActive=1 ORDER BY SortOrder,PermissionCode").ToList();
        }

        private static HashSet<string> ReadRoleGrants(POSDBMEntities db, int companyId, int roleId)
        {
            return new HashSet<string>(db.Database.SqlQuery<string>(@"SELECT m.PermissionCode FROM dbo.ACC_RolePermission p
                JOIN dbo.ACC_PermissionMaster m ON m.Id=p.PermissionId AND m.IsActive=1
                WHERE p.CompanyId=@company AND p.RoleId=@role AND p.IsAllowed=1",
                Param("@company",companyId),Param("@role",roleId)).ToList(), StringComparer.Ordinal);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveRolePermissions(int companyId, int roleId, string[] permissions, string[] displayedPermissions)
        {
            return Change(companyId,"permissions","ADMIN_ONLY",db =>
            {
                Require(db.Database.SqlQuery<int>("SELECT Id FROM dbo.POS_UserRoles WHERE Id=@role AND (Permissions & 64)=64",Param("@role",roleId)).Any(), "Select a role with Accounts access.");
                var allowed = new HashSet<string>(ReadPermissionDefinitions(db).Select(p => p.PermissionCode), StringComparer.Ordinal);
                var requested = new HashSet<string>(permissions ?? new string[0], StringComparer.Ordinal);
                var displayed = new HashSet<string>(displayedPermissions ?? new string[0], StringComparer.Ordinal);
                Require(displayed.SetEquals(allowed) && requested.IsSubsetOf(allowed), "Invalid accounting permission.");
                var old = ReadRoleGrants(db,companyId,roleId);
                foreach (var code in allowed.Where(c => old.Contains(c) != requested.Contains(c)))
                {
                    var grant = requested.Contains(code);
                    db.Database.ExecuteSqlCommand(@"UPDATE p SET IsAllowed=@grant FROM dbo.ACC_RolePermission p
                        JOIN dbo.ACC_PermissionMaster m ON m.Id=p.PermissionId
                        WHERE p.CompanyId=@company AND p.RoleId=@role AND m.PermissionCode=@code;
                        IF @@ROWCOUNT=0 INSERT dbo.ACC_RolePermission(CompanyId,RoleId,PermissionId,IsAllowed)
                        SELECT @company,@role,Id,@grant FROM dbo.ACC_PermissionMaster WHERE PermissionCode=@code AND IsActive=1;",
                        Param("@company",companyId),Param("@role",roleId),Param("@code",code),Param("@grant",grant));
                    Audit(db,companyId,"RolePermission",roleId,"Updated",code+": "+(grant?"Denied -> Allowed":"Allowed -> Denied"));
                }
                return new { companyId, section="permissions", roleId };
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SaveAccountingSettings(int companyId, string legalForm, string registrationNo, string taxIdentifier, string reportingBasis, string reportingLanguage)
        {
            return Change(companyId,"settings","ADMIN_ONLY",db =>
            {
                var form=Text(legalForm,80,false); var reg=Text(registrationNo,80,false); var tax=Text(taxIdentifier,80,false);
                Require(new[]{"Accrual","Cash","Unspecified"}.Contains(reportingBasis),"Select a reporting basis.");
                Require(new[]{"EN","AR","Both"}.Contains(reportingLanguage),"Select a reporting language.");
                var old=db.Database.SqlQuery<AccountingSettings>("SELECT LegalForm,RegistrationNo,TaxIdentifier,ReportingBasis,ReportingLanguage FROM dbo.ACC_CompanySettings WHERE CompanyId=@company",Param("@company",companyId)).SingleOrDefault() ?? new AccountingSettings();
                db.Database.ExecuteSqlCommand(@"UPDATE dbo.ACC_CompanySettings SET LegalForm=@form,RegistrationNo=@reg,TaxIdentifier=@tax,ReportingBasis=@basis,ReportingLanguage=@lang WHERE CompanyId=@company;
                    IF @@ROWCOUNT=0 INSERT dbo.ACC_CompanySettings(CompanyId,LegalForm,RegistrationNo,TaxIdentifier,ReportingBasis,ReportingLanguage) VALUES(@company,@form,@reg,@tax,@basis,@lang);",
                    Param("@company",companyId),Param("@form",form),Param("@reg",reg),Param("@tax",tax),Param("@basis",reportingBasis),Param("@lang",reportingLanguage));
                foreach(var item in new[]{new[]{"LegalForm",old.LegalForm,form},new[]{"RegistrationNo",old.RegistrationNo,reg},new[]{"TaxIdentifier",old.TaxIdentifier,tax},new[]{"ReportingBasis",old.ReportingBasis,reportingBasis},new[]{"ReportingLanguage",old.ReportingLanguage,reportingLanguage}})
                    if(item[1]!=item[2]) Audit(db,companyId,"CompanySettings",companyId,"Updated",item[0]+": "+item[1]+" -> "+item[2]);
                return null;
            });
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
