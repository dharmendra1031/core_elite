using System.Data.SqlClient;
using System.Linq;
using System.Web.Mvc;
using POS.Models;
using POS.Services;

namespace POS.Controllers
{
    public class UserRolesController : Controller
    {
        [HttpGet]
        public ActionResult Index(int? id)
        {
            using (var db = new POSDBMEntities())
            {
                var roles = ModuleAccess.Roles(db);
                var role = roles.SingleOrDefault(item => item.Id == id);
                if (id.HasValue && role == null) return HttpNotFound();
                ViewBag.Roles = roles;
                return View(role ?? new PosUserRole());
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Index(int id, string name, int[] modules)
        {
            using (var db = new POSDBMEntities())
            {
                var role = new PosUserRole { Id = id, Name = (name ?? "").Trim() };
                var requested = modules ?? new int[0];
                var validModules = System.Enum.GetValues(typeof(PosModule)).Cast<PosModule>().Select(module => (int)module);
                role.Permissions = requested.Aggregate(0, (mask, module) => mask | module);
                if (role.Name.Length == 0 || role.Name.Length > 80)
                    ModelState.AddModelError("name", "Enter a role name of up to 80 characters.");
                if (role.Permissions == 0 || requested.Except(validModules).Any())
                    ModelState.AddModelError("modules", "Select at least one valid module.");

                if (ModelState.IsValid)
                {
                    try
                    {
                        var rows = db.Database.ExecuteSqlCommand(id == 0
                            ? "INSERT dbo.POS_UserRoles (Name, Permissions) VALUES (@name, @permissions)"
                            : "UPDATE dbo.POS_UserRoles SET Name = @name, Permissions = @permissions WHERE Id = @id",
                            new SqlParameter("@name", role.Name), new SqlParameter("@permissions", role.Permissions),
                            new SqlParameter("@id", id));
                        if (rows == 0) return HttpNotFound();
                        TempData["RoleSaved"] = true;
                        return RedirectToAction("Index");
                    }
                    catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                    {
                        ModelState.AddModelError("name", "A role with this name already exists.");
                    }
                }

                ViewBag.Roles = ModuleAccess.Roles(db);
                return View(role);
            }
        }
    }
}
