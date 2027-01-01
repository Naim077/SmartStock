using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
[Route("OpeningBalances")]
public sealed class OpeningBalancesController : Controller
{
    private const int MaxFileBytes = 10 * 1024 * 1024;
    private const int MaxRows = 10000;
    private const string ImportKind = "OpeningAccountBalances";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApplicationDbContext _db;

    public OpeningBalancesController(ApplicationDbContext db) => _db = db;

    [HttpGet("")]
    public async Task<IActionResult> Index(int batchPage = 1, int balancePage = 1)
    {
        const int pageSize = 15;
        var batchQuery = _db.ImportBatches.AsNoTracking()
            .Where(x => x.ImportKind == ImportKind)
            .OrderByDescending(x => x.CreatedUtc);
        var totalBatches = await batchQuery.CountAsync();
        var batchPages = Math.Max(1, (int)Math.Ceiling(totalBatches / (double)pageSize));
        batchPage = Math.Clamp(batchPage, 1, batchPages);
        var batches = await batchQuery
            .Skip((batchPage - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var model = new List<OpeningBalanceImportPreviewViewModel>();
        foreach (var batch in batches)
        {
            var report = Deserialize(batch.ValidationReportJson);
            report.ImportBatchId = batch.ImportBatchId;
            report.SourceName = batch.SourceName;
            report.ValidationStatus = batch.ValidationStatus;
            report.SourceRowCount = batch.SourceRowCount;
            report.IsConfirmed = batch.ConfirmedUtc.HasValue;
            model.Add(report);
        }

        var postedQuery = _db.OpeningAccountBalances.AsNoTracking()
            .OrderByDescending(x => x.DocumentId);
        var totalPostedBalances = await postedQuery.CountAsync();
        var balancePages = Math.Max(1, (int)Math.Ceiling(totalPostedBalances / (double)pageSize));
        balancePage = Math.Clamp(balancePage, 1, balancePages);
        ViewBag.PostedBalances = await postedQuery
            .Skip((balancePage - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.TotalBatches = totalBatches;
        ViewBag.TotalPostedBalances = totalPostedBalances;
        ViewBag.BatchesPagination = new PaginationViewModel
        {
            Page = batchPage,
            PageSize = pageSize,
            TotalItems = totalBatches,
            Controller = "OpeningBalances",
            Action = nameof(Index),
            PageParameterName = "batchPage",
            RouteValues = new Dictionary<string, string>
            {
                ["balancePage"] = balancePage.ToString(CultureInfo.InvariantCulture)
            }
        };
        ViewBag.BalancesPagination = new PaginationViewModel
        {
            Page = balancePage,
            PageSize = pageSize,
            TotalItems = totalPostedBalances,
            Controller = "OpeningBalances",
            Action = nameof(Index),
            PageParameterName = "balancePage",
            RouteValues = new Dictionary<string, string>
            {
                ["batchPage"] = batchPage.ToString(CultureInfo.InvariantCulture)
            }
        };
        return View(model);
    }

    [HttpGet("Import")]
    public IActionResult Import() => View(new OpeningBalanceImportViewModel());

    [HttpPost("Import")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> Import(OpeningBalanceImportViewModel model)
    {
        if (model.File == null || model.File.Length == 0)
            ModelState.AddModelError(nameof(model.File), "Choose a non-empty UTF-8 CSV file.");
        else if (model.File.Length > MaxFileBytes)
            ModelState.AddModelError(nameof(model.File), "The file exceeds the 10 MB limit.");

        var sourceName = Path.GetFileName(model.File?.FileName ?? "opening-balances.csv");
        if (!sourceName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.File), "Only UTF-8 CSV files are accepted for opening balance imports.");

        if (!ModelState.IsValid)
            return View(model);

        byte[] bytes;
        await using (var stream = new MemoryStream())
        {
            await model.File!.CopyToAsync(stream);
            bytes = stream.ToArray();
        }

        string csv;
        try
        {
            csv = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            ModelState.AddModelError(nameof(model.File), "The CSV file must contain valid UTF-8 text.");
            return View(model);
        }

        List<List<string>> parsed;
        try
        {
            parsed = ParseCsv(csv);
        }
        catch (FormatException ex)
        {
            ModelState.AddModelError(nameof(model.File), ex.Message);
            return View(model);
        }

        if (parsed.Count < 2)
            ModelState.AddModelError(nameof(model.File), "The CSV must contain a header and at least one data row.");
        if (parsed.Count > MaxRows + 1)
            ModelState.AddModelError(nameof(model.File), $"A file may contain at most {MaxRows:N0} data rows.");
        if (!ModelState.IsValid)
            return View(model);

        var headers = parsed[0].Select(x => x.Trim()).ToArray();
        var expectedHeaders = new[] { "Type", "PartyId", "Amount", "SourceReference" };
        if (!headers.SequenceEqual(expectedHeaders, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.File), "Headers must be Type,PartyId,Amount,SourceReference in that order.");
            return View(model);
        }

        var customers = await _db.Customers.AsNoTracking().ToDictionaryAsync(x => x.CustomerId);
        var suppliers = await _db.Suppliers.AsNoTracking().ToDictionaryAsync(x => x.SupplierId);
        var existingCustomers = (await _db.OpeningAccountBalances.AsNoTracking()
            .Where(x => x.CustomerId.HasValue).Select(x => x.CustomerId!.Value).ToListAsync()).ToHashSet();
        var existingSuppliers = (await _db.OpeningAccountBalances.AsNoTracking()
            .Where(x => x.SupplierId.HasValue).Select(x => x.SupplierId!.Value).ToListAsync()).ToHashSet();

        var preview = new OpeningBalanceImportPreviewViewModel
        {
            SourceName = sourceName,
            SourceRowCount = parsed.Count - 1,
            Rows = new List<OpeningBalanceImportRowViewModel>()
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < parsed.Count; i++)
        {
            var cells = parsed[i];
            var row = new OpeningBalanceImportRowViewModel { SourceRowNumber = i + 1 };
            if (cells.Count != 4)
                row.Errors.Add("Exactly four columns are required.");
            else
            {
                row.Type = cells[0].Trim();
                row.SourceReference = cells[3].Trim();
                if (!row.Type.Equals("Customer", StringComparison.OrdinalIgnoreCase) &&
                    !row.Type.Equals("Supplier", StringComparison.OrdinalIgnoreCase))
                    row.Errors.Add("Type must be Customer or Supplier.");
                else
                    row.Type = row.Type.Equals("Customer", StringComparison.OrdinalIgnoreCase) ? "Customer" : "Supplier";

                if (!long.TryParse(cells[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var partyId) || partyId <= 0)
                    row.Errors.Add("PartyId must be a positive integer.");
                else
                    row.PartyId = partyId;

                if (!decimal.TryParse(cells[2].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ||
                    amount <= 0m || amount > 9999999999999999m || decimal.Round(amount, 2) != amount)
                    row.Errors.Add("Amount must be positive and have no more than two decimal places.");
                else
                    row.Amount = amount;

                if (string.IsNullOrWhiteSpace(row.SourceReference) || row.SourceReference.Length > 200)
                    row.Errors.Add("SourceReference is required and cannot exceed 200 characters.");

                if (row.Type == "Customer" && row.PartyId > 0)
                {
                    if (!customers.TryGetValue(row.PartyId, out var customer))
                        row.Errors.Add("Customer was not found.");
                    else if (customer.IsWalkIn)
                        row.Errors.Add("The Walk-in customer cannot have an opening balance.");
                    else
                        row.PartyName = customer.Name;
                    if (existingCustomers.Contains(row.PartyId))
                        row.Errors.Add("An opening balance is already posted for this customer.");
                }
                else if (row.Type == "Supplier" && row.PartyId > 0)
                {
                    if (!suppliers.TryGetValue(row.PartyId, out var supplier))
                        row.Errors.Add("Supplier was not found.");
                    else
                        row.PartyName = supplier.Name;
                    if (existingSuppliers.Contains(row.PartyId))
                        row.Errors.Add("An opening balance is already posted for this supplier.");
                }

                var key = $"{row.Type}:{row.PartyId}";
                if (row.PartyId > 0 && !seen.Add(key))
                    row.Errors.Add("The same counterparty appears more than once in this file.");
            }
            preview.Rows.Add(row);
        }

        preview.ValidationStatus = preview.Rows.All(x => x.Errors.Count == 0) ? "Valid" : "Invalid";
        var batch = new ImportBatch
        {
            ImportKind = ImportKind,
            SourceName = sourceName,
            ContentHash = SHA256.HashData(bytes),
            SourceRowCount = preview.SourceRowCount,
            ValidationStatus = preview.ValidationStatus,
            ValidationReportJson = JsonSerializer.Serialize(preview, JsonOptions),
            CreatedByUserId = CurrentUserId(),
            CreatedUtc = DateTime.UtcNow
        };
        if (batch.CreatedByUserId == Guid.Empty)
            return Forbid();

        _db.ImportBatches.Add(batch);
        await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Preview), new { id = batch.ImportBatchId });
    }

    [HttpGet("Preview/{id:long}")]
    public async Task<IActionResult> Preview(long id)
    {
        var batch = await _db.ImportBatches.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ImportBatchId == id && x.ImportKind == ImportKind);
        if (batch == null)
            return NotFound();

        var report = Deserialize(batch.ValidationReportJson);
        report.ImportBatchId = batch.ImportBatchId;
        report.SourceName = batch.SourceName;
        report.ValidationStatus = batch.ValidationStatus;
        report.SourceRowCount = batch.SourceRowCount;
        report.IsConfirmed = batch.ConfirmedUtc.HasValue;
        return View(report);
    }

    [HttpPost("Confirm/{id:long}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(long id)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var batch = await _db.ImportBatches.FromSqlInterpolated(
                $"SELECT * FROM [ss].[ImportBatch] WITH (UPDLOCK,HOLDLOCK) WHERE [ImportBatchId]={id} AND [ImportKind]={ImportKind}")
                .SingleOrDefaultAsync();
            if (batch == null)
            {
                await tx.RollbackAsync();
                return NotFound();
            }
            if (batch.ConfirmedUtc.HasValue)
            {
                await tx.CommitAsync();
                TempData["InfoMessage"] = "This import batch has already been confirmed; no duplicate postings were created.";
                return RedirectToAction(nameof(Preview), new { id });
            }
            if (batch.ValidationStatus != "Valid")
                return await RejectAsync(tx, "Only an error-free preview can be confirmed.");

            var preview = Deserialize(batch.ValidationReportJson);
            if (preview.Rows.Count == 0 || preview.Rows.Any(x => x.Errors.Count > 0 || x.Amount <= 0m))
                return await RejectAsync(tx, "The stored import validation report is incomplete. Upload the CSV again.");

            var existingCustomerIds = (await _db.OpeningAccountBalances.Where(x => x.CustomerId.HasValue)
                .Select(x => x.CustomerId!.Value).ToListAsync()).ToHashSet();
            var existingSupplierIds = (await _db.OpeningAccountBalances.Where(x => x.SupplierId.HasValue)
                .Select(x => x.SupplierId!.Value).ToListAsync()).ToHashSet();

            foreach (var row in preview.Rows)
            {
                if (row.Type == "Customer")
                {
                    var customer = await _db.Customers.SingleOrDefaultAsync(x => x.CustomerId == row.PartyId && !x.IsWalkIn);
                    if (customer == null || existingCustomerIds.Contains(row.PartyId))
                        return await RejectAsync(tx, "A customer changed or already has an opening balance. Re-upload and review the file.");
                }
                else if (row.Type == "Supplier")
                {
                    if (!await _db.Suppliers.AnyAsync(x => x.SupplierId == row.PartyId) || existingSupplierIds.Contains(row.PartyId))
                        return await RejectAsync(tx, "A supplier changed or already has an opening balance. Re-upload and review the file.");
                }
                else
                    return await RejectAsync(tx, "The stored import contains an unsupported counterparty type.");
            }

            var requestKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"opening-balance-import|{batch.ImportBatchId}"));
            var requestKey = new Guid(requestKeyBytes.AsSpan(0, 16));
            var request = new IdempotencyRequest
            {
                ActorUserId = actor,
                Operation = "opening-balance.import",
                RequestKey = requestKey,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(batch.ImportBatchId + "|" + Convert.ToHexString(batch.ContentHash))),
                RequestStatus = "InProgress",
                CreatedUtc = DateTime.UtcNow
            };
            _db.IdempotencyRequests.Add(request);
            await _db.SaveChangesAsync();

            var now = DateTime.UtcNow;
            var currency = await _db.BusinessSettingses.AsNoTracking()
                .Select(x => x.CurrencyCode).FirstOrDefaultAsync();
            currency = string.IsNullOrWhiteSpace(currency) ? "BDT" : currency;

            foreach (var row in preview.Rows.OrderBy(x => x.SourceRowNumber))
            {
                var document = new Document
                {
                    DocumentKind = "OpeningAccountBalance",
                    DocumentNo = $"OB-{batch.ImportBatchId}-{row.SourceRowNumber}",
                    Status = "Posted",
                    CurrentVersionNo = 1,
                    CurrencyCode = currency,
                    CreatedByUserId = actor,
                    CreationRequestId = request.RequestId,
                    CreatedUtc = now
                };
                _db.Documents.Add(document);
                await _db.SaveChangesAsync();

                var snapshot = JsonSerializer.Serialize(new
                {
                    batch.ImportBatchId, row.SourceRowNumber, row.Type, row.PartyId,
                    row.Amount, row.SourceReference, document.DocumentId
                });
                _db.DocumentVersions.Add(new DocumentVersion
                {
                    DocumentId = document.DocumentId,
                    VersionNo = 1,
                    PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)),
                    SnapshotJson = snapshot,
                    CapturedByUserId = actor,
                    CapturedUtc = now
                });

                var posting = new Posting
                {
                    DocumentId = document.DocumentId,
                    VersionNo = 1,
                    RequestId = request.RequestId,
                    ActorUserId = actor,
                    PostedUtc = now,
                    BusinessDate = BangladeshTime.Today,
                    CorrelationId = Guid.NewGuid()
                };
                _db.Postings.Add(posting);
                await _db.SaveChangesAsync();

                var isCustomer = row.Type == "Customer";
                _db.AccountEntries.Add(new AccountEntry
                {
                    PostingId = posting.PostingId,
                    CustomerId = isCustomer ? row.PartyId : null,
                    SupplierId = isCustomer ? null : row.PartyId,
                    EntryKind = isCustomer ? "CustomerOpeningBalance" : "SupplierOpeningBalance",
                    Side = isCustomer ? "Debit" : "Credit",
                    Amount = row.Amount
                });
                _db.OpeningAccountBalances.Add(new OpeningAccountBalance
                {
                    DocumentId = document.DocumentId,
                    CustomerId = isCustomer ? row.PartyId : null,
                    SupplierId = isCustomer ? null : row.PartyId,
                    Amount = row.Amount,
                    SourceReference = row.SourceReference,
                    SourceRowNumber = row.SourceRowNumber,
                    ImportBatchId = batch.ImportBatchId
                });
                _db.Approvals.Add(new Approval
                {
                    DocumentId = document.DocumentId,
                    VersionNo = 1,
                    Purpose = "OpeningAccountBalance",
                    Decision = "Approved",
                    Reason = $"Owner-approved opening balance · {row.SourceReference}",
                    ReviewedByUserId = actor,
                    ReviewedUtc = now
                });
            }

            batch.ConfirmedByUserId = actor;
            batch.ConfirmedUtc = now;
            batch.RequestId = request.RequestId;
            request.RequestStatus = "Completed";
            request.CompletedUtc = now;
            request.ResultJson = JsonSerializer.Serialize(new { batch.ImportBatchId, RowsPosted = preview.Rows.Count });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = $"{preview.Rows.Count} opening balance(s) posted and approved. They remain separately identifiable from invoices and goods receipts.";
            return RedirectToAction(nameof(Preview), new { id });
        }
        catch
        {
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "The opening balances could not be posted. No partial import was committed.";
            return RedirectToAction(nameof(Preview), new { id });
        }
    }

    private async Task<IActionResult> RejectAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, string message)
    {
        await tx.RollbackAsync();
        TempData["ErrorMessage"] = message;
        return RedirectToAction(nameof(Index));
    }

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    private static OpeningBalanceImportPreviewViewModel Deserialize(string value) =>
        JsonSerializer.Deserialize<OpeningBalanceImportPreviewViewModel>(value, JsonOptions)
        ?? new OpeningBalanceImportPreviewViewModel { ValidationStatus = "Invalid" };

    private static List<List<string>> ParseCsv(string input)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < input.Length && input[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
            }
            else if (ch == '"' && field.Length == 0) quoted = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                if (row.Any(x => !string.IsNullOrWhiteSpace(x))) rows.Add(row);
                row = new List<string>();
            }
            else field.Append(ch);
        }
        if (quoted) throw new FormatException("The CSV contains an unterminated quoted field.");
        row.Add(field.ToString());
        if (row.Any(x => !string.IsNullOrWhiteSpace(x))) rows.Add(row);
        return rows;
    }
}
