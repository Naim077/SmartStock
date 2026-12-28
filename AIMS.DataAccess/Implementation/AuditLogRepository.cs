using AIMS.DataAccess.Interface;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public sealed class AuditLogRepository : IAuditLogRepository
{
    private readonly ApplicationDbContext _dbContext;
    public AuditLogRepository(ApplicationDbContext dbContext) => _dbContext = dbContext;

    public Task<List<AuditLog>> GetAllAsync() =>
        _dbContext.AuditLogs.AsNoTracking()
            .OrderByDescending(x => x.OccurredUtc)
            .ThenByDescending(x => x.AuditLogId)
            .ToListAsync();

    public Task<AuditLog?> GetByIdAsync(long auditLogId) =>
        _dbContext.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.AuditLogId == auditLogId);

    public async Task AddAsync(AuditLog auditLog)
    {
        ArgumentNullException.ThrowIfNull(auditLog);
        await _dbContext.AuditLogs.AddAsync(auditLog);
        await _dbContext.SaveChangesAsync();
    }
}
