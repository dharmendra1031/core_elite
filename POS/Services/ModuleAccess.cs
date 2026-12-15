using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using POS.Models;

namespace POS.Services
{
    [Flags]
    public enum PosModule
    {
        Dashboard = 1,
        TouchPos = 2,
        More = 4,
        MasterFiles = 8,
        Inventory = 16,
        Reports = 32,
        Accounts = 64
    }

    public class PosUserRole
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int Permissions { get; set; }
    }

    public static class ModuleAccess
    {
        public const string AdministratorSessionKey = "BuiltInPosAdministrator";
        public const string UserSessionKey = "AuthenticatedPosUserId";

        public static bool IsAdministrator(HttpContextBase context)
        {
            return context.Session?["UserName"] != null &&
                Equals(context.Session[AdministratorSessionKey], true);
        }

        public static bool Has(HttpContextBase context, PosModule module)
        {
            if (IsAdministrator(context)) return true;
            if (context.Session?["UserName"] == null || !(context.Session[UserSessionKey] is int)) return false;

            var mask = context.Items[typeof(ModuleAccess)] as int?;
            if (!mask.HasValue)
            {
                using (var db = new POSDBMEntities())
                {
                    mask = db.Database.SqlQuery<int>(
                        @"SELECT r.Permissions FROM dbo.POS_Users u
                          INNER JOIN dbo.POS_UserRoles r ON r.Id = u.RoleId
                          WHERE u.id = @userId",
                        new SqlParameter("@userId", context.Session[UserSessionKey])).SingleOrDefault();
                }
                context.Items[typeof(ModuleAccess)] = mask.Value;
            }
            return (mask.Value & (int)module) != 0;
        }

        public static List<PosUserRole> Roles(POSDBMEntities db)
        {
            return db.Database.SqlQuery<PosUserRole>(
                "SELECT Id, Name, Permissions FROM dbo.POS_UserRoles ORDER BY Name").ToList();
        }
    }

    public sealed class ModuleAccessFilter : IAuthorizationFilter
    {
        private static readonly Dictionary<string, PosModule> Modules = new Dictionary<string, PosModule>(StringComparer.OrdinalIgnoreCase)
        {
            { "BusinessDashboard", PosModule.Dashboard },
            { "Sales", PosModule.TouchPos },
            { "POSManage", PosModule.More },
            { "SalesReturn", PosModule.More },
            { "InvoiceReprint", PosModule.More },
            { "Group", PosModule.MasterFiles },
            { "Subgruop", PosModule.MasterFiles },
            { "Supplier", PosModule.MasterFiles },
            { "Customer", PosModule.MasterFiles },
            { "ItemCreation", PosModule.MasterFiles },
            { "StoreItemPrices", PosModule.MasterFiles },
            { "CurrentStock", PosModule.MasterFiles },
            { "PriceChecker", PosModule.MasterFiles },
            { "Country", PosModule.MasterFiles },
            { "Inventory", PosModule.Inventory },
            { "InventoryModule", PosModule.Inventory },
            { "Purchase", PosModule.Inventory },
            { "PurchaseReturn", PosModule.Inventory },
            { "Report", PosModule.Reports },
            { "StockReport", PosModule.Reports },
            { "CustomerStatement", PosModule.Reports },
            { "Accounts", PosModule.Accounts }
        };

        public void OnAuthorization(AuthorizationContext context)
        {
            var controller = context.ActionDescriptor.ControllerDescriptor.ControllerName.ToUpperInvariant();
            var action = context.ActionDescriptor.ActionName.ToUpperInvariant();
            var http = context.HttpContext;
            if (controller == "USER" || controller == "USERROLES" ||
                (controller == "DASHBOARD" && (action == "SAVECOMPANY" || action == "BINDCOMPANY")) ||
                (controller == "HOME" && action == "SAVECOMP"))
            {
                if (ModuleAccess.IsAdministrator(http)) return;
            }
            else if (controller == "DASHBOARD" && (action == "TOUCHXREADING" || action == "TOUCHZREADING"))
            {
                if (ModuleAccess.Has(http, PosModule.Reports)) return;
            }
            else if (controller == "CURRENTSTOCK" && action == "LOOKUP")
            {
                if (ModuleAccess.Has(http, PosModule.MasterFiles) || ModuleAccess.Has(http, PosModule.TouchPos)) return;
            }
            else if (controller == "DASHBOARD")
            {
                if (ModuleAccess.Has(http, PosModule.More)) return;
            }
            else
            {
                PosModule module;
                if (!Modules.TryGetValue(controller, out module) || ModuleAccess.Has(http, module)) return;
            }

            context.Result = http.Session?["UserName"] == null && !http.Request.IsAjaxRequest()
                ? (ActionResult)new RedirectToRouteResult(new System.Web.Routing.RouteValueDictionary(
                    new { controller = "Home", action = "Index" }))
                : new HttpStatusCodeResult(403);
        }
    }
}
