using System.Text.Json;

namespace AIMS.Entities;

/// <summary>
/// Immutable, versioned details for a customer checkout's exact batch reservation.
/// Stored in DocumentLine.SourceReference to avoid a second inventory ledger.
/// </summary>
public sealed class CheckoutReservationSnapshot
{
    public string Kind { get; set; } = "CustomerCheckoutReservation";
    public int Version { get; set; } = 1;
    public Guid CheckoutKey { get; set; }
    public string Status { get; set; } = "Reserved";
    public DateTime ExpiresUtc { get; set; }
    public string FulfilmentType { get; set; } = "Delivery";
    public string? DeliveryAddress { get; set; }
    public string? PickupLocationName { get; set; }
    public string? PickupLocationAddress { get; set; }
    public string? ReleaseReason { get; set; }
    public List<CheckoutBatchAllocation> Allocations { get; set; } = new();

    public static CheckoutReservationSnapshot? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        try
        {
            var snapshot = JsonSerializer.Deserialize<CheckoutReservationSnapshot>(value);
            return snapshot?.Kind == "CustomerCheckoutReservation" &&
                   snapshot.Version == 1 &&
                   snapshot.CheckoutKey != Guid.Empty
                ? snapshot
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this);
}

public sealed class CheckoutBatchAllocation
{
    public long ProductBatchId { get; set; }
    public decimal Quantity { get; set; }
}
