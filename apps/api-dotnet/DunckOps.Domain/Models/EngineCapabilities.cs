using System.Collections.Generic;

namespace DunckOps.Domain.Models;

public class EngineCapabilities
{
    public static EngineCapabilities FromPreflight(Enums.DatabaseEngine engine, EnginePreflightResult result) => new()
    {
        Preflight = result,
        SupportsPitr = result.SupportsPitr,
        SupportsLogicalBackup = true,
        SupportsPhysicalBackup = engine != Enums.DatabaseEngine.Mongodb,
        SupportsIncrementalBackup = engine != Enums.DatabaseEngine.Mongodb,
        SupportsCloneRestore = true,
        SupportsSchemaBrowser = true,
        SupportsSqlClient = true,
        RequiresReplicaSet = engine == Enums.DatabaseEngine.Mongodb,
        RequiresWalArchive = engine == Enums.DatabaseEngine.Postgresql,
        RequiresBinlog = engine is Enums.DatabaseEngine.Mysql or Enums.DatabaseEngine.Mariadb,
        Notes = result.Checks.Where(c => !c.Passed).Select(c => c.Message).ToList()
    };
    public EnginePreflightResult? Preflight { get; set; }
    public bool SupportsLogicalBackup { get; set; }
    public bool SupportsPhysicalBackup { get; set; }
    public bool SupportsIncrementalBackup { get; set; }
    public bool SupportsPitr { get; set; }
    public bool SupportsCloneRestore { get; set; }
    public bool SupportsSchemaBrowser { get; set; }
    public bool SupportsSqlClient { get; set; }
    public bool RequiresReplicaSet { get; set; }
    public bool RequiresWalArchive { get; set; }
    public bool RequiresBinlog { get; set; }
    public bool RequiresCommitlogArchive { get; set; }
    public List<string> Notes { get; set; } = new List<string>();
}
