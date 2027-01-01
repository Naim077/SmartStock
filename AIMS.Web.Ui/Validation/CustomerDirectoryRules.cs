using AIMS.Entities;

namespace AIMS.Web.Ui.Validation;

/// <summary>
/// Keeps the customer directory aligned with Identity roles. Customer records
/// linked to accounts that have been promoted to employee roles remain in the
/// database for historical invoices and receivables, but are not active customer
/// profiles while their linked account is no longer in the Customer role.
/// </summary>
public static class CustomerDirectoryRules
{
    public static bool ShouldInclude(
        Customer customer,
        IReadOnlySet<Guid> customerRoleUserIds)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(customerRoleUserIds);

        // Business customers without portal logins and the protected Walk-in
        // profile remain visible in the directory.
        return customer.IsWalkIn ||
               !customer.UserId.HasValue ||
               customerRoleUserIds.Contains(customer.UserId.Value);
    }
}
