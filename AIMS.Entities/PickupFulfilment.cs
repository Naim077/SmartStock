using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Entities;

[Table("PickupFulfilment", Schema = "ss")]
[Index(nameof(SaleId), IsUnique = true)]
[Index(nameof(WarehouseId), nameof(Status))]
public sealed class PickupFulfilment
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long PickupFulfilmentId { get; set; }

    public long SaleId { get; set; }
    public long WarehouseId { get; set; }

    [Required, StringLength(200)]
    public string PickupLocationNameSnapshot { get; set; } = string.Empty;

    [Required, StringLength(500)]
    public string PickupLocationAddressSnapshot { get; set; } = string.Empty;

    [Required, StringLength(40)]
    public string Status { get; set; } = PickupFulfilmentStatuses.AwaitingPreparation;

    public DateTime CreatedUtc { get; set; }
    public DateTime? ReadyUtc { get; set; }
    public Guid? ReadyByUserId { get; set; }
    public DateTime? CollectedUtc { get; set; }
    public Guid? CollectedByUserId { get; set; }

    [StringLength(500)]
    public string? CollectionNote { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;
}

public static class PickupFulfilmentStatuses
{
    public const string AwaitingPreparation = "AwaitingPreparation";
    public const string ReadyForPickup = "ReadyForPickup";
    public const string Collected = "Collected";

    public static bool CanTransition(string current, string next) =>
        (current == AwaitingPreparation && next == ReadyForPickup) ||
        (current == ReadyForPickup && next == Collected);
}
