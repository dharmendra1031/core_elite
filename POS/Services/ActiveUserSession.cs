using System;
using System.Data.SqlClient;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using System.Web.Security;
using POS.Models;

namespace POS.Services
{
    public sealed class ActiveUserSession
    {
        public const string SessionKey = "POSActiveUserSession";
        private const int RefreshMinutes = 1;

        private ActiveUserSession(string accountKey)
        {
            AccountKey = accountKey;
            Token = Guid.NewGuid();
        }

        public string AccountKey { get; }
        private Guid Token { get; }
        private DateTime RefreshAfterUtc { get; set; }

        public static ActiveUserSession Claim(POSDBMEntities db, HttpSessionStateBase session, string accountKey)
        {
            var current = session[SessionKey] as ActiveUserSession;
            var lease = current?.AccountKey == accountKey ? current : new ActiveUserSession(accountKey);
            using (var transaction = db.Database.BeginTransaction())
            {
                db.Database.ExecuteSqlCommand(@"
DECLARE @Expiry datetime2(3) = DATEADD(minute, @Minutes, SYSUTCDATETIME());
UPDATE dbo.POS_ActiveUserSession WITH (UPDLOCK, SERIALIZABLE)
SET SessionToken = @Token, ExpiresUtc = @Expiry
WHERE AccountKey = @Account;
IF @@ROWCOUNT = 0
    INSERT dbo.POS_ActiveUserSession (AccountKey, SessionToken, ExpiresUtc)
    VALUES (@Account, @Token, @Expiry);", lease.Parameters(session.Timeout));
                transaction.Commit();
            }

            lease.RefreshAfterUtc = DateTime.UtcNow.AddMinutes(RefreshMinutes);
            return lease;
        }

        public void Attach(POSDBMEntities db, HttpSessionStateBase session)
        {
            var previous = session[SessionKey] as ActiveUserSession;
            if (previous != null && previous.Token != Token)
                previous.Release(db);
            session[SessionKey] = this;
        }

        public bool IsCurrent(HttpSessionStateBase session)
        {
            var now = DateTime.UtcNow;
            bool refresh = now >= RefreshAfterUtc;

            using (var db = new POSDBMEntities())
            {
                var parameters = Parameters(session.Timeout);
                int current = refresh
                    ? db.Database.SqlQuery<int>(@"
DECLARE @Now datetime2(3) = SYSUTCDATETIME();
UPDATE dbo.POS_ActiveUserSession SET ExpiresUtc = DATEADD(minute, @Minutes, @Now)
WHERE AccountKey = @Account AND SessionToken = @Token AND ExpiresUtc > @Now;
SELECT @@ROWCOUNT;", parameters).Single()
                    : db.Database.SqlQuery<int>(@"
SELECT COUNT(*) FROM dbo.POS_ActiveUserSession
WHERE AccountKey = @Account AND SessionToken = @Token AND ExpiresUtc > SYSUTCDATETIME();",
                        parameters[0], parameters[1]).Single();
                if (current != 1) return false;
            }

            if (refresh) RefreshAfterUtc = now.AddMinutes(RefreshMinutes);
            return true;
        }

        public void Release(POSDBMEntities db)
        {
            db.Database.ExecuteSqlCommand(
                "DELETE dbo.POS_ActiveUserSession WHERE AccountKey = @Account AND SessionToken = @Token;",
                new SqlParameter("@Account", AccountKey), new SqlParameter("@Token", Token));
        }

        private SqlParameter[] Parameters(int timeout)
        {
            return new[]
            {
                new SqlParameter("@Account", System.Data.SqlDbType.NVarChar, 40) { Value = AccountKey },
                new SqlParameter("@Token", Token),
                // Allow for activity between database refreshes.
                new SqlParameter("@Minutes", timeout + RefreshMinutes)
            };
        }
    }

    public sealed class ActiveUserSessionFilter : FilterAttribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationContext context)
        {
            var http = context.HttpContext;
            var session = http.Session;
            if (session?["UserName"] == null) return;

            var lease = session[ActiveUserSession.SessionKey] as ActiveUserSession;
            if (lease != null && lease.IsCurrent(session)) return;

            session.Remove(ActiveUserSession.SessionKey);
            session.Remove("UserName");
            session["userid"] = "";
            session.Remove("usertype");
            session.Remove(ModuleAccess.AdministratorSessionKey);
            session.Remove(ModuleAccess.UserSessionKey);
            http.Response.Cookies.Add(new HttpCookie("Cookie1", "") { Expires = DateTime.Now.AddYears(-1) });
            FormsAuthentication.SignOut();

            if (context.ActionDescriptor.ControllerDescriptor.ControllerName == "Home" &&
                (context.ActionDescriptor.ActionName == "Index" || context.ActionDescriptor.ActionName == "Login"))
                return;

            context.Result = http.Request.IsAjaxRequest() || http.Request.HttpMethod != "GET"
                ? (ActionResult)new HttpStatusCodeResult(401)
                : new RedirectToRouteResult(new RouteValueDictionary(new { controller = "Home", action = "Index" }));
        }
    }
}
