using System;
using System.Collections.Generic;
using System.Linq;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Infrastructure.Adapters;

public class EngineAdapterRegistry : IEngineAdapterRegistry
{
    private readonly IEnumerable<IDatabaseEngineAdapter> _adapters;

    private readonly IEnginePreflight _preflight;
    public EngineAdapterRegistry(IEnumerable<IDatabaseEngineAdapter> adapters, IEnginePreflight preflight)
    {
        _adapters = adapters;
        _preflight = preflight;
    }

    public IEnginePreflight GetPreflight(DatabaseEngine engine) => _preflight;

    public EngineCapabilities GetStaticCapabilities(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Postgresql => new EngineCapabilities { SupportsLogicalBackup = true, SupportsPhysicalBackup = true, SupportsIncrementalBackup = true, SupportsCloneRestore = true, SupportsSchemaBrowser = true, SupportsSqlClient = true, RequiresWalArchive = true, Notes = ["PITR readiness is unknown until preflight runs."] },
        DatabaseEngine.Mysql or DatabaseEngine.Mariadb => new EngineCapabilities { SupportsLogicalBackup = true, SupportsPhysicalBackup = true, SupportsIncrementalBackup = true, SupportsCloneRestore = true, SupportsSchemaBrowser = true, SupportsSqlClient = true, RequiresBinlog = true, Notes = ["PITR readiness is unknown until preflight runs."] },
        DatabaseEngine.Mongodb => new EngineCapabilities { SupportsLogicalBackup = true, SupportsCloneRestore = true, SupportsSchemaBrowser = true, SupportsSqlClient = true, RequiresReplicaSet = true, Notes = ["PITR readiness is unknown until preflight runs."] },
        DatabaseEngine.Cassandra => new EngineCapabilities { SupportsPhysicalBackup = true, SupportsCloneRestore = true, SupportsSchemaBrowser = true, SupportsSqlClient = true, RequiresCommitlogArchive = true, Notes = ["PITR readiness is unknown until preflight runs."] },
        _ => new EngineCapabilities { Notes = ["Engine readiness is unknown."] }
    };

    public IDatabaseEngineAdapter GetAdapter(DatabaseEngine engine)
    {
        var adapter = _adapters.FirstOrDefault(a => a.Engine == engine);
        
        if (adapter == null)
        {
            throw new NotSupportedException($"No adapter registered for engine: {engine}");
        }

        return adapter;
    }
}
