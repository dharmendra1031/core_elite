using POS.Middleware;
using System.Web;
using System.Web.Mvc;

namespace POS
{
    public class FilterConfig
    {
        public static void RegisterGlobalFilters(GlobalFilterCollection filters)
        {
            filters.Add(new HandleErrorAttribute());
            filters.Add(new POS.Services.ActiveUserSessionFilter { Order = 0 });
            filters.Add(new POS.Services.ModuleAccessFilter(), 1);
           // filters.Add(new LicenseFilter()); // ✅ ADD THIS
        }
    }
}
