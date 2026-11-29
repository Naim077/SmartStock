using AIMS.Entities;

namespace AIMS.Facade.Interface;

public interface IWarehouseFacade
{
    Task<List<Warehouse>> GetWarehousesAsync(bool includeInactive = false);
    Task<Warehouse?> GetWarehouseByIdAsync(long warehouseId);
    Task AddWarehouseAsync(Warehouse warehouse);
    Task<bool> UpdateWarehouseAsync(Warehouse warehouse);
    Task<List<WarehouseUserAssignment>> GetAssignmentsForUserAsync(Guid userId);
    Task<List<long>> GetAssignedWarehouseIdsAsync(Guid userId);
    Task<List<Guid>> GetAssignedUserIdsForWarehouseAsync(long warehouseId);
    Task<bool> ReplaceAssignmentsForUserAsync(Guid userId, IReadOnlyCollection<long> warehouseIds, long? primaryWarehouseId = null);
}
