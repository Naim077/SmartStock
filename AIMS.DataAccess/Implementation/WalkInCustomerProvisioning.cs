using AIMS.Entities;

namespace AIMS.DataAccess.Implementation;

/// <summary>
/// Keeps the protected POS Walk-in customer available for employee checkout.
/// Existing databases may contain a legacy Walk-in row that was archived before
/// the system account became protected.
/// </summary>
public static class WalkInCustomerProvisioning
{
    public const string SystemCustomerName = "Walk-in Customer";

    public static Customer Create() => new()
    {
        Name = SystemCustomerName,
        CreditLimit = 0m,
        IsWalkIn = true,
        IsActive = true,
        UserId = null
    };

    /// <summary>
    /// Repairs the server-owned fields on an existing Walk-in customer.
    /// Returns true when the entity was changed and must be saved.
    /// </summary>
    public static bool EnsureRequiredState(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);

        var changed = false;

        if (!string.Equals(customer.Name, SystemCustomerName, StringComparison.Ordinal))
        {
            customer.Name = SystemCustomerName;
            changed = true;
        }

        if (customer.CreditLimit != 0m)
        {
            customer.CreditLimit = 0m;
            changed = true;
        }

        if (!customer.IsWalkIn)
        {
            customer.IsWalkIn = true;
            changed = true;
        }

        if (!customer.IsActive)
        {
            customer.IsActive = true;
            changed = true;
        }

        if (customer.UserId.HasValue)
        {
            customer.UserId = null;
            changed = true;
        }

        return changed;
    }
}
