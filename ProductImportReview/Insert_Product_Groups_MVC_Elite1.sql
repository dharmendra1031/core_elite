-- Categories from Products.xlsx: Point of Sale Category.
-- Missing POS categories and the source Product Category hierarchy are excluded.
USE [MVC_Elite1];
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @Categories TABLE(Name nvarchar(255) NOT NULL);
INSERT @Categories(Name) VALUES
(N'Appliances & Accessories'),
(N'Baby'),
(N'bakery'),
(N'Candy & Gum'),
(N'Chairs'),
(N'Charcoal'),
(N'Cheese'),
(N'Chocolate & snaks'),
(N'Cleaning'),
(N'Dairy & eggs'),
(N'Desks'),
(N'Disposable'),
(N'Fruits & vegetables'),
(N'Grocery'),
(N'Ice cream'),
(N'Juices & Drinks'),
(N'Medications & First Aid'),
(N'Misc'),
(N'Noodles & Soups'),
(N'Personal care'),
(N'Pets'),
(N'Ready foods'),
(N'Shisha & Vape'),
(N'Stationary & toys'),
(N'Tea & Coffee'),
(N'Water');
DECLARE @LastCode int;
SELECT @LastCode=ISNULL(MAX(GROUP_CODE),0) FROM dbo.POS_GROUP WITH (UPDLOCK,HOLDLOCK);
INSERT dbo.POS_GROUP(GROUP_CODE,GROUP_NAME_ENG,GROUP_NAME_Arb)
SELECT @LastCode+ROW_NUMBER() OVER(ORDER BY c.Name),c.Name,c.Name
FROM @Categories c
WHERE NOT EXISTS(SELECT 1 FROM dbo.POS_GROUP g
 WHERE LOWER(LTRIM(RTRIM(g.GROUP_NAME_ENG)))=LOWER(c.Name)
    OR LOWER(LTRIM(RTRIM(g.GROUP_NAME_Arb)))=LOWER(c.Name));
SELECT @@ROWCOUNT AS InsertedGroups;
COMMIT TRANSACTION;
