using System;
using System.Collections.Generic;

namespace POS.Models
{
    public class AccountingCompany
    {
        public int Id { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
    }

    public class AccountingCompanyProfile
    {
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public string AddressEn { get; set; }
        public string AddressAr { get; set; }
        public string BranchEn { get; set; }
        public string BranchAr { get; set; }
        public string StoreCode { get; set; }
        public int? PosNo { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }
        public string WhatsappNo { get; set; }
        public string ArabicInvoice { get; set; }
        public bool HasSetup { get; set; }
    }

    public class AccountingFinancialYear
    {
        public int Id { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
    }

    public class AccountingPeriod
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool IsLocked { get; set; }
        public int? FinancialYearId { get; set; }
    }

    public class LedgerAccount
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public string AccountType { get; set; }
        public int? ParentId { get; set; }
        public bool IsGroup { get; set; }
        public bool IsActive { get; set; }
        public decimal Opening { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }

    public class ChartAccount
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public string AccountType { get; set; }
        public int? ParentId { get; set; }
        public bool IsGroup { get; set; }
        public bool IsActive { get; set; }
        public string NormalBalance { get; set; }
        public bool IsControl { get; set; }
        public string CashBankType { get; set; }
        public string TaxTreatment { get; set; }
        public int Depth { get; set; }
    }

    public class AccountingJournal
    {
        public string VoucherNo { get; set; }
        public int Id { get; set; }
        public DateTime JournalDate { get; set; }
        public string VoucherType { get; set; }
        public string Narration { get; set; }
        public bool IsPosted { get; set; }
        public int? ReversesId { get; set; }
    }

    public class AccountingJournalLine
    {
        public int AccountId { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }

    public class AccountingAudit
    {
        public long Id { get; set; }
        public string Entity { get; set; }
        public int EntityId { get; set; }
        public string EventName { get; set; }
        public string Actor { get; set; }
        public DateTime OccurredUtc { get; set; }
        public string Details { get; set; }
    }

    public class AccountingCurrency
    {
        public string Code { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public int Precision { get; set; }
        public bool IsActive { get; set; }
    }
    public class AccountingRate
    {
        public string Code { get; set; }
        public DateTime RateDate { get; set; }
        public decimal RateToKwd { get; set; }
    }
    public class AccountingCostCentre
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string NameEn { get; set; }
        public string NameAr { get; set; }
        public bool IsActive { get; set; }
    }
    public class AccountingPage
    {
        public List<AccountingCurrency> Currencies { get; set; }
        public List<AccountingRate> Rates { get; set; }
        public List<AccountingCostCentre> CostCentres { get; set; }
        public AccountingCompany Company { get; set; }
        public AccountingCompanyProfile CompanyProfile { get; set; }
        public string Section { get; set; }
        public List<AccountingFinancialYear> FinancialYears { get; set; }
        public AccountingFinancialYear EditYear { get; set; }
        public List<ChartAccount> ChartAccounts { get; set; }
        public ChartAccount EditAccount { get; set; }
        public List<AccountingPeriod> Periods { get; set; }
        public List<LedgerAccount> Accounts { get; set; }
        public List<AccountingJournal> Journals { get; set; }
        public List<AccountingAudit> Audit { get; set; }
        public AccountingJournal Journal { get; set; }
        public List<AccountingJournalLine> Lines { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public int Page { get; set; }
    }
}
