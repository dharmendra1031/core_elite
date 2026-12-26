SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
IF COL_LENGTH(N'dbo.POS_CustomerPayment', N'OpeningBalanceApplied') IS NULL
    ALTER TABLE dbo.POS_CustomerPayment ADD OpeningBalanceApplied decimal(18,3) NOT NULL
        CONSTRAINT DF_POS_CustomerPayment_OpeningBalanceApplied DEFAULT (0),
        CONSTRAINT CK_POS_CustomerPayment_OpeningBalanceApplied CHECK (OpeningBalanceApplied >= 0 AND OpeningBalanceApplied <= Amount);
GO
CREATE OR ALTER VIEW dbo.vw_PosCustomerOpeningDue
AS
SELECT c.id AS CustomerId, c.OpeningBalance AS Total,
       CONVERT(decimal(18,3), ISNULL(p.Paid,0)) AS Paid,
       CONVERT(decimal(18,3), CASE WHEN c.OpeningBalance>ISNULL(p.Paid,0)
           THEN c.OpeningBalance-ISNULL(p.Paid,0) ELSE 0 END) AS Outstanding
FROM dbo.POS_ShareHolder c
OUTER APPLY (
    SELECT CONVERT(decimal(18,3), SUM(r.OpeningBalanceApplied)) AS Paid
    FROM dbo.POS_CustomerPayment r
    WHERE r.CustomerId=c.id AND r.ReversedUtc IS NULL AND r.OpeningBalanceApplied>0
) p
WHERE c.OpeningBalance>0;
GO
