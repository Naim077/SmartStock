using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class CategoryController : Controller
{
    private readonly ICategoryFacade _categories; private readonly IProductFacade _products;
    public CategoryController(ICategoryFacade categories, IProductFacade products) { _categories = categories; _products = products; }
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var c = await _categories.GetCategoriesAsync(); var p = await _products.GetProductsAsync();
        return View(new CategoryIndexViewModel { Categories = c.OrderBy(x => x.Name).ToList(), ProductCounts = p.GroupBy(x => x.CategoryId).ToDictionary(x => x.Key, x => x.Count()) });
    }
    [HttpGet] public async Task<IActionResult> Create() { await Parents(); return View(new CategoryFormViewModel()); }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CategoryFormViewModel m)
    {
        ModelState.Remove(nameof(m.CategoryId)); await Validate(m, null); if (!ModelState.IsValid) { await Parents(); return View(m); }
        await _categories.AddCategoryAsync(new Category { Name = m.Name.Trim(), NormalizedName = Norm(m.Name), ParentCategoryId = m.ParentCategoryId });
        TempData["SuccessMessage"] = "Category created."; return RedirectToAction(nameof(Index));
    }
    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var c = await _categories.GetCategoryByIdAsync(id); if (c == null) return NotFound(); await Parents(id);
        return View(new CategoryFormViewModel { CategoryId = id, Name = c.Name, ParentCategoryId = c.ParentCategoryId });
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, CategoryFormViewModel m)
    {
        if (id != m.CategoryId) return BadRequest(); var c = await _categories.GetCategoryByIdAsync(id); if (c == null) return NotFound();
        ModelState.Remove(nameof(m.CategoryId)); await Validate(m, id); if (!ModelState.IsValid) { await Parents(id); return View(m); }
        c.Name = m.Name.Trim(); c.NormalizedName = Norm(m.Name); c.ParentCategoryId = m.ParentCategoryId; await _categories.UpdateCategoryAsync(c);
        TempData["SuccessMessage"] = "Category updated."; return RedirectToAction(nameof(Index));
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id)
    {
        var c = await _categories.GetCategoryByIdAsync(id); if (c == null) return NotFound();
        var all = await _categories.GetCategoriesAsync(); var products = await _products.GetProductsAsync();
        if (products.Any(x => x.CategoryId == id) || all.Any(x => x.ParentCategoryId == id)) { TempData["ErrorMessage"] = "Reassign products and child categories before deleting this category."; return RedirectToAction(nameof(Index)); }
        await _categories.DeleteCategoryAsync(id); TempData["SuccessMessage"] = "Category deleted."; return RedirectToAction(nameof(Index));
    }
    private async Task Validate(CategoryFormViewModel m, long? editing)
    {
        var all = await _categories.GetCategoriesAsync(); var n = Norm(m.Name);
        if (all.Any(x => x.CategoryId != editing && Norm(x.Name) == n)) ModelState.AddModelError(nameof(m.Name), "This category name already exists.");
        if (m.ParentCategoryId.HasValue)
        {
            if (!all.Any(x => x.CategoryId == m.ParentCategoryId)) ModelState.AddModelError(nameof(m.ParentCategoryId), "Select an existing parent.");
            else
            {
                var id = m.ParentCategoryId; var visited = new HashSet<long>(); while (id.HasValue && visited.Add(id.Value))
                {
                    if (editing.HasValue && id == editing) { ModelState.AddModelError(nameof(m.ParentCategoryId), "A category cannot be its own parent or a descendant."); break; }
                    id = all.FirstOrDefault(x => x.CategoryId == id)?.ParentCategoryId;
                }
            }
        }
    }
    private async Task Parents(long? except = null) { ViewBag.ParentCategories = (await _categories.GetCategoriesAsync()).Where(x => x.CategoryId != except).OrderBy(x => x.Name).ToList(); }
    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
}