using AIMS.Entities;

namespace AIMS.DataAccess.Interface;

public interface IWarehouseRepository
{
    Task<List<Warehouse>> GetAllAsync(bool includeInactive = false);
    Task<Warehouse?> GetByIdAsync(long warehouseId);
    Task AddAsync(Warehouse warehouse);
    Task UpdateAsync(Warehouse warehouse);
    Task<List<WarehouseUserAssignment>> GetAssignmentsForUserAsync(Guid userId);
    Task<List<long>> GetAssignedWarehouseIdsAsync(Guid userId);
    Task<List<Guid>> GetAssignedUserIdsForWarehouseAsync(long warehouseId);
    Task<bool> ReplaceAssignmentsForUserAsync(Guid userId, IReadOnlyCollection<long> warehouseIds, long? primaryWarehouseId = null);
}
