using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

public static class CompanyQuotaUsage
{
    public static async Task<int> DatabasesAsync(IApplicationDbContext context, Guid companyId, CancellationToken ct)
    {
        var databases = await context.DatabaseInstances.AsNoTracking().CountAsync(d => d.CompanyId == companyId && !d.IsTemporary, ct);
        // Provision/import jobs use temporary PG sources, but reserve a permanent slot.
        var pending = await context.RestoreJobs.AsNoTracking().CountAsync(r => r.CompanyId == companyId &&
            r.Status != JobStatus.Completed && r.Status != JobStatus.Failed && r.Status != JobStatus.DeadLetter && r.Status != JobStatus.Cancelled && r.SourceDataDirectory != null &&
            !r.IsValidation && !r.IsClone &&
            (r.SourceDataDirectory.Contains("\"SourceMode\":\"provision_clean\"") || r.SourceDataDirectory.Contains("\"SourceMode\":\"connection_import\"")) &&
            r.TargetDatabaseId == null, ct);
        var engineSources = context is IEngineDbContext engines
            ? await engines.EngineSources.AsNoTracking().CountAsync(s => s.CompanyId == companyId &&
                (s.IsActive && (s.State == "active" || s.State == "reserved") || s.State == "reconciliation_required") &&
                (s.DatabaseInstanceId == null || !context.DatabaseInstances.Any(d => d.Id == s.DatabaseInstanceId &&
                    d.CompanyId == companyId && !d.IsTemporary)), ct)
            : 0;
        var remotePostgres = context is IServerAgentDbContext agents
            ? await agents.RemotePostgresProvisions.AsNoTracking().CountAsync(x => x.CompanyId == companyId, ct)
            : 0;
        var remotePostgresRestores = context is IServerAgentDbContext agentRestores
            // A failed operation may still own a running cluster or partial volume. No release workflow exists yet.
            ? await agentRestores.RemotePostgresRestores.AsNoTracking().CountAsync(x => x.CompanyId == companyId, ct)
            : 0;
        var remoteRecoveries = context is IServerAgentDbContext agentRecoveries
            ? await agentRecoveries.RemotePostgresRecoveries.AsNoTracking().CountAsync(x => x.CompanyId == companyId, ct)
            : 0;
        var remoteStandbys = context is IServerAgentDbContext agentStandbys
            ? await agentStandbys.RemotePostgresStandbys.AsNoTracking().CountAsync(x => x.CompanyId == companyId, ct)
            : 0;
        return checked(databases + pending + engineSources + remotePostgres + remotePostgresRestores + remoteRecoveries + remoteStandbys);
    }

    // MySQL, MariaDB, MongoDB and Cassandra databases (managed, external and remote), plus native sources still reserved
    // or under reconciliation without a permanent database row. PostgreSQL never counts here.
    public static async Task<int> NativeDatabasesAsync(IApplicationDbContext context, Guid companyId, CancellationToken ct)
    {
        var databases = await context.DatabaseInstances.AsNoTracking().CountAsync(d => d.CompanyId == companyId && !d.IsTemporary &&
            d.Engine != DatabaseEngine.Postgresql, ct);
        var engineSources = context is IEngineDbContext engines
            ? await engines.EngineSources.AsNoTracking().CountAsync(s => s.CompanyId == companyId && s.Engine != "postgresql" &&
                (s.IsActive && (s.State == "active" || s.State == "reserved") || s.State == "reconciliation_required") &&
                (s.DatabaseInstanceId == null || !context.DatabaseInstances.Any(d => d.Id == s.DatabaseInstanceId &&
                    d.CompanyId == companyId && !d.IsTemporary)), ct)
            : 0;
        return checked(databases + engineSources);
    }

    public static async Task<int> ServersAsync(IApplicationDbContext context, Guid companyId, CancellationToken ct)
    {
        var servers = await context.Servers.AsNoTracking().CountAsync(s => s.CompanyId == companyId, ct);
        var unboundHosts = context is IEngineDbContext engines
            ? await engines.EngineHosts.AsNoTracking().Where(h => h.CompanyId == companyId && h.IsActive && h.ServerId == null)
                .Select(h => h.AgentId).Distinct().CountAsync(ct)
            : 0;
        return checked(servers + unboundHosts);
    }
}
