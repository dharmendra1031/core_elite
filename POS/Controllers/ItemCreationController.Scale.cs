using System;
using System.Diagnostics;
using System.Linq;
using System.Web.Mvc;
using POS.Services;

namespace RestroWeb.Controllers
{
    public partial class ItemCreationController
    {
        private string ScaleOwner
        {
            get { return Session.SessionID + "|" + Convert.ToString(Session[ModuleAccess.UserSessionKey])
                + "|" + Convert.ToString(Session["UserName"]) + "|" + ItemLoginStore; }
        }

        private bool CanTransferScaleItems()
        {
            // Existing Master Files authorization remains enforced by ModuleAccessFilter.
            return Session["UserName"] != null && ModuleAccess.Has(HttpContext, PosModule.MasterFiles)
                && !string.IsNullOrWhiteSpace(ItemLoginStore);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SendItemsToScale(string scaleIp, string requestId)
        {
            if (!CanTransferScaleItems()) return new HttpStatusCodeResult(403);
            try
            {
                Guid id;
                if (!Guid.TryParseExact(requestId, "N", out id))
                    return Json(new { success = false, message = "Invalid transfer request ID." });
                requestId = id.ToString("N");
                var existing = ScaleItemTransfer.Status(ScaleOwner, requestId);
                if (existing != null) return Json(new { success = true, job = existing });
                string store = ItemLoginStore;
                if (!db.POS_Stores_definition.Any(x => x.Store_Code != null && x.Store_Code.Trim() == store))
                    return Json(new { success = false, message = "Invalid login store." });
                var profile = ScaleItemTransfer.GetProfile(store, scaleIp, Server.MapPath("~/App_Data/ScaleSdk"));
                var data = ScaleItemTransfer.Prepare(ScaleItemTransfer.ReadItems(db, store), profile);
                return Json(new { success = true, job = ScaleItemTransfer.Start(ScaleOwner, requestId, profile, data) });
            }
            catch (ScaleItemTransfer.Validation ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                Trace.TraceError("ItemCreation scale start: {0}", ex);
                return Json(new { success = false, message = "Unable to prepare scale transfer. Check server logs and database setup." });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult ScaleTransferStatus(string jobId)
        {
            if (!CanTransferScaleItems()) return new HttpStatusCodeResult(403);
            var job = ScaleItemTransfer.Status(ScaleOwner, jobId);
            return Json(new { success = job != null, job,
                message = job == null ? "Transfer status no longer available. Verify the scale before starting again." : "" });
        }
    }
}
