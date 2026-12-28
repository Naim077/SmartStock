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
