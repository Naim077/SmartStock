using AIMS.DataAccess.Interface;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public class WarehouseRepository : IWarehouseRepository
{
    private readonly ApplicationDbContext _db;

    public WarehouseRepository(ApplicationDbContext db) => _db = db;

    public async Task<List<Warehouse>> GetAllAsync(bool includeInactive = false)
    {
        var query = _db.Warehouses.AsNoTracking();
        if (!includeInactive)
            query = query.Where(x => x.IsActive);

        return await query.OrderBy(x => x.Name).ToListAsync();
    }

    public Task<Warehouse?> GetByIdAsync(long warehouseId) =>
        _db.Warehouses.FirstOrDefaultAsync(x => x.WarehouseId == warehouseId);

    public async Task AddAsync(Warehouse warehouse)
    {
        await _db.Warehouses.AddAsync(warehouse);
        await _db.SaveChangesAsync();
    }

    public async Task UpdateAsync(Warehouse warehouse)
    {
        _db.Warehouses.Update(warehouse);
        await _db.SaveChangesAsync();
    }

    public Task<List<WarehouseUserAssignment>> GetAssignmentsForUserAsync(Guid userId) =>
        _db.WarehouseUserAssignments
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.WarehouseId)
            .ToListAsync();

    public Task<List<long>> GetAssignedWarehouseIdsAsync(Guid userId) =>
        _db.WarehouseUserAssignments
            .Where(x => x.UserId == userId)
            .Select(x => x.WarehouseId)
            .ToListAsync();

    public Task<List<Guid>> GetAssignedUserIdsForWarehouseAsync(long warehouseId) =>
        _db.WarehouseUserAssignments
            .Where(x => x.WarehouseId == warehouseId)
            .Select(x => x.UserId)
            .ToListAsync();

    public async Task<bool> ReplaceAssignmentsForUserAsync(
        Guid userId,
        IReadOnlyCollection<long> warehouseIds,
        long? primaryWarehouseId = null)
    {
        var distinctIds = warehouseIds.Distinct().ToArray();
        if (distinctIds.Length != warehouseIds.Count)
            return false;

        var userExists = await _db.UserProfiles.AnyAsync(x => x.UserId == userId);
        if (!userExists)
            return false;

        var activeWarehouseIds = await _db.Warehouses
            .Where(x => x.IsActive && distinctIds.Contains(x.WarehouseId))
            .Select(x => x.WarehouseId)
            .ToListAsync();

        if (activeWarehouseIds.Count != distinctIds.Length)
            return false;

        if (distinctIds.Length > 0 &&
            (primaryWarehouseId.HasValue
                ? !distinctIds.Contains(primaryWarehouseId.Value)
                : false))
            return false;

        if (distinctIds.Length > 0 && !primaryWarehouseId.HasValue)
            primaryWarehouseId = distinctIds[0];

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var existing = await _db.WarehouseUserAssignments
                .Where(x => x.UserId == userId)
                .ToListAsync();

            _db.WarehouseUserAssignments.RemoveRange(existing);
            await _db.SaveChangesAsync();

            foreach (var warehouseId in distinctIds)
            {
                _db.WarehouseUserAssignments.Add(new WarehouseUserAssignment
                {
                    WarehouseId = warehouseId,
                    UserId = userId,
                    IsPrimary = warehouseId == primaryWarehouseId,
                    AssignedUtc = DateTime.UtcNow
                });
            }

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }
}
