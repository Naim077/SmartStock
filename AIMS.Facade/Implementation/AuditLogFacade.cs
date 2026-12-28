using AIMS.DataAccess.Interface;
using AIMS.Entities;
using AIMS.Facade.Interface;

namespace AIMS.Facade.Implementation;

public sealed class AuditLogFacade : IAuditLogFacade
{
    private readonly IAuditLogRepository _auditLogRepository;
    public AuditLogFacade(IAuditLogRepository auditLogRepository) => _auditLogRepository = auditLogRepository;

    public Task<List<AuditLog>> GetAuditLogsAsync() => _auditLogRepository.GetAllAsync();
    public Task<AuditLog?> GetAuditLogByIdAsync(long auditLogId) => _auditLogRepository.GetByIdAsync(auditLogId);

    public Task AddAuditLogAsync(AuditLog auditLog)
    {
        ArgumentNullException.ThrowIfNull(auditLog);
        return _auditLogRepository.AddAsync(auditLog);
    }
}
