using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Interfaces;

public interface IEngineDbContext : IApplicationDbContext
{
    DbSet<EngineHost> EngineHosts { get; }
    DbSet<EngineSource> EngineSources { get; }
    DbSet<EngineOperationExecution> EngineOperationExecutions { get; }
    DbSet<EngineSnapshot> EngineSnapshots { get; }
    DbSet<EngineSnapshotReplica> EngineSnapshotReplicas { get; }
    DbSet<EngineArtifactLease> EngineArtifactLeases { get; }
    DbSet<EngineActor> EngineActors { get; }
    DbSet<ServerAgentBinding> ServerAgentBindings { get; }
}
