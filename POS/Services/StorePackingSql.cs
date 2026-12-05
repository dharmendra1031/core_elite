using System.Data;
using System.Data.SqlClient;

namespace POS.Services
{
    internal static class StorePackingSql
    {
        internal const string Join = @"
            LEFT JOIN dbo.POS_ItemPackingStore SP ON SP.ItemId=I.id AND SP.StoreCode=@StoreNo
                AND SP.BarCode=LTRIM(RTRIM(P.BarCode)) COLLATE DATABASE_DEFAULT AND SP.UnitID=P.UnitID";

        internal const string Available = @"(SP.ItemId IS NOT NULL OR NOT EXISTS (
            SELECT 1 FROM dbo.POS_ItemPackingStore A WHERE A.ItemId=I.id
        ))";

        internal const string UnavailableSaleLine = @"
            AND T.Ds_ProdID<>N'0' AND ISNULL(T.Ds_Rate,0)>=0
            AND EXISTS (SELECT 1 FROM dbo.POS_ItemPackingStore A WHERE A.ItemId=I.id)
            AND NOT EXISTS (
                SELECT 1 FROM dbo.POS_ItemPackingStore A
                WHERE A.ItemId=I.id AND A.StoreCode=@StoreNo
                  AND A.BarCode=LTRIM(RTRIM(T.Ds_BarCode)) COLLATE DATABASE_DEFAULT
                  AND A.UnitID=T.UOM_ID
            )";

        internal const string UnavailableCart = @"
            SELECT TOP (1) 1
            FROM dbo.POS_TempDayTran T
            JOIN dbo.POS_ITEM I ON I.Product_No=T.Ds_ProdID
            WHERE T.Store_No=@StoreNo AND T.Ds_PosNo=@pos" + UnavailableSaleLine;

        internal static SqlParameter StoreParameter(string store)
        {
            return new SqlParameter("@StoreNo", SqlDbType.NVarChar, 64) { Value = store };
        }
    }
}
