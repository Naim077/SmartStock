using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Services;
using Xunit;

namespace AIMS.Tests;

public sealed class ReportFileExporterTests
{
    [Fact]
    public void ToXlsx_CreatesValidWorkbook_WithInlineTextCells()
    {
        IReadOnlyList<string>[] rows =
        {
            new[] { "Product", "Amount" },
            new[] { "=HYPERLINK(\"https://example.invalid\",\"click\")", "125.00" }
        };

        var bytes = ReportFileExporter.ToXlsx("Sales report", rows);

        Assert.True(bytes.Length > 100);
        using var stream = new MemoryStream(bytes);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.GetEntry("xl/worksheets/sheet1.xml");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        var xml = XDocument.Parse(reader.ReadToEnd());
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        Assert.Equal(2, xml.Descendants(ns + "row").Count());
        Assert.Empty(xml.Descendants(ns + "f"));
        Assert.Contains(xml.Descendants(ns + "c"), cell =>
            (string?)cell.Attribute("t") == "inlineStr" &&
            cell.Descendants(ns + "t").Any(text => text.Value.StartsWith("=HYPERLINK(", StringComparison.Ordinal)));
    }

    [Fact]
    public void ToXlsx_SanitizesInvalidXmlControlCharacters()
    {
        IReadOnlyList<string>[] rows = { new[] { "A\u0001B" } };

        var bytes = ReportFileExporter.ToXlsx("Data", rows);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var xml = XDocument.Parse(reader.ReadToEnd());
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.Equal("AB", xml.Descendants(ns + "t").Single().Value);
    }

    [Fact]
    public void ToPdf_ProducesPaginatedPdf_AndEscapesPdfTextOperators()
    {
        IReadOnlyList<string>[] rows =
        {
            new[] { "Name", "Note" },
            new[] { "Widget", "A (quoted) value \\ safely" }
        };

        var bytes = ReportFileExporter.ToPdf("Stock report", rows);
        var text = Encoding.ASCII.GetString(bytes);

        Assert.StartsWith("%PDF-1.4", text, StringComparison.Ordinal);
        Assert.Contains("/Type /Pages", text, StringComparison.Ordinal);
        Assert.Contains("A \\(quoted\\) value \\\\ safely", text, StringComparison.Ordinal);
        Assert.Contains("%%EOF", text, StringComparison.Ordinal);
    }
}

public sealed class SmtpInvitationEmailSenderTests
{
    [Fact]
    public async Task SendAsync_WhenSmtpIsNotConfigured_ReturnsManualFallbackWithoutSending()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<AIMS.Web.Ui.Services.SmtpInvitationEmailSender>.Instance;
        var sender = new AIMS.Web.Ui.Services.SmtpInvitationEmailSender(configuration, logger);

        Assert.False(sender.IsConfigured);
        var result = await sender.SendAsync("customer@example.invalid", "Test Customer", "https://example.invalid/invite");

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.Attempts);
        Assert.Contains("one-time invitation link", result.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class RoleBoundaryMetadataTests
{
    [Fact]
    public void OpeningBalancesController_IsOwnerOnly()
    {
        var authorize = typeof(AIMS.Web.Ui.Controllers.OpeningBalancesController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Single();

        Assert.Equal("Owner", authorize.Roles);
    }

    [Fact]
    public void StockCountsController_IsLimitedToInventoryRoles()
    {
        var authorize = typeof(AIMS.Web.Ui.Controllers.StockCountsController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Single();

        Assert.Equal("Owner,Manager,Storekeeper", authorize.Roles);
    }

    [Fact]
    public void CustomerOpeningReceiptActions_RequireOwnerRole()
    {
        var actions = typeof(AIMS.Web.Ui.Controllers.PaymentController)
            .GetMethods()
            .Where(method => method.Name == "RecordCustomerOpeningReceipt")
            .ToList();

        Assert.Equal(2, actions.Count);
        foreach (var action in actions)
        {
            var authorize = action.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
                .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
                .Single();
            Assert.Equal("Owner", authorize.Roles);
        }
    }

    [Fact]
    public void ReportsController_RequiresOwnerOrManager()
    {
        var authorize = typeof(AIMS.Web.Ui.Controllers.ReportsController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Single();

        Assert.Equal("Owner,Manager", authorize.Roles);
    }

    [Fact]
    public void DashboardController_IsLimitedToEmployeeRoles()
    {
        var authorize = typeof(AIMS.Web.Ui.Controllers.DashboardController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Single();

        Assert.Equal("Owner,Manager,Sales Staff,Storekeeper", authorize.Roles);
    }

    [Fact]
    public void DashboardViewModel_InitializesTrendAndTopProducts()
    {
        var model = new DashboardViewModel();

        Assert.NotNull(model.SalesTrend30Days);
        Assert.NotNull(model.TopProductsLast30Days);
        Assert.Empty(model.SalesTrend30Days);
        Assert.Empty(model.TopProductsLast30Days);
    }
}

public sealed class StockCountSessionLineViewModelTests
{
    [Theory]
    [InlineData(10, 8, -2)]
    [InlineData(10, 10, 0)]
    [InlineData(10, 12, 2)]
    public void Variance_IsCountedMinusExpected(decimal expected, decimal counted, decimal variance)
    {
        var model = new StockCountSessionLineViewModel
        {
            ExpectedQuantity = expected,
            CountedQuantity = counted
        };

        Assert.Equal(variance, model.Variance);
    }

    [Fact]
    public void IsStale_WhenMovementVersionsOrExpectedQuantityChanged()
    {
        var model = new StockCountSessionLineViewModel
        {
            ExpectedQuantity = 10,
            CountedQuantity = 9,
            CapturedProductMovementVersion = 3,
            CurrentProductMovementVersion = 3,
            CapturedBucketMovementVersion = 5,
            CurrentBucketMovementVersion = 6,
            CurrentQuantity = 10
        };

        Assert.True(model.IsStale);
    }
}


public sealed class StockAdjustmentValuationCalculatorTests
{
    [Fact]
    public void NewAdjustmentViewModel_DefaultsToCorrectionRatherThanPhysicalCount()
    {
        var model = new AIMS.Web.Ui.Models.StockAdjustmentViewModel();

        Assert.Equal("Correction", model.ChangeKind);
    }

    [Fact]
    public void PositiveAdjustment_WithExistingQuantityButZeroCarryingValue_UsesDefaultPurchaseCost()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(2m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            5m, 0m, 7.5m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(7m, result!.EndingQuantity);
        Assert.Equal(15m, result.EndingInventoryValue);
        Assert.Equal(7.5m, result.UnitCosts.Single());
        Assert.Equal(15m, result.LineValueDeltas.Single());
    }

    [Fact]
    public void PositiveAdjustment_FromZeroStock_AllowsExplicitCostWhenProductHasNoDefaultCost()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(3m, 12.5m, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            0m, 0m, 0m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(37.5m, result!.EndingInventoryValue);
        Assert.Equal(12.5m, result.UnitCosts.Single());
    }

    [Fact]
    public void BucketTransferAcrossLines_PreservesAggregateQuantityAndInventoryValue()
    {
        // Moving the last 10 available units into Damaged must not temporarily
        // reset WAC to the default cost before the second batch/bucket line.
        var lines = new[]
        {
            new StockAdjustmentValuationLine(-10m, null, null),
            new StockAdjustmentValuationLine(10m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            10m, 100m, 17m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(10m, result!.EndingQuantity);
        Assert.Equal(100m, result.EndingInventoryValue);
        Assert.Equal(new[] { -100m, 100m }, result.LineValueDeltas);
        Assert.Equal(10m, result.UnitCosts[0]);
        Assert.Equal(10m, result.UnitCosts[1]);
    }

    [Fact]
    public void ZeroCostBucketTransfer_WithNoDefaultCost_PreservesQuantityAndValue()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(-3m, null, null),
            new StockAdjustmentValuationLine(3m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            3m, 0m, 0m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(3m, result!.EndingQuantity);
        Assert.Equal(0m, result.EndingInventoryValue);
        Assert.Equal(new[] { 0m, 0m }, result.LineValueDeltas);
    }

    [Fact]
    public void MultipleBatchLines_UseOneOpeningWeightedAverageCost()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(3m, null, null),
            new StockAdjustmentValuationLine(-1m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            10m, 100m, 15m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(12m, result!.EndingQuantity);
        Assert.Equal(120m, result.EndingInventoryValue);
        Assert.Equal(new[] { 30m, -10m }, result.LineValueDeltas);
    }

    [Fact]
    public void FullStockReduction_RemovesExactRemainingCarryingValue()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(-3.33m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            3.33m, 10.01m, 4m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(0m, result!.EndingQuantity);
        Assert.Equal(0m, result.EndingInventoryValue);
        Assert.Equal(-10.01m, result.LineValueDeltas.Single());
    }

    [Fact]
    public void PositiveAdjustmentFromZeroStock_UsesDefaultPurchaseCost()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(5m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            0m, 0m, 7.5m, lines, out var result, out var error);

        Assert.True(succeeded, error);
        Assert.NotNull(result);
        Assert.Equal(5m, result!.EndingQuantity);
        Assert.Equal(37.5m, result.EndingInventoryValue);
    }

    [Fact]
    public void Calculator_RejectsAdjustmentThatWouldMakeProductStockNegative()
    {
        var lines = new[]
        {
            new StockAdjustmentValuationLine(-11m, null, null)
        };

        var succeeded = StockAdjustmentValuationCalculator.TryCalculate(
            10m, 100m, 10m, lines, out var result, out var error);

        Assert.False(succeeded);
        Assert.Null(result);
        Assert.Contains("negative", error, StringComparison.OrdinalIgnoreCase);
    }
}


public sealed class BatchAllocationPlannerTests
{
    [Fact]
    public void ExpiryTrackedProduct_UsesFefoAndSplitsRequestedQuantityAcrossBatches()
    {
        var today = new DateTime(2026, 12, 28);
        var laterExpiry = CreateBatch(2, today.AddDays(60), today.AddDays(-20));
        var earliestExpiry = CreateBatch(1, today.AddDays(10), today.AddDays(-5));

        var result = BatchAllocationPlanner.Recommend(
            expiryTracked: true,
            new[]
            {
                new BatchAllocationCandidate(laterExpiry, 5m),
                new BatchAllocationCandidate(earliestExpiry, 4m)
            },
            requestedQuantity: 7m,
            businessDate: today);

        Assert.Equal("FEFO", result.Strategy);
        Assert.True(result.CanFulfil);
        Assert.Equal(7m, result.RecommendedQuantity);
        Assert.Equal(0m, result.UnallocatedQuantity);
        Assert.Equal(new long[] { 1, 2 }, result.Lines.Select(x => x.ProductBatchId));
        Assert.Equal(new decimal[] { 4m, 3m }, result.Lines.Select(x => x.RecommendedQuantity));
    }

    [Fact]
    public void ExpiryTrackedProduct_ExcludesExpiredAndMissingExpiryBatches()
    {
        var today = new DateTime(2026, 12, 28);
        var expired = CreateBatch(1, today.AddDays(-1), today.AddDays(-40));
        var missingExpiry = CreateBatch(2, null, today.AddDays(-30));
        var valid = CreateBatch(3, today.AddDays(15), today.AddDays(-10));

        var result = BatchAllocationPlanner.Recommend(
            expiryTracked: true,
            new[]
            {
                new BatchAllocationCandidate(expired, 10m),
                new BatchAllocationCandidate(missingExpiry, 10m),
                new BatchAllocationCandidate(valid, 6m)
            },
            requestedQuantity: 5m,
            businessDate: today);

        Assert.True(result.CanFulfil);
        Assert.Single(result.Lines);
        Assert.Equal(3, result.Lines[0].ProductBatchId);
        Assert.Equal(5m, result.Lines[0].RecommendedQuantity);
    }

    [Fact]
    public void NonExpiryProduct_UsesFifoByFirstReceivedDate()
    {
        var today = new DateTime(2026, 12, 28);
        var receivedLater = CreateBatch(2, null, today.AddDays(-2), unbatched: true);
        var receivedEarlier = CreateBatch(1, null, today.AddDays(-10), unbatched: true);

        var result = BatchAllocationPlanner.Recommend(
            expiryTracked: false,
            new[]
            {
                new BatchAllocationCandidate(receivedLater, 5m),
                new BatchAllocationCandidate(receivedEarlier, 5m)
            },
            requestedQuantity: 3m,
            businessDate: today);

        Assert.Equal("FIFO", result.Strategy);
        Assert.True(result.CanFulfil);
        Assert.Equal(1, result.Lines.Single().ProductBatchId);
        Assert.Equal(3m, result.Lines.Single().RecommendedQuantity);
    }

    [Fact]
    public void Recommendation_ReportsShortageInsteadOfOverAllocating()
    {
        var today = new DateTime(2026, 12, 28);
        var batch = CreateBatch(1, today.AddDays(20), today.AddDays(-5));

        var result = BatchAllocationPlanner.Recommend(
            expiryTracked: true,
            new[] { new BatchAllocationCandidate(batch, 2m) },
            requestedQuantity: 5m,
            businessDate: today);

        Assert.False(result.CanFulfil);
        Assert.Equal(2m, result.RecommendedQuantity);
        Assert.Equal(3m, result.UnallocatedQuantity);
    }

    private static ProductBatch CreateBatch(
        long id,
        DateTime? expiryDate,
        DateTime? firstReceivedUtc,
        bool unbatched = false) =>
        new()
        {
            ProductBatchId = id,
            ProductId = 100,
            WarehouseId = 10,
            IsUnbatched = unbatched,
            BatchNumber = unbatched ? null : $"LOT-{id}",
            ExpiryDate = expiryDate,
            FirstReceivedUtc = firstReceivedUtc
        };
}


public sealed class SalePricingApprovalRulesTests
{
    [Fact]
    public void DiscountedSale_RequiresDiscountApproval()
    {
        var sale = new Sale
        {
            DocumentId = 41,
            CustomerId = 10,
            WarehouseId = 2,
            TotalAmount = 90m
        };
        var line = new SaleLine
        {
            LineId = 1,
            DocumentId = 41,
            ProductId = 7,
            Quantity = 1m,
            UnitPrice = 100m,
            GrossAmount = 100m,
            ExplicitDiscountAmount = 10m,
            InvoiceDiscountAllocation = 0m,
            NetAmount = 90m
        };

        var assessment = SalePricingApprovalRules.Assess(
            sale, 3, new[] { line }, new Dictionary<long, decimal> { [7] = 50m });

        Assert.True(assessment.HasDiscount);
        Assert.False(assessment.HasBelowCostLine);
        Assert.True(assessment.RequiresApproval);
    }

    [Fact]
    public void BelowCostSale_RequiresOwnerApprovalEvenWithoutDiscount()
    {
        var sale = new Sale
        {
            DocumentId = 42,
            CustomerId = 10,
            WarehouseId = 2,
            TotalAmount = 80m
        };
        var line = new SaleLine
        {
            LineId = 2,
            DocumentId = 42,
            ProductId = 8,
            Quantity = 2m,
            UnitPrice = 40m,
            GrossAmount = 80m,
            ExplicitDiscountAmount = 0m,
            InvoiceDiscountAllocation = 0m,
            NetAmount = 80m
        };

        var assessment = SalePricingApprovalRules.Assess(
            sale, 1, new[] { line }, new Dictionary<long, decimal> { [8] = 45m });

        Assert.False(assessment.HasDiscount);
        Assert.True(assessment.HasBelowCostLine);
        Assert.True(assessment.RequiresApproval);
    }

    [Fact]
    public void FullDiscount_IsDetectedAndPricedBelowPositiveCost()
    {
        var sale = new Sale
        {
            DocumentId = 43,
            CustomerId = 10,
            WarehouseId = 2,
            TotalAmount = 50m
        };
        var freeLine = new SaleLine
        {
            LineId = 3,
            DocumentId = 43,
            ProductId = 9,
            Quantity = 1m,
            UnitPrice = 50m,
            GrossAmount = 50m,
            ExplicitDiscountAmount = 50m,
            InvoiceDiscountAllocation = 0m,
            NetAmount = 0m
        };
        var paidLine = new SaleLine
        {
            LineId = 4,
            DocumentId = 43,
            ProductId = 10,
            Quantity = 1m,
            UnitPrice = 50m,
            GrossAmount = 50m,
            ExplicitDiscountAmount = 0m,
            InvoiceDiscountAllocation = 0m,
            NetAmount = 50m
        };

        var assessment = SalePricingApprovalRules.Assess(
            sale, 1, new[] { freeLine, paidLine },
            new Dictionary<long, decimal> { [9] = 12m, [10] = 20m });

        Assert.True(assessment.HasDiscount);
        Assert.True(assessment.HasBelowCostLine);
        Assert.True(assessment.RequiresApproval);
    }

    [Fact]
    public void PricingSnapshot_ChangesWhenCostOrSaleVersionChanges()
    {
        var sale = new Sale
        {
            DocumentId = 44,
            CustomerId = 10,
            WarehouseId = 2,
            TotalAmount = 90m
        };
        var line = new SaleLine
        {
            LineId = 5,
            DocumentId = 44,
            ProductId = 11,
            Quantity = 1m,
            UnitPrice = 100m,
            GrossAmount = 100m,
            ExplicitDiscountAmount = 10m,
            NetAmount = 90m
        };

        var first = SalePricingApprovalRules.Assess(
            sale, 1, new[] { line }, new Dictionary<long, decimal> { [11] = 50m });
        var changedCost = SalePricingApprovalRules.Assess(
            sale, 1, new[] { line }, new Dictionary<long, decimal> { [11] = 55m });
        var changedVersion = SalePricingApprovalRules.Assess(
            sale, 2, new[] { line }, new Dictionary<long, decimal> { [11] = 50m });

        Assert.False(first.PayloadHash.SequenceEqual(changedCost.PayloadHash));
        Assert.False(first.PayloadHash.SequenceEqual(changedVersion.PayloadHash));
    }

    [Fact]
    public void UndiscountedSaleAboveCost_DoesNotNeedPricingApproval()
    {
        var sale = new Sale
        {
            DocumentId = 45,
            CustomerId = 10,
            WarehouseId = 2,
            TotalAmount = 100m
        };
        var line = new SaleLine
        {
            LineId = 6,
            DocumentId = 45,
            ProductId = 12,
            Quantity = 1m,
            UnitPrice = 100m,
            GrossAmount = 100m,
            ExplicitDiscountAmount = 0m,
            InvoiceDiscountAllocation = 0m,
            NetAmount = 100m
        };

        var assessment = SalePricingApprovalRules.Assess(
            sale, 1, new[] { line }, new Dictionary<long, decimal> { [12] = 60m });

        Assert.False(assessment.HasDiscount);
        Assert.False(assessment.HasBelowCostLine);
        Assert.False(assessment.RequiresApproval);
    }
}


public sealed class CustomerCreditLimitRulesTests
{
    [Fact]
    public void SaleAtCreditLimit_IsAllowed()
    {
        var result = CustomerCreditLimitRules.Assess(
            currentDue: 400m,
            saleAmount: 100m,
            checkoutPaymentAmount: 0m,
            creditLimit: 500m);

        Assert.True(result.IsWithinLimit);
        Assert.Equal(500m, result.ProjectedDue);
    }

    [Fact]
    public void SaleAboveCreditLimit_IsRejected()
    {
        var result = CustomerCreditLimitRules.Assess(
            currentDue: 450m,
            saleAmount: 100m,
            checkoutPaymentAmount: 0m,
            creditLimit: 500m);

        Assert.False(result.IsWithinLimit);
        Assert.Equal(550m, result.ProjectedDue);
    }

    [Fact]
    public void CheckoutReceipt_ReducesProjectedCreditExposure()
    {
        var result = CustomerCreditLimitRules.Assess(
            currentDue: 450m,
            saleAmount: 100m,
            checkoutPaymentAmount: 60m,
            creditLimit: 500m);

        Assert.True(result.IsWithinLimit);
        Assert.Equal(490m, result.ProjectedDue);
    }

    [Fact]
    public void FullyPaidWalkInSale_DoesNotCreateCreditExposure()
    {
        var result = CustomerCreditLimitRules.Assess(
            currentDue: 0m,
            saleAmount: 250m,
            checkoutPaymentAmount: 250m,
            creditLimit: 0m);

        Assert.True(result.IsWithinLimit);
        Assert.Equal(0m, result.ProjectedDue);
    }

    [Fact]
    public void ZeroCreditLimit_AllowsOnlyFullySettledSaleWhenNoPreviousDue()
    {
        var settled = CustomerCreditLimitRules.Assess(0m, 75m, 75m, 0m);
        var unpaid = CustomerCreditLimitRules.Assess(0m, 75m, 0m, 0m);

        Assert.True(settled.IsWithinLimit);
        Assert.False(unpaid.IsWithinLimit);
    }

    [Fact]
    public void Assessment_RejectsPaymentGreaterThanInvoice()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CustomerCreditLimitRules.Assess(0m, 100m, 101m, 500m));
    }
}

public sealed class WalkInCheckoutRulesTests
{
    private static Customer WalkIn() => new()
    {
        CustomerId = 1,
        Name = "Walk-in Customer",
        IsWalkIn = true,
        IsActive = true,
        CreditLimit = 0m
    };

    private static Customer NamedCustomer() => new()
    {
        CustomerId = 2,
        Name = "Named Customer",
        IsWalkIn = false,
        IsActive = true,
        CreditLimit = 1000m
    };

    [Fact]
    public void ResolveCheckoutPaymentAmount_WalkInAlwaysRequiresFullSaleTotal()
    {
        var amount = WalkInCheckoutRules.ResolveCheckoutPaymentAmount(
            WalkIn(), saleTotal: 125.50m, enteredPaymentAmount: 10m);

        Assert.Equal(125.50m, amount);
    }

    [Fact]
    public void ResolveCheckoutPaymentAmount_NegativeNamedCustomerInputIsClampedForModelValidation()
    {
        var amount = WalkInCheckoutRules.ResolveCheckoutPaymentAmount(
            NamedCustomer(), saleTotal: 100m, enteredPaymentAmount: -1m);

        Assert.Equal(0m, amount);
    }

    [Fact]
    public void IsFullyPaid_WalkInRejectsPartialSettlement()
    {
        Assert.False(WalkInCheckoutRules.IsFullyPaid(
            WalkIn(), saleTotal: 100m, checkoutPaymentAmount: 99.99m));
        Assert.True(WalkInCheckoutRules.IsFullyPaid(
            WalkIn(), saleTotal: 100m, checkoutPaymentAmount: 100m));
    }

    [Theory]
    [InlineData("Cash", true)]
    [InlineData("BankTransfer", false)]
    [InlineData("Cheque", false)]
    [InlineData("SSLCommerz", false)]
    [InlineData(null, false)]
    public void IsValidPaymentMethod_WalkInIsCashOnly(string? method, bool expected)
    {
        Assert.Equal(expected, WalkInCheckoutRules.IsValidPaymentMethod(WalkIn(), method));
    }

    [Theory]
    [InlineData("Cash", true)]
    [InlineData("BankTransfer", true)]
    [InlineData("Cheque", true)]
    [InlineData("SSLCommerz", true)]
    [InlineData(null, false)]
    public void IsValidPaymentMethod_NamedCustomerKeepsSupportedMethods(string? method, bool expected)
    {
        Assert.Equal(expected, WalkInCheckoutRules.IsValidPaymentMethod(NamedCustomer(), method));
    }

    [Fact]
    public void ResolveCheckoutPaymentAmount_NamedCustomerCanPayPartNow()
    {
        var amount = WalkInCheckoutRules.ResolveCheckoutPaymentAmount(
            NamedCustomer(), saleTotal: 125.50m, enteredPaymentAmount: 25m);

        Assert.Equal(25m, amount);
    }
}


public sealed class StockAdjustmentRulesTests
{
    private static AIMS.Web.Ui.Models.StockAdjustmentLineViewModel Available(decimal quantity) => new()
    {
        ProductId = 12,
        ProductBatchId = 34,
        Bucket = "Available",
        QuantityDelta = quantity
    };

    private static AIMS.Web.Ui.Models.StockAdjustmentLineViewModel Damaged(decimal quantity) => new()
    {
        ProductId = 12,
        ProductBatchId = 34,
        Bucket = "Damaged",
        QuantityDelta = quantity
    };

    [Theory]
    [InlineData("Loss", 2)]
    [InlineData("Loss", 0)]
    [InlineData("Expiry", 2)]
    [InlineData("Expiry", 0)]
    public void LossAndExpiry_RequireNegativeQuantities(string kind, decimal quantity)
    {
        var line = Available(quantity);

        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateChangeKind(
            kind, new[] { line });

        Assert.Contains("negative quantities", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    public void FoundStock_RequiresPositiveQuantities(decimal quantity)
    {
        var line = Available(quantity);

        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateChangeKind(
            "Found", new[] { line });

        Assert.Contains("positive quantities", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DamageTransfer_AcceptsEqualAvailableDecreaseAndDamagedIncrease()
    {
        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateDamageTransfer(
            new[] { Available(-3m), Damaged(3m) });

        Assert.Null(error);
    }

    [Fact]
    public void DamageTransfer_RejectsMissingDestinationBucketLine()
    {
        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateDamageTransfer(
            new[] { Available(-3m) });

        Assert.Contains("two lines", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DamageTransfer_RejectsUnequalQuantities()
    {
        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateDamageTransfer(
            new[] { Available(-3m), Damaged(2m) });

        Assert.Contains("same positive quantity", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DamageTransfer_RejectsIncorrectMovementDirection()
    {
        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateDamageTransfer(
            new[] { Available(3m), Damaged(-3m) });

        Assert.Contains("negative quantity", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DamageTransfer_RejectsUnitCostOverride()
    {
        var available = Available(-3m);
        var damaged = Damaged(3m);
        damaged.ApprovedUnitCost = 10m;

        var error = AIMS.Web.Ui.Validation.StockAdjustmentRules.ValidateDamageTransfer(
            new[] { available, damaged });

        Assert.Contains("unit-cost override", error, StringComparison.OrdinalIgnoreCase);
    }
}
