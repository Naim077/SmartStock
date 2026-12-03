using AIMS.DataAccess.Interface;
using AIMS.Entities;
using AIMS.Facade.Interface;

namespace AIMS.Facade.Implementation;

public class WarehouseFacade : IWarehouseFacade
{
    private readonly IWarehouseRepository _repository;

    public WarehouseFacade(IWarehouseRepository repository) => _repository = repository;

    public Task<List<Warehouse>> GetWarehousesAsync(bool includeInactive = false) =>
        _repository.GetAllAsync(includeInactive);

    public Task<Warehouse?> GetWarehouseByIdAsync(long warehouseId) =>
        _repository.GetByIdAsync(warehouseId);

    public async Task AddWarehouseAsync(Warehouse warehouse)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        warehouse.Code = warehouse.Code.Trim().ToUpperInvariant();
        warehouse.Name = warehouse.Name.Trim();
        warehouse.Address = string.IsNullOrWhiteSpace(warehouse.Address) ? null : warehouse.Address.Trim();
        await _repository.AddAsync(warehouse);
    }

    public async Task<bool> UpdateWarehouseAsync(Warehouse warehouse)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        var existing = await _repository.GetByIdAsync(warehouse.WarehouseId);
        if (existing == null)
            return false;

        warehouse.Code = warehouse.Code.Trim().ToUpperInvariant();
        warehouse.Name = warehouse.Name.Trim();
        warehouse.Address = string.IsNullOrWhiteSpace(warehouse.Address) ? null : warehouse.Address.Trim();
        await _repository.UpdateAsync(warehouse);
        return true;
    }

    public Task<List<WarehouseUserAssignment>> GetAssignmentsForUserAsync(Guid userId) =>
        _repository.GetAssignmentsForUserAsync(userId);

    public Task<List<long>> GetAssignedWarehouseIdsAsync(Guid userId) =>
        _repository.GetAssignedWarehouseIdsAsync(userId);

    public Task<List<Guid>> GetAssignedUserIdsForWarehouseAsync(long warehouseId) =>
        _repository.GetAssignedUserIdsForWarehouseAsync(warehouseId);

    public Task<bool> ReplaceAssignmentsForUserAsync(Guid userId, IReadOnlyCollection<long> warehouseIds, long? primaryWarehouseId = null) =>
        _repository.ReplaceAssignmentsForUserAsync(userId, warehouseIds, primaryWarehouseId);
}
