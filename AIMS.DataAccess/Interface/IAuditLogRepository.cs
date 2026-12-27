using AIMS.Entities;

namespace AIMS.DataAccess.Interface;

public interface IAuditLogRepository
{
    Task<List<AuditLog>> GetAllAsync();
    Task<AuditLog?> GetByIdAsync(long auditLogId);
    Task AddAsync(AuditLog auditLog);
}
