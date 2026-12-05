using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;

namespace POS
{
    public class RouteConfig
    {
        public static void RegisterRoutes(RouteCollection routes)
        {
            routes.IgnoreRoute("{resource}.axd/{*pathInfo}");

            routes.MapRoute(
                name: "EcommerceStockApi",
                url: "api/ecommerce/stock",
                defaults: new { controller = "EcommerceStock", action = "Index" }
            );

            routes.MapRoute(
               name: "POSManageCommands",
               url: "POSManageCommand/{action}/{id}",
               defaults: new { controller = "Dashboard", id = UrlParameter.Optional }
           );
            var defaultRoute = routes.MapRoute(
                name: "Default",
                url: "{controller}/{action}/{id}",
                defaults: new { controller = "Home", action = "Index", id = UrlParameter.Optional }
            );
            defaultRoute.RouteHandler = new CatalogReadOnlyRouteHandler();
        }
    }
    internal sealed class CatalogReadOnlyRouteHandler : MvcRouteHandler
    {
        protected override System.Web.SessionState.SessionStateBehavior GetSessionStateBehavior(RequestContext requestContext)
        {
            var controller = Convert.ToString(requestContext.RouteData.Values["controller"]);
            var action = Convert.ToString(requestContext.RouteData.Values["action"]);

            if (string.Equals(requestContext.HttpContext.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(controller, "Sales", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(action, "ProductGrid", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action, "ExactProductCode", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action, "ItemSearch", StringComparison.OrdinalIgnoreCase)))
            {
                return System.Web.SessionState.SessionStateBehavior.ReadOnly;
            }

            return base.GetSessionStateBehavior(requestContext);
        }
    }
}
