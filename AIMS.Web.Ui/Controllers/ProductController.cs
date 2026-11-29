using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers
{
    // Operational roles may read the product catalogue. Product maintenance
    // is restricted to the Owner and Manager.
    [Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
    public class ProductController : Controller
    {
        public IActionResult Index()
        {
            return View();
        }

        [Authorize(Roles = "Owner,Manager")]
        public IActionResult Create()
        {
            return View();
        }
    }
}
