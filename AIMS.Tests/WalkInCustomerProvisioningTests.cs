using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using Xunit;

namespace AIMS.Tests;

public sealed class WalkInCustomerProvisioningTests
{
    [Fact]
    public void Create_ReturnsAnActiveProtectedWalkInAccount()
    {
        var customer = WalkInCustomerProvisioning.Create();

        Assert.Equal(WalkInCustomerProvisioning.SystemCustomerName, customer.Name);
        Assert.True(customer.IsWalkIn);
        Assert.True(customer.IsActive);
        Assert.Equal(0m, customer.CreditLimit);
        Assert.Null(customer.UserId);
    }

    [Fact]
    public void EnsureRequiredState_RepairsLegacyInactiveWalkInAccount()
    {
        var linkedUserId = Guid.NewGuid();
        var customer = new Customer
        {
            CustomerId = 42,
            Name = "Old Walk In",
            IsWalkIn = true,
            IsActive = false,
            CreditLimit = 500m,
            UserId = linkedUserId
        };

        var changed = WalkInCustomerProvisioning.EnsureRequiredState(customer);

        Assert.True(changed);
        Assert.Equal(WalkInCustomerProvisioning.SystemCustomerName, customer.Name);
        Assert.True(customer.IsWalkIn);
        Assert.True(customer.IsActive);
        Assert.Equal(0m, customer.CreditLimit);
        Assert.Null(customer.UserId);
    }

    [Fact]
    public void EnsureRequiredState_DoesNotWriteAnAlreadyValidSystemAccount()
    {
        var customer = WalkInCustomerProvisioning.Create();

        var changed = WalkInCustomerProvisioning.EnsureRequiredState(customer);

        Assert.False(changed);
    }

    [Fact]
    public void RepairedWalkInAccount_StillRequiresFullCashSettlement()
    {
        var customer = new Customer
        {
            CustomerId = 43,
            Name = "Legacy Walk-in",
            IsWalkIn = true,
            IsActive = false,
            CreditLimit = 250m,
            UserId = Guid.NewGuid()
        };

        WalkInCustomerProvisioning.EnsureRequiredState(customer);

        Assert.Equal(
            125m,
            WalkInCheckoutRules.ResolveCheckoutPaymentAmount(customer, 125m, 20m));
        Assert.True(WalkInCheckoutRules.IsValidPaymentMethod(customer, "Cash"));
        Assert.False(WalkInCheckoutRules.IsValidPaymentMethod(customer, "BankTransfer"));
        Assert.True(WalkInCheckoutRules.IsFullyPaid(customer, 125m, 125m));
        Assert.False(WalkInCheckoutRules.IsFullyPaid(customer, 125m, 124m));
    }
}
