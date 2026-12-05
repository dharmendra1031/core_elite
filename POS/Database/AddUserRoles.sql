IF OBJECT_ID(N'dbo.POS_UserRoles', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.POS_UserRoles
    (
        Id int IDENTITY PRIMARY KEY,
        Name nvarchar(80) NOT NULL UNIQUE,
        Permissions int NOT NULL CHECK (Permissions BETWEEN 1 AND 127)
    );
END;

IF COL_LENGTH(N'dbo.POS_Users', N'RoleId') IS NULL
BEGIN
    ALTER TABLE dbo.POS_Users ADD RoleId int NULL
        CONSTRAINT FK_POS_Users_POS_UserRoles REFERENCES dbo.POS_UserRoles(Id);
END;
