using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Jobs;

// Engine jobs keep their database references in the payload/result JSON (no foreign keys): resolve them for display.
public static class EngineJobRelations
{
    // Engine jobs are always created inside a project; a null project means the project was deleted.
    public static bool IsOrphan(string type, Guid? projectId) =>
        projectId is null && type.StartsWith("engine_", StringComparison.OrdinalIgnoreCase);

    // The referenced database no longer exists (deleted); no link is offered.
    public static string DeletedLabel => DunckOps.Application.Common.Helpers.LocalizedText.Select("(banco excluído)", "(deleted database)");

    // A job that started counts as one execution plus its retries.
    public static int Attempts(int retryCount, DateTime? startedAt) => retryCount + (startedAt.HasValue ? 1 : 0);

    public static (Guid? Database, Guid? Destination) Ids(string? payloadJson, string? resultJson)
    {
        var database = Find(payloadJson, "databaseId", "DatabaseId", "sourceDatabaseId", "SourceDatabaseId");
        var destination = Find(resultJson, "destinationDatabaseId", "DestinationDatabaseId");
        return (database, destination);
    }

    // Native engine operations reference only their source: map job -> execution source -> database.
    public static async Task<Dictionary<Guid, Guid>> OperationDatabasesAsync(object context, Guid companyId, IReadOnlyCollection<Guid> jobIds,
        CancellationToken cancellationToken)
    {
        if (jobIds.Count == 0 || context is not DunckOps.Application.Interfaces.IEngineDbContext engine) return new();
        var rows = await (from execution in engine.EngineOperationExecutions.AsNoTracking()
                          join source in engine.EngineSources.AsNoTracking() on execution.SourceId equals source.Id
                          where execution.CompanyId == companyId && jobIds.Contains(execution.JobExecutionId) && source.DatabaseInstanceId != null
                          select new { execution.JobExecutionId, DatabaseId = source.DatabaseInstanceId!.Value })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.JobExecutionId).ToDictionary(g => g.Key, g => g.First().DatabaseId);
    }

    private static Guid? Find(string? json, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var name in names)
                if (document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id))
                    return id;
        }
        catch (JsonException) { }
        return null;
    }
}
