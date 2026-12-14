USE [MVC_Elite];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

-- Preview first on the instance that hosts the affected POS.
DECLARE @Apply bit = 0;
DECLARE @Store nvarchar(50) = N'1', @Pos smallint = 101;
DECLARE @Expected TABLE
(
    ShiftNo int PRIMARY KEY,
    InvoiceCount int,
    Cash decimal(28,3),
    Paid decimal(28,3)
);
INSERT @Expected VALUES (1, 876, 321.659, 386.579), (2, 191, 77.263, 86.328);

BEGIN TRY
    BEGIN TRANSACTION;

    SELECT m.Ds_ZNo AS ShiftNo, ISNULL(m.Ds_Cashier, N'') AS Cashier,
           COUNT(m.Ds_InvoiceNo) AS InvoiceCount,
           SUM(CONVERT(decimal(28,3), ISNULL(m.Ds_Cash,0))) AS Cash,
           SUM(CONVERT(decimal(28,3), ISNULL(m.Ds_Cash,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_Knet,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_Visa,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_Master,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_AmEx,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_Coupon,0))
             + CONVERT(decimal(28,3), ISNULL(m.Ds_Link,0))) AS Paid
    INTO #CashierTotals
    FROM dbo.POS_DayMast AS m WITH (HOLDLOCK)
    JOIN @Expected AS e ON e.ShiftNo = m.Ds_ZNo
    WHERE m.Store_No = @Store AND m.Ds_PosNo = @Pos
      AND m.Ds_ZFlag = 1 AND ISNULL(m.Ds_Cancel,0) = 0
    GROUP BY m.Ds_ZNo, ISNULL(m.Ds_Cashier, N'');

    SELECT ShiftNo, SUM(InvoiceCount) AS InvoiceCount, SUM(Cash) AS Cash, SUM(Paid) AS Paid
    INTO #ShiftTotals
    FROM #CashierTotals
    GROUP BY ShiftNo;

    IF EXISTS (
        SELECT 1 FROM @Expected AS e
        LEFT JOIN #ShiftTotals AS t ON t.ShiftNo = e.ShiftNo
        WHERE t.ShiftNo IS NULL OR t.InvoiceCount <> e.InvoiceCount
           OR t.Cash <> e.Cash OR t.Paid <> e.Paid
    )
        THROW 51000, 'Closed invoices differ from the supplied verification results.', 1;

    IF EXISTS (
        SELECT e.ShiftNo FROM @Expected AS e
        LEFT JOIN dbo.POS_DaySummary AS z WITH (UPDLOCK, HOLDLOCK)
          ON z.Ds_RecNo = e.ShiftNo AND z.Store_No = @Store AND z.Ds_PosNo = @Pos
        GROUP BY e.ShiftNo HAVING COUNT(z.Ds_RecNo) <> 1
    )
        THROW 51001, 'Expected one Z summary per shift.', 1;

    IF EXISTS (
        SELECT 1 FROM #CashierTotals AS c
        FULL JOIN (
            SELECT s.Ds_RecNo AS ShiftNo, ISNULL(s.Ds_UserName,N'') AS Cashier,
                   COUNT(*) AS SavedRows, SUM(ISNULL(s.Ds_CountTINV,0)) AS InvoiceCount
            FROM dbo.POS_SalesManSales AS s WITH (UPDLOCK, HOLDLOCK)
            JOIN @Expected AS e ON e.ShiftNo = s.Ds_RecNo
            WHERE s.Store_No = @Store AND s.Ds_PosNo = @Pos
            GROUP BY s.Ds_RecNo, ISNULL(s.Ds_UserName,N'')
        ) AS s ON s.ShiftNo = c.ShiftNo AND s.Cashier = c.Cashier
        WHERE c.ShiftNo IS NULL OR s.ShiftNo IS NULL OR s.SavedRows <> 1
           OR s.InvoiceCount <> c.InvoiceCount
    )
        THROW 51002, 'Saved cashier rows do not match the closed invoices.', 1;

    SELECT t.ShiftNo, t.InvoiceCount, z.Ds_Amount AS SavedCash, t.Cash AS CorrectedCash,
           z.Total_ZAmount AS SavedZTotal, t.Paid AS CorrectedZTotal
    FROM #ShiftTotals AS t
    JOIN dbo.POS_DaySummary AS z ON z.Ds_RecNo = t.ShiftNo
    WHERE z.Store_No = @Store AND z.Ds_PosNo = @Pos
    ORDER BY t.ShiftNo;

    IF @Apply = 1
    BEGIN
        UPDATE s SET Ds_Amount = c.Cash
        FROM dbo.POS_SalesManSales AS s
        JOIN #CashierTotals AS c ON c.ShiftNo = s.Ds_RecNo
                               AND c.Cashier = ISNULL(s.Ds_UserName,N'')
        WHERE s.Store_No = @Store AND s.Ds_PosNo = @Pos;

        UPDATE z SET Ds_Amount = t.Cash, Total_ZAmount = t.Paid
        FROM dbo.POS_DaySummary AS z
        JOIN #ShiftTotals AS t ON t.ShiftNo = z.Ds_RecNo
        WHERE z.Store_No = @Store AND z.Ds_PosNo = @Pos;

        IF EXISTS (
            SELECT 1 FROM dbo.POS_DaySummary AS z
            JOIN #ShiftTotals AS t ON t.ShiftNo = z.Ds_RecNo
            WHERE z.Store_No = @Store AND z.Ds_PosNo = @Pos
              AND (z.Ds_Amount IS NULL OR z.Ds_Amount <> t.Cash
                   OR z.Total_ZAmount IS NULL OR z.Total_ZAmount <> t.Paid)
        )
            THROW 51003, 'Saved shift totals failed verification.', 1;

        DROP TABLE #CashierTotals, #ShiftTotals;
        COMMIT TRANSACTION;
        PRINT 'Z-Reading repair committed.';
    END
    ELSE
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT 'Preview only.';
    END;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
