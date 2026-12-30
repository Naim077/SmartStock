using AIMS.Web.Ui.Services;
using Xunit;

namespace AIMS.Tests;

public sealed class AuditLogDisplayFormatterTests
{
    [Theory]
    [InlineData("IdentityUser`1", "User Account")]
    [InlineData("IdentityUserRole`1", "User Role Assignment")]
    [InlineData("WarehouseUserAssignment", "Warehouse Access")]
    [InlineData("UserProfile", "User Profile")]
    [InlineData("ProductBatch", "Product Batch")]
    public void EntityLabel_UsesReadableNames(string raw, string expected)
    {
        Assert.Equal(expected, AuditLogDisplayFormatter.EntityLabel(raw));
    }

    [Theory]
    [InlineData("IdentityUser`1.Updated", "IdentityUser`1", "User Account updated")]
    [InlineData("IdentityUserRole`1.Created", "IdentityUserRole`1", "User role assigned")]
    [InlineData("IdentityUserRole`1.Deleted", "IdentityUserRole`1", "User role removed")]
    [InlineData("WarehouseUserAssignment.Created", "WarehouseUserAssignment", "Warehouse access assigned")]
    public void ActionLabel_UsesReadableDescriptions(string action, string entity, string expected)
    {
        Assert.Equal(expected, AuditLogDisplayFormatter.ActionLabel(action, entity));
    }

    [Fact]
    public void ParseReference_ParsesCompositeKeysWithoutLosingNames()
    {
        var parsed = AuditLogDisplayFormatter.ParseReference(
            "WarehouseId=2,UserId=04761ad8-9ce9-44d2-bfff-2663e01b27fd");

        Assert.Equal("2", parsed["WarehouseId"]);
        Assert.Equal("04761ad8-9ce9-44d2-bfff-2663e01b27fd", parsed["UserId"]);
    }
}
