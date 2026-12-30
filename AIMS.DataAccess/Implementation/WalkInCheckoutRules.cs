using AIMS.Entities;

namespace AIMS.DataAccess.Implementation;

/// <summary>
/// Shared, server-side checkout rules for the protected cash-only Walk-in account.
/// Named customers may use the configured payment/credit workflow.
/// </summary>
public static class WalkInCheckoutRules
{
    public static decimal ResolveCheckoutPaymentAmount(
        Customer customer,
        decimal saleTotal,
        decimal enteredPaymentAmount)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (saleTotal < 0m)
            throw new ArgumentOutOfRangeException(nameof(saleTotal), "The sale total cannot be negative.");

        // A negative amount is still rejected by the controller's model validation;
        // clamp here so validation can return the form instead of throwing mid-request.
        return Money(customer.IsWalkIn ? saleTotal : Math.Max(0m, enteredPaymentAmount));
    }

    public static bool RequiresFullCashPayment(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return customer.IsWalkIn;
    }

    public static bool IsValidPaymentMethod(Customer customer, string? method)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return customer.IsWalkIn
            ? string.Equals(method, "Cash", StringComparison.Ordinal)
            : method is "Cash" or "BankTransfer" or "Cheque" or "SSLCommerz";
    }

    public static bool IsFullyPaid(Customer customer, decimal saleTotal, decimal checkoutPaymentAmount)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (saleTotal < 0m || checkoutPaymentAmount < 0m)
            return false;

        return !customer.IsWalkIn ||
               Money(checkoutPaymentAmount) == Money(saleTotal);
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
