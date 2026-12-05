using System.Collections.Generic;
using System.Web.Mvc;

namespace POS.Models
{
    public class StoreItemPricesPage
    {
        public string Store { get; set; }
        public List<SelectListItem> Stores { get; set; }
        public string NameFilter { get; set; }
        public string CodeFilter { get; set; }
        public string BarcodeFilter { get; set; }
        public bool Arabic { get; set; }
        public int Page { get; set; }
        public int FirstRowNumber { get; set; }
        public bool HasNext { get; set; }
        public List<StoreItemPriceRow> Rows { get; set; } = new List<StoreItemPriceRow>();
    }

    public class StoreItemPriceRow
    {
        public int ItemId { get; set; }
        public string BarCode { get; set; }
        public string Product_No { get; set; }
        public int UnitID { get; set; }
        public string Product_NameEng { get; set; }
        public string Product_NameArb { get; set; }
        public string UnitEn { get; set; }
        public string UnitAr { get; set; }
        public int? Packing { get; set; }
        public decimal BasePrice { get; set; }
        public decimal? SalePriceOverride { get; set; }
    }
}
