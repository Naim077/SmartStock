using AIMS.Entities;

namespace AIMS.Facade.Interface;

public interface IAuditLogFacade
{
    Task<List<AuditLog>> GetAuditLogsAsync();
    Task<AuditLog?> GetAuditLogByIdAsync(long auditLogId);
    Task AddAuditLogAsync(AuditLog auditLog);
}
