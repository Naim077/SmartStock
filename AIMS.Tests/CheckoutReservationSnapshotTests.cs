using AIMS.Entities;
using Xunit;

namespace AIMS.Tests;

public sealed class CheckoutReservationSnapshotTests
{
    [Fact]
    public void SerializeAndTryParse_RoundTripsReservationAndBatchAllocations()
    {
        var snapshot = new CheckoutReservationSnapshot
        {
            CheckoutKey = Guid.NewGuid(),
            Status = "Reserved",
            ExpiresUtc = DateTime.UtcNow.AddMinutes(30),
            FulfilmentType = "Pickup",
            PickupLocationName = "Dhaka Branch",
            PickupLocationAddress = "Dhaka",
            Allocations = new List<CheckoutBatchAllocation>
            {
                new() { ProductBatchId = 123, Quantity = 2.5m },
                new() { ProductBatchId = 456, Quantity = 1m }
            }
        };

        var parsed = CheckoutReservationSnapshot.TryParse(snapshot.Serialize());

        Assert.NotNull(parsed);
        Assert.Equal(snapshot.CheckoutKey, parsed!.CheckoutKey);
        Assert.Equal("Reserved", parsed.Status);
        Assert.Equal("Pickup", parsed.FulfilmentType);
        Assert.Equal(3.5m, parsed.Allocations.Sum(x => x.Quantity));
        Assert.Equal(2, parsed.Allocations.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{\"Kind\":\"Other\",\"Version\":1,\"CheckoutKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"Kind\":\"CustomerCheckoutReservation\",\"Version\":2,\"CheckoutKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    public void TryParse_RejectsInvalidOrUnsupportedSnapshots(string value)
    {
        Assert.Null(CheckoutReservationSnapshot.TryParse(value));
    }
}
