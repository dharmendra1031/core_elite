IF OBJECT_ID(N'dbo.POS_ActiveUserSession', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.POS_ActiveUserSession
    (
        AccountKey nvarchar(40) NOT NULL PRIMARY KEY,
        SessionToken uniqueidentifier NOT NULL,
        ExpiresUtc datetime2(3) NOT NULL
    );
END;
