using System.Data.SqlClient;
using POS.Models;

namespace POS.Services
{
    internal static class PausedAccountsPosting
    {
        internal static bool IsPaused => true;

        internal static void AssignSalesFinancialYear(POSDBMEntities db, string store, int? pos, int? invoice)
        {
            db.Database.ExecuteSqlCommand(@"
UPDATE h SET FinancialYearId = fiscal.YearId
FROM dbo.POS_DayMast h
CROSS APPLY (
    SELECT TOP (1) c.id AS CompanyId
    FROM dbo.POS_AppCompany c
    WHERE c.Store_Code = h.Store_No
    ORDER BY c.id
) company
CROSS APPLY (
    SELECT MIN(y.Id) AS YearId
    FROM dbo.ACC_Period p
    JOIN dbo.ACC_FinancialYear y ON y.CompanyId = p.CompanyId AND y.Id = p.FinancialYearId
    WHERE p.CompanyId = company.CompanyId AND p.IsLocked = 0
      AND TRY_CONVERT(date, CONVERT(char(8), h.Ds_DateNo), 112) BETWEEN p.StartDate AND p.EndDate
      AND TRY_CONVERT(date, CONVERT(char(8), h.Ds_DateNo), 112) BETWEEN y.StartDate AND y.EndDate
    HAVING COUNT(*) = 1
) fiscal
WHERE h.Store_No = @Store AND h.Ds_PosNo = @Pos AND h.Ds_InvoiceNo = @Invoice
  AND h.FinancialYearId IS NULL;",
                new SqlParameter("@Store", store), new SqlParameter("@Pos", System.Data.SqlDbType.Int) { Value = (object)pos ?? System.DBNull.Value },
                new SqlParameter("@Invoice", System.Data.SqlDbType.Int) { Value = (object)invoice ?? System.DBNull.Value });
        }
    }
}
