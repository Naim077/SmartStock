using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class CategoryController : Controller
{
    private readonly ICategoryFacade _categories;
    private readonly IProductFacade _products;

    public CategoryController(ICategoryFacade categories, IProductFacade products)
    {
        _categories = categories;
        _products = products;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, int page = 1)
    {
        var categories = (await _categories.GetCategoriesAsync())
            .OrderBy(x => x.Name)
            .ToList();
        var filteredCategories = categories;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filteredCategories = filteredCategories
                .Where(x => x.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var products = await _products.GetProductsAsync();
        const int pageSize = 15;
        var totalCategories = filteredCategories.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCategories / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        ViewBag.PageCategories = filteredCategories
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();
        ViewBag.Search = search ?? string.Empty;
        ViewBag.TotalCategories = totalCategories;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalCategories,
            Controller = "Category",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string> { ["search"] = search ?? string.Empty }
        };

        return View(new CategoryIndexViewModel
        {
            Categories = categories,
            ProductCounts = products
                .GroupBy(x => x.CategoryId)
                .ToDictionary(x => x.Key, x => x.Count())
        });
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadParentOptionsAsync();
        return View(new CategoryFormViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CategoryFormViewModel model)
    {
        ModelState.Remove(nameof(model.CategoryId));
        await ValidateCategoryAsync(model, editingId: null);

        if (!ModelState.IsValid)
        {
            await LoadParentOptionsAsync();
            return View(model);
        }

        await _categories.AddCategoryAsync(new Category
        {
            Name = model.Name.Trim(),
            NormalizedName = Normalize(model.Name),
            ParentCategoryId = model.ParentCategoryId
        });

        TempData["SuccessMessage"] = "Category created.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var category = await _categories.GetCategoryByIdAsync(id);
        if (category == null)
            return NotFound();

        await LoadParentOptionsAsync(id);
        return View(new CategoryFormViewModel
        {
            CategoryId = id,
            Name = category.Name,
            ParentCategoryId = category.ParentCategoryId
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, CategoryFormViewModel model)
    {
        if (id != model.CategoryId)
            return BadRequest();

        var category = await _categories.GetCategoryByIdAsync(id);
        if (category == null)
            return NotFound();

        ModelState.Remove(nameof(model.CategoryId));
        await ValidateCategoryAsync(model, editingId: id);

        if (!ModelState.IsValid)
        {
            await LoadParentOptionsAsync(id);
            return View(model);
        }

        category.Name = model.Name.Trim();
        category.NormalizedName = Normalize(model.Name);
        category.ParentCategoryId = model.ParentCategoryId;

        if (!await _categories.UpdateCategoryAsync(category))
            return NotFound();

        TempData["SuccessMessage"] = "Category updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id)
    {
        var category = await _categories.GetCategoryByIdAsync(id);
        if (category == null)
            return NotFound();

        var allCategories = await _categories.GetCategoriesAsync();
        var products = await _products.GetProductsAsync();

        if (products.Any(x => x.CategoryId == id) || allCategories.Any(x => x.ParentCategoryId == id))
        {
            TempData["ErrorMessage"] = "Reassign products and child categories before deleting this category.";
            return RedirectToAction(nameof(Index));
        }

        await _categories.DeleteCategoryAsync(id);
        TempData["SuccessMessage"] = "Category deleted.";
        return RedirectToAction(nameof(Index));
    }

    private async Task ValidateCategoryAsync(CategoryFormViewModel model, long? editingId)
    {
        if (string.IsNullOrWhiteSpace(model.Name))
            ModelState.AddModelError(nameof(model.Name), "Category name is required.");

        var allCategories = await _categories.GetCategoriesAsync();
        var normalized = Normalize(model.Name);

        if (normalized.Length > 0 &&
            allCategories.Any(x => x.CategoryId != editingId && Normalize(x.Name) == normalized))
        {
            ModelState.AddModelError(nameof(model.Name), "This category name already exists.");
        }

        if (!model.ParentCategoryId.HasValue)
            return;

        if (!allCategories.Any(x => x.CategoryId == model.ParentCategoryId))
        {
            ModelState.AddModelError(nameof(model.ParentCategoryId), "Select an existing parent.");
            return;
        }

        var currentId = model.ParentCategoryId;
        var visited = new HashSet<long>();

        while (currentId.HasValue && visited.Add(currentId.Value))
        {
            if (editingId.HasValue && currentId == editingId)
            {
                ModelState.AddModelError(
                    nameof(model.ParentCategoryId),
                    "A category cannot be its own parent or a descendant.");
                break;
            }

            currentId = allCategories.FirstOrDefault(x => x.CategoryId == currentId)?.ParentCategoryId;
        }
    }

    private async Task LoadParentOptionsAsync(long? exceptId = null)
    {
        ViewBag.ParentCategories = (await _categories.GetCategoriesAsync())
            .Where(x => x.CategoryId != exceptId)
            .OrderBy(x => x.Name)
            .ToList();
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
}
