using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Application.Interfaces.Adapters;

public interface IDatabaseEngineAdapter
{
    DatabaseEngine Engine { get; }
    
    Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default);
    
    Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default);

    BackupPreviewResult GenerateBackupPreview(DatabaseInstance database);

    RestorePreviewResult GenerateRestorePreview(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, string? backupName = null);
}
