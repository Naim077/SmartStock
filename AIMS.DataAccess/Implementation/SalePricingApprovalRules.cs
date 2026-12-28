using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public sealed record SalePricingApprovalAssessment(
    bool HasDiscount,
    bool HasBelowCostLine,
    string SnapshotJson,
    byte[] PayloadHash)
{
    public bool RequiresApproval => HasDiscount || HasBelowCostLine;
}

/// <summary>
/// Shared pricing assessment used both when an Owner/Manager approves a sale
/// and again inside the serializable inventory posting transaction. Including
/// the live unit cost in the snapshot prevents an old approval being reused
/// after inventory valuation changes.
/// </summary>
public static class SalePricingApprovalRules
{
    public static SalePricingApprovalAssessment Assess(
        Sale sale,
        int versionNo,
        IReadOnlyCollection<SaleLine> lines,
        IReadOnlyDictionary<long, decimal> unitCosts)
    {
        ArgumentNullException.ThrowIfNull(sale);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(unitCosts);

        var snapshots = lines
            .OrderBy(line => line.LineId)
            .Select(line =>
            {
                if (line.Quantity <= 0m)
                    throw new InvalidOperationException("Sale quantities must be positive before pricing approval.");

                var unitCost = Money(unitCosts.GetValueOrDefault(line.ProductId));
                var netUnitPrice = Money(line.NetAmount / line.Quantity);
                var totalDiscount = Money(line.ExplicitDiscountAmount + line.InvoiceDiscountAllocation);

                return new SalePricingLineSnapshot(
                    line.LineId,
                    line.ProductId,
                    line.Quantity,
                    line.UnitPrice,
                    line.GrossAmount,
                    totalDiscount,
                    line.NetAmount,
                    unitCost,
                    netUnitPrice,
                    netUnitPrice < unitCost);
            })
            .ToList();

        var hasDiscount = snapshots.Any(line => line.DiscountAmount > 0m);
        var hasBelowCost = snapshots.Any(line => line.IsBelowCost);

        var payload = new SalePricingApprovalSnapshot(
            sale.DocumentId,
            versionNo,
            sale.CustomerId,
            sale.WarehouseId,
            Money(sale.TotalAmount),
            hasDiscount,
            hasBelowCost,
            snapshots);

        var json = JsonSerializer.Serialize(payload);
        return new SalePricingApprovalAssessment(
            hasDiscount,
            hasBelowCost,
            json,
            SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed record SalePricingApprovalSnapshot(
        long DocumentId,
        int VersionNo,
        long CustomerId,
        long WarehouseId,
        decimal TotalAmount,
        bool HasDiscount,
        bool HasBelowCostLine,
        IReadOnlyList<SalePricingLineSnapshot> Lines);

    private sealed record SalePricingLineSnapshot(
        long LineId,
        long ProductId,
        decimal Quantity,
        decimal UnitPrice,
        decimal GrossAmount,
        decimal DiscountAmount,
        decimal NetAmount,
        decimal UnitCost,
        decimal NetUnitPrice,
        bool IsBelowCost);
}

/// <summary>
/// Reads the posted customer sub-ledger net balance. Reversal documents offset
/// their original posted entries, so both Posted and Reversed source documents
/// are included. Pending/failed payment documents have no ledger posting and
/// are therefore excluded.
/// </summary>
public static class CustomerLedgerBalance
{
    public static async Task<decimal> GetOutstandingAsync(
        ApplicationDbContext db,
        long customerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var entries = await (
            from entry in db.AccountEntries.AsNoTracking()
            join posting in db.Postings.AsNoTracking()
                on entry.PostingId equals posting.PostingId
            join document in db.Documents.AsNoTracking()
                on posting.DocumentId equals document.DocumentId
            where entry.CustomerId == customerId &&
                  (document.Status == "Posted" || document.Status == "Paid" || document.Status == "Reversed")
            select new { entry.Side, entry.Amount })
            .ToListAsync(cancellationToken);

        var debit = entries
            .Where(entry => entry.Side.Equals("Debit", StringComparison.OrdinalIgnoreCase))
            .Sum(entry => entry.Amount);
        var credit = entries
            .Where(entry => entry.Side.Equals("Credit", StringComparison.OrdinalIgnoreCase))
            .Sum(entry => entry.Amount);

        return decimal.Round(debit - credit, 2, MidpointRounding.AwayFromZero);
    }
}
