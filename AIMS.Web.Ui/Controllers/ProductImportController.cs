using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public sealed class ProductImportController : Controller
{
    private const long MaximumFileBytes = 2 * 1024 * 1024;
    private const int MaximumRows = 1000;
    private const string ImportKind = "ProductCatalog";
    private static readonly string[] RequiredHeaders =
    {
        "SKU", "Name", "CategoryId", "BaseUnit", "SellingUnitPrice", "DefaultPurchaseUnitCost"
    };

    private readonly ApplicationDbContext _db;
    private readonly IProductFacade _products;
    private readonly ICategoryFacade _categories;
    private readonly ISupplierFacade _suppliers;
    private readonly IImportBatchFacade _imports;

    public ProductImportController(
        ApplicationDbContext db,
        IProductFacade products,
        ICategoryFacade categories,
        ISupplierFacade suppliers,
        IImportBatchFacade imports)
    {
        _db = db;
        _products = products;
        _categories = categories;
        _suppliers = suppliers;
        _imports = imports;
    }

    [HttpGet]
    public async Task<IActionResult> Index(int page = 1)
    {
        var query = _db.ImportBatches.AsNoTracking()
            .Where(x => x.ImportKind == ImportKind)
            .OrderByDescending(x => x.CreatedUtc);
        var totalBatches = await query.CountAsync();
        const int pageSize = 15;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalBatches / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var batches = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new ProductImportBatchRowViewModel
            {
                ImportBatchId = x.ImportBatchId,
                SourceName = x.SourceName,
                SourceRowCount = x.SourceRowCount,
                ValidationStatus = x.ValidationStatus,
                CreatedUtc = x.CreatedUtc,
                ConfirmedUtc = x.ConfirmedUtc
            })
            .ToListAsync();

        ViewBag.TotalBatches = totalBatches;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalBatches,
            Controller = "ProductImport",
            Action = nameof(Index)
        };
        return View(new ProductImportIndexViewModel { Batches = batches });
    }

    [HttpGet]
    public IActionResult SampleCsv()
    {
        const string csv =
            "SKU,Name,Barcode,CategoryId,BaseUnit,SellingUnitPrice,DefaultPurchaseUnitCost,ManualReorderPoint,QuantityScale,QuantityIncrement,PackQuantity,MinimumOrderQuantity,PreferredSupplierId,ExpiryTracked,ImageAssetReference\r\n" +
            "MED-PAR-0001,Paracetamol 500mg,2000000000015,1,box,120.00,85.00,10,0,,1,1,,false,\r\n";

        return File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "smartstock-product-import-template.csv");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaximumFileBytes)]
    public async Task<IActionResult> Preview(IFormFile? file)
    {
        if (file == null || file.Length == 0)
        {
            TempData["ErrorMessage"] = "Choose a CSV file to preview.";
            return RedirectToAction(nameof(Index));
        }

        if (file.Length > MaximumFileBytes)
        {
            TempData["ErrorMessage"] = "The maximum CSV upload size is 2 MB.";
            return RedirectToAction(nameof(Index));
        }

        if (!string.Equals(Path.GetExtension(file.FileName), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Only .csv files are supported.";
            return RedirectToAction(nameof(Index));
        }

        byte[] bytes;
        await using (var stream = new MemoryStream())
        {
            await file.CopyToAsync(stream);
            bytes = stream.ToArray();
        }

        var sourceHash = SHA256.HashData(bytes);
        var existingBatch = await _db.ImportBatches.AsNoTracking()
            .Where(x => x.ImportKind == ImportKind && x.ContentHash == sourceHash)
            .OrderByDescending(x => x.CreatedUtc)
            .FirstOrDefaultAsync();
        if (existingBatch?.ValidationStatus == "Confirmed")
        {
            TempData["ErrorMessage"] = $"This exact CSV was already imported in batch #{existingBatch.ImportBatchId}. Duplicate import is blocked.";
            return RedirectToAction(nameof(Preview), new { id = existingBatch.ImportBatchId });
        }

        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var categories = await _categories.GetCategoriesAsync();
        var suppliers = (await _suppliers.GetSuppliersAsync()).Where(x => x.IsActive).ToList();
        var existingProducts = await _products.GetProductsAsync();
        var report = BuildReport(text, categories, suppliers, existingProducts);

        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        var batch = new ImportBatch
        {
            ImportKind = ImportKind,
            SourceName = Path.GetFileName(file.FileName).Length > 180
                ? Path.GetFileName(file.FileName)[..180]
                : Path.GetFileName(file.FileName),
            ContentHash = sourceHash,
            SourceRowCount = report.Rows.Count,
            ValidationStatus = report.Rows.Count > 0 && !report.HasFatalError && report.Rows.All(x => x.Errors.Count == 0)
                ? "Ready"
                : "Invalid",
            ValidationReportJson = JsonSerializer.Serialize(report),
            CreatedByUserId = actor,
            CreatedUtc = DateTime.UtcNow
        };

        await _imports.AddImportBatchAsync(batch);
        TempData[batch.ValidationStatus == "Ready" ? "SuccessMessage" : "ErrorMessage"] =
            batch.ValidationStatus == "Ready"
                ? $"Preview ready. {report.Rows.Count} products passed validation; no products have been created yet."
                : "The preview contains validation errors. Correct the CSV and upload it again; no products have been created.";

        return RedirectToAction(nameof(PreviewBatch), new { id = batch.ImportBatchId });
    }

    [HttpGet]
    public async Task<IActionResult> PreviewBatch(long id)
    {
        var batch = await _imports.GetImportBatchByIdAsync(id);
        if (batch == null || batch.ImportKind != ImportKind)
            return NotFound();

        var report = DeserializeReport(batch.ValidationReportJson);
        if (report == null)
            return Conflict("The saved import preview is unreadable. Create a new preview from the original CSV.");

        return View("Preview", ToPreviewViewModel(batch, report));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(long id)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var batch = await _db.ImportBatches.FromSqlInterpolated(
                $"SELECT * FROM [ss].[ImportBatch] WITH (UPDLOCK, HOLDLOCK) WHERE [ImportBatchId] = {id}")
                .SingleOrDefaultAsync();

            if (batch == null || batch.ImportKind != ImportKind)
            {
                await transaction.RollbackAsync();
                return NotFound();
            }

            if (batch.ValidationStatus == "Confirmed")
            {
                await transaction.CommitAsync();
                TempData["InfoMessage"] = $"Import batch #{id} was already confirmed.";
                return RedirectToAction(nameof(PreviewBatch), new { id });
            }

            if (batch.ValidationStatus != "Ready" || batch.ConfirmedByUserId.HasValue)
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "Only a Ready product import preview can be confirmed.";
                return RedirectToAction(nameof(PreviewBatch), new { id });
            }

            var report = DeserializeReport(batch.ValidationReportJson);
            if (report == null || report.HasFatalError || report.Rows.Count == 0 ||
                report.Rows.Count != batch.SourceRowCount ||
                report.Rows.Any(x => x.Errors.Count > 0))
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "The saved import preview failed its integrity checks. Preview the source file again.";
                return RedirectToAction(nameof(PreviewBatch), new { id });
            }

            var categoryIds = (await _categories.GetCategoriesAsync()).Select(x => x.CategoryId).ToHashSet();
            var activeSupplierIds = (await _suppliers.GetSuppliersAsync())
                .Where(x => x.IsActive).Select(x => x.SupplierId).ToHashSet();
            var existingProducts = await _products.GetProductsAsync();
            var validationErrors = ValidateAgainstCurrentCatalog(report.Rows, categoryIds, activeSupplierIds, existingProducts);
            if (validationErrors.Count > 0)
            {
                report.Summary = "The catalogue changed after this preview. Review the new conflicts and upload a fresh CSV.";
                report.Rows.First().Errors.AddRange(validationErrors);
                batch.ValidationStatus = "Stale";
                batch.ValidationReportJson = JsonSerializer.Serialize(report);
                await _db.SaveChangesAsync();
                await transaction.CommitAsync();
                TempData["ErrorMessage"] = "The catalogue changed after preview. No products were imported.";
                return RedirectToAction(nameof(PreviewBatch), new { id });
            }

            var requestKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{actor}|product-catalog-import|{id}"));
            var requestKey = new Guid(requestKeyBytes.AsSpan(0, 16));
            var payloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{id}|{Convert.ToHexString(batch.ContentHash)}|{batch.SourceRowCount}"));

            var existingRequest = await _db.IdempotencyRequests.FromSqlInterpolated(
                $"SELECT * FROM [ss].[IdempotencyRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [ActorUserId] = {actor} AND [Operation] = {"catalog.import.confirm"} AND [RequestKey] = {requestKey}")
                .SingleOrDefaultAsync();

            if (existingRequest != null)
            {
                if (existingRequest.RequestStatus == "Completed")
                {
                    await transaction.CommitAsync();
                    return RedirectToAction(nameof(PreviewBatch), new { id });
                }

                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "A previous confirmation request is still processing.";
                return RedirectToAction(nameof(PreviewBatch), new { id });
            }

            var request = new IdempotencyRequest
            {
                ActorUserId = actor,
                Operation = "catalog.import.confirm",
                RequestKey = requestKey,
                PayloadHash = payloadHash,
                RequestStatus = "InProgress",
                CreatedUtc = DateTime.UtcNow
            };
            _db.IdempotencyRequests.Add(request);
            await _db.SaveChangesAsync();

            var now = DateTime.UtcNow;
            var products = report.Rows.Select(row => new Product
            {
                Name = row.Name.Trim(),
                Sku = row.Sku.Trim(),
                NormalizedSku = Normalize(row.Sku),
                Barcode = Clean(row.Barcode),
                NormalizedBarcode = NormalizeOptional(row.Barcode),
                CategoryId = row.CategoryId,
                PreferredSupplierId = row.PreferredSupplierId,
                BaseUnit = row.BaseUnit.Trim(),
                QuantityScale = row.QuantityScale,
                QuantityIncrement = row.QuantityScale == 0 ? null : row.QuantityIncrement,
                SellingUnitPrice = row.SellingUnitPrice,
                DefaultPurchaseUnitCost = row.DefaultPurchaseUnitCost,
                ReorderMode = "Manual",
                ManualReorderPoint = row.ManualReorderPoint,
                PackQuantity = row.PackQuantity,
                MinimumOrderQuantity = row.MinimumOrderQuantity,
                ExpiryTracked = row.ExpiryTracked,
                ImageAssetReference = Clean(row.ImageAssetReference),
                IsActive = true,
                ActivatedUtc = now
            }).ToList();

            await _products.AddProductsAsync(products);

            batch.ValidationStatus = "Confirmed";
            batch.ConfirmedByUserId = actor;
            batch.ConfirmedUtc = now;
            batch.RequestId = request.RequestId;
            request.RequestStatus = "Completed";
            request.CompletedUtc = now;
            request.ResultJson = JsonSerializer.Serialize(new
            {
                ImportBatchId = batch.ImportBatchId,
                ImportedProducts = products.Count
            });

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = $"Imported {products.Count} products successfully. Existing stock quantities were not changed.";
            return RedirectToAction(nameof(PreviewBatch), new { id });
        }
        catch
        {
            await transaction.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "The import could not be committed. No products were added.";
            return RedirectToAction(nameof(PreviewBatch), new { id });
        }
    }

    private ProductImportReport BuildReport(
        string text,
        IReadOnlyCollection<Category> categories,
        IReadOnlyCollection<Supplier> suppliers,
        IReadOnlyCollection<Product> existingProducts)
    {
        var report = new ProductImportReport();
        List<List<string>> records;
        try
        {
            records = ParseCsv(text);
        }
        catch (FormatException exception)
        {
            report.Summary = exception.Message;
            report.HasFatalError = true;
            return report;
        }

        if (records.Count < 2)
        {
            report.Summary = "The CSV must contain a header and at least one product row.";
            return report;
        }

        var headers = records[0].Select(x => x.Trim()).ToList();
        var headerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < headers.Count; index++)
        {
            if (!string.IsNullOrWhiteSpace(headers[index]) && !headerMap.TryAdd(headers[index], index))
            {
                report.Summary = $"Duplicate header '{headers[index]}' was found.";
                report.HasFatalError = true;
            }
        }

        var missing = RequiredHeaders.Where(x => !headerMap.ContainsKey(x)).ToList();
        if (missing.Count > 0)
        {
            report.Summary = $"Required columns missing: {string.Join(", ", missing)}.";
            report.HasFatalError = true;
            return report;
        }

        var categoryIds = categories.Select(x => x.CategoryId).ToHashSet();
        var supplierIds = suppliers.Select(x => x.SupplierId).ToHashSet();
        var existingSkus = existingProducts.Select(x => Normalize(x.Sku)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingBarcodes = existingProducts.Select(x => NormalizeOptional(x.Barcode))
            .Where(x => x != null).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var importedSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var importedBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dataRecords = records.Skip(1).Where(row => row.Any(value => !string.IsNullOrWhiteSpace(value))).ToList();
        if (dataRecords.Count > MaximumRows)
        {
            report.Summary = $"A maximum of {MaximumRows} products can be imported in one batch.";
            report.HasFatalError = true;
            return report;
        }

        for (var index = 0; index < dataRecords.Count; index++)
        {
            var fields = dataRecords[index];
            var row = new ProductImportPreviewRowViewModel { RowNumber = index + 2 };

            string Get(string name)
            {
                if (!headerMap.TryGetValue(name, out var column) || column >= fields.Count)
                    return string.Empty;
                return fields[column].Trim();
            }

            row.Sku = Get("SKU");
            row.Name = Get("Name");
            row.Barcode = Clean(Get("Barcode"));
            row.BaseUnit = Get("BaseUnit");
            row.ImageAssetReference = Clean(Get("ImageAssetReference"));
            if (!TryParseBoolean(Get("ExpiryTracked"), out var expiryTracked))
                row.Errors.Add("ExpiryTracked must be true/false, yes/no or 1/0.");
            row.ExpiryTracked = expiryTracked;

            if (!long.TryParse(Get("CategoryId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var categoryId))
                row.Errors.Add("CategoryId must be a valid integer.");
            else
                row.CategoryId = categoryId;

            if (!TryDecimal(Get("SellingUnitPrice"), out var sellingPrice))
                row.Errors.Add("SellingUnitPrice must be a valid decimal.");
            else
                row.SellingUnitPrice = sellingPrice;

            if (!TryDecimal(Get("DefaultPurchaseUnitCost"), out var purchaseCost))
                row.Errors.Add("DefaultPurchaseUnitCost must be a valid decimal.");
            else
                row.DefaultPurchaseUnitCost = purchaseCost;

            if (!TryDecimalOptional(Get("ManualReorderPoint"), out var reorderPoint, out var reorderProvided))
                row.Errors.Add("ManualReorderPoint must be a valid decimal.");
            else if (reorderProvided)
                row.ManualReorderPoint = reorderPoint;

            var scaleText = Get("QuantityScale");
            if (!string.IsNullOrWhiteSpace(scaleText) &&
                !byte.TryParse(scaleText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var scale))
                row.Errors.Add("QuantityScale must be an integer from 0 to 2.");
            else if (byte.TryParse(scaleText, NumberStyles.Integer, CultureInfo.InvariantCulture, out scale))
                row.QuantityScale = scale;

            if (!TryDecimalOptional(Get("QuantityIncrement"), out var increment, out var incrementProvided))
                row.Errors.Add("QuantityIncrement must be a valid decimal.");
            else if (incrementProvided)
                row.QuantityIncrement = increment;

            if (!TryDecimalOptional(Get("PackQuantity"), out var packQuantity, out var packProvided))
                row.Errors.Add("PackQuantity must be a valid decimal.");
            else
                row.PackQuantity = packProvided ? packQuantity : 1m;

            if (!TryDecimalOptional(Get("MinimumOrderQuantity"), out var minimumOrderQuantity, out var minimumProvided))
                row.Errors.Add("MinimumOrderQuantity must be a valid decimal.");
            else
                row.MinimumOrderQuantity = minimumProvided ? minimumOrderQuantity : 1m;

            var supplierText = Get("PreferredSupplierId");
            if (string.IsNullOrWhiteSpace(supplierText))
                row.PreferredSupplierId = null;
            else if (!long.TryParse(supplierText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var preferredSupplierId))
                row.Errors.Add("PreferredSupplierId must be a valid integer or blank.");
            else
                row.PreferredSupplierId = preferredSupplierId;

            if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 120)
                row.Errors.Add("Name is required and cannot exceed 120 characters.");
            if (string.IsNullOrWhiteSpace(row.Sku) || row.Sku.Length > 40)
                row.Errors.Add("SKU is required and cannot exceed 40 characters.");
            if (string.IsNullOrWhiteSpace(row.BaseUnit) || row.BaseUnit.Length > 30)
                row.Errors.Add("BaseUnit is required and cannot exceed 30 characters.");
            if (row.Barcode?.Length > 64)
                row.Errors.Add("Barcode cannot exceed 64 characters.");
            if (row.CategoryId <= 0 || !categoryIds.Contains(row.CategoryId))
                row.Errors.Add("CategoryId must reference an existing category.");
            if (row.PreferredSupplierId.HasValue && !supplierIds.Contains(row.PreferredSupplierId.Value))
                row.Errors.Add("PreferredSupplierId must reference an active supplier.");
            if (row.SellingUnitPrice < 0m || row.DefaultPurchaseUnitCost < 0m || row.ManualReorderPoint < 0m ||
                row.SellingUnitPrice > 999999999m || row.DefaultPurchaseUnitCost > 999999999m || row.ManualReorderPoint > 999999999m)
                row.Errors.Add("Prices and reorder point must be between 0 and 999,999,999.");
            if (row.QuantityScale > 2)
                row.Errors.Add("QuantityScale must be 0, 1 or 2.");
            if (row.QuantityScale > 0 && (!row.QuantityIncrement.HasValue || row.QuantityIncrement <= 0m))
                row.Errors.Add("QuantityIncrement must be positive when QuantityScale is greater than zero.");
            if (row.PackQuantity <= 0m || row.MinimumOrderQuantity <= 0m ||
                row.PackQuantity > 999999999m || row.MinimumOrderQuantity > 999999999m)
                row.Errors.Add("PackQuantity and MinimumOrderQuantity must be between 0.01 and 999,999,999.");
            if (row.ImageAssetReference != null && !IsValidImageReference(row.ImageAssetReference))
                row.Errors.Add("ImageAssetReference must be a valid http(s) URL or relative path beginning with '/'.");
            if (Normalize(row.Sku).Length > 0)
            {
                if (existingSkus.Contains(Normalize(row.Sku)) || !importedSkus.Add(Normalize(row.Sku)))
                    row.Errors.Add($"SKU '{row.Sku}' already exists or is duplicated in this file.");
            }
            if (NormalizeOptional(row.Barcode) is string barcode &&
                (existingBarcodes.Contains(barcode) || !importedBarcodes.Add(barcode)))
                row.Errors.Add($"Barcode '{row.Barcode}' already exists or is duplicated in this file.");

            report.Rows.Add(row);
        }

        if (report.Rows.Count == 0)
            report.Summary = "No product rows were found.";
        else if (report.Rows.Any(x => x.Errors.Count > 0))
            report.Summary = $"{report.Rows.Count(x => x.Errors.Count == 0)} of {report.Rows.Count} rows passed validation. Fix all errors before confirming.";
        else
            report.Summary = $"All {report.Rows.Count} rows passed validation. Confirm to create the products.";

        return report;
    }

    private List<string> ValidateAgainstCurrentCatalog(
        IReadOnlyCollection<ProductImportPreviewRowViewModel> rows,
        HashSet<long> categoryIds,
        HashSet<long> supplierIds,
        IReadOnlyCollection<Product> existingProducts)
    {
        var errors = new List<string>();
        var skus = existingProducts.Select(x => Normalize(x.Sku)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var barcodes = existingProducts.Select(x => NormalizeOptional(x.Barcode))
            .Where(x => x != null).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (!categoryIds.Contains(row.CategoryId))
                errors.Add($"Row {row.RowNumber}: category #{row.CategoryId} was removed.");
            if (row.PreferredSupplierId.HasValue && !supplierIds.Contains(row.PreferredSupplierId.Value))
                errors.Add($"Row {row.RowNumber}: preferred supplier was deactivated.");
            if (!skus.Add(Normalize(row.Sku)))
                errors.Add($"Row {row.RowNumber}: SKU '{row.Sku}' is now in use.");
            if (NormalizeOptional(row.Barcode) is string barcode && !barcodes.Add(barcode))
                errors.Add($"Row {row.RowNumber}: barcode '{row.Barcode}' is now in use.");
        }

        return errors;
    }

    private static ProductImportReport? DeserializeReport(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ProductImportReport>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ProductImportPreviewViewModel ToPreviewViewModel(
        ImportBatch batch, ProductImportReport report) =>
        new()
        {
            ImportBatchId = batch.ImportBatchId,
            SourceName = batch.SourceName,
            SourceRowCount = batch.SourceRowCount,
            ValidationStatus = batch.ValidationStatus,
            CreatedUtc = batch.CreatedUtc,
            ConfirmedUtc = batch.ConfirmedUtc,
            ValidationSummary = report.Summary,
            Rows = report.Rows
        };

    private static List<List<string>> ParseCsv(string input)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var index = 0; index < input.Length; index++)
        {
            var character = input[index];
            if (inQuotes)
            {
                if (character == '"' && index + 1 < input.Length && input[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    field.Append(character);
                }
            }
            else if (character == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (character == ',')
            {
                record.Add(field.ToString());
                field.Clear();
            }
            else if (character == '\r' || character == '\n')
            {
                if (character == '\r' && index + 1 < input.Length && input[index + 1] == '\n')
                    index++;
                record.Add(field.ToString());
                field.Clear();
                if (record.Any(x => !string.IsNullOrWhiteSpace(x)))
                    records.Add(record);
                record = new List<string>();
            }
            else
            {
                field.Append(character);
            }
        }

        if (inQuotes)
            throw new FormatException("The CSV contains an unterminated quoted field.");

        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            if (record.Any(x => !string.IsNullOrWhiteSpace(x)))
                records.Add(record);
        }

        return records;
    }

    private static bool TryDecimal(string value, out decimal result) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out result);

    private static bool TryDecimalOptional(string value, out decimal result, out bool hasValue)
    {
        hasValue = !string.IsNullOrWhiteSpace(value);
        result = 0m;
        return !hasValue || decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = false;
            return true;
        }

        if (bool.TryParse(value, out result))
            return true;

        switch (value.Trim().ToLowerInvariant())
        {
            case "1":
            case "yes":
                result = true;
                return true;
            case "0":
            case "no":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool IsValidImageReference(string value)
    {
        if (value.StartsWith("//", StringComparison.Ordinal))
            return false;
        if (value.StartsWith("/", StringComparison.Ordinal))
            return true;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Normalize(value);
    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private sealed class ProductImportReport
    {
        public string? Summary { get; set; }
        public bool HasFatalError { get; set; }
        public List<ProductImportPreviewRowViewModel> Rows { get; set; } = new();
    }
}
