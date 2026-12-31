using AIMS.Entities;
using Xunit;

namespace AIMS.Tests;

public sealed class PickupFulfilmentWorkflowTests
{
    [Fact]
    public void Pickup_can_move_from_awaiting_preparation_to_ready()
    {
        Assert.True(PickupFulfilmentStatuses.CanTransition(
            PickupFulfilmentStatuses.AwaitingPreparation,
            PickupFulfilmentStatuses.ReadyForPickup));
    }

    [Fact]
    public void Pickup_can_move_from_ready_to_collected()
    {
        Assert.True(PickupFulfilmentStatuses.CanTransition(
            PickupFulfilmentStatuses.ReadyForPickup,
            PickupFulfilmentStatuses.Collected));
    }

    [Theory]
    [InlineData(PickupFulfilmentStatuses.AwaitingPreparation, PickupFulfilmentStatuses.Collected)]
    [InlineData(PickupFulfilmentStatuses.Collected, PickupFulfilmentStatuses.ReadyForPickup)]
    [InlineData(PickupFulfilmentStatuses.Collected, PickupFulfilmentStatuses.AwaitingPreparation)]
    [InlineData(PickupFulfilmentStatuses.ReadyForPickup, PickupFulfilmentStatuses.AwaitingPreparation)]
    public void Pickup_rejects_invalid_status_transitions(string current, string next)
    {
        Assert.False(PickupFulfilmentStatuses.CanTransition(current, next));
    }
}
