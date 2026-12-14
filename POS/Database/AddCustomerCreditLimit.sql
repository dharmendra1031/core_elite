-- Run in each POS database before publishing the updated application.
-- NULL preserves existing credit behavior. Zero disallows positive credit sales.
SET XACT_ABORT ON;

IF COL_LENGTH(N'dbo.POS_ShareHolder', N'CreditLimit') IS NULL
    ALTER TABLE dbo.POS_ShareHolder ADD CreditLimit decimal(18,3) NULL
        CONSTRAINT CK_POS_ShareHolder_CreditLimit CHECK (CreditLimit >= 0);
