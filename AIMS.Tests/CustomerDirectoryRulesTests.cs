using AIMS.Entities;
using AIMS.DataAccess.Implementation;
using AIMS.Web.Ui.Validation;
using Xunit;

namespace AIMS.Tests;

public sealed class CustomerDirectoryRulesTests
{
    [Fact]
    public void ShouldInclude_UnlinkedBusinessCustomer()
    {
        var customer = new Customer { Name = "Retail Customer" };

        Assert.True(CustomerDirectoryRules.ShouldInclude(customer, new HashSet<Guid>()));
    }

    [Fact]
    public void ShouldInclude_LinkedAccountStillInCustomerRole()
    {
        var userId = Guid.NewGuid();
        var customer = new Customer { Name = "Portal Customer", UserId = userId };

        Assert.True(CustomerDirectoryRules.ShouldInclude(customer, new HashSet<Guid> { userId }));
    }

    [Fact]
    public void ShouldExclude_LinkedAccountPromotedToEmployeeRole()
    {
        var formerCustomerUserId = Guid.NewGuid();
        var ownerUserId = Guid.NewGuid();
        var customer = new Customer { Name = "Promoted Owner", UserId = formerCustomerUserId };

        // The linked account no longer appears among users assigned to Customer.
        var customerRoleUserIds = new HashSet<Guid> { ownerUserId };

        Assert.False(CustomerDirectoryRules.ShouldInclude(customer, customerRoleUserIds));
    }

    [Fact]
    public void ShouldInclude_ProtectedWalkInCustomer()
    {
        var customer = new Customer
        {
            Name = WalkInCustomerProvisioning.SystemCustomerName,
            IsWalkIn = true
        };

        Assert.True(CustomerDirectoryRules.ShouldInclude(customer, new HashSet<Guid>()));
    }
}
