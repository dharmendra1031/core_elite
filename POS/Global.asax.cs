using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Web;
using System.Web.Mvc;
using System.Web.Optimization;
using System.Web.Routing;

namespace POS
{
    public class MvcApplication : System.Web.HttpApplication
    {
        protected void Application_Start()
        {
            AreaRegistration.RegisterAllAreas();
            FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);
            RouteConfig.RegisterRoutes(RouteTable.Routes);
            BundleConfig.RegisterBundles(BundleTable.Bundles);
        }
        //protected void Application_AcquireRequestState(Object sender, EventArgs e)
        //{
        //    try
        //    {
        //        HttpContext context = HttpContext.Current;
        //        var languageSession = "en";
        //        if (context != null && context.Session != null)
        //        {
        //            languageSession = context.Session["lang"] != null ? context.Session["lang"].ToString() : "en";
        //        }
        //        Thread.CurrentThread.CurrentUICulture = new CultureInfo(languageSession);
        //        Thread.CurrentThread.CurrentCulture = new CultureInfo(languageSession);
        //    }
        //    catch (Exception ex)
        //    {
        //        ex.ToString();
        //    }
        //}

        protected void Application_AcquireRequestState(
      object sender,
      EventArgs e)
        {
            try
            {
                HttpContext context = HttpContext.Current;

                string language = "en";

                if (context != null &&
                    context.Session != null &&
                    context.Session["lang"] != null)
                {
                    language = Convert.ToString(
                        context.Session["lang"]);
                }

                language = (language ?? "en")
                    .Trim()
                    .ToLowerInvariant();

                bool isArabic =
                    language == "arb" ||
                    language == "ar" ||
                    language.StartsWith("ar-");

                // Session token arb ho sakta hai,
                // lekin .NET ki actual Arabic culture "ar" hai.
                CultureInfo culture = CultureInfo.GetCultureInfo(
                    isArabic ? "ar" : "en"
                );

                Thread.CurrentThread.CurrentUICulture = culture;
                Thread.CurrentThread.CurrentCulture = culture;
            }
            catch
            {
                CultureInfo culture =
                    CultureInfo.GetCultureInfo("en");

                Thread.CurrentThread.CurrentUICulture = culture;
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }
    }
}
