using System.Collections.Concurrent;
using System.Text.Json;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

public sealed class EnginePitrReader(IEngineDbContext context, IEngineOperationRunner runner,
    IEngineInitialProtectionJobs protection) : IEnginePitrReader
{
    // Engines whose PITR window comes from a native snapshot + collector chain read through the agent.
    private static readonly string[] ChainEngines = ["cassandra", "mysql", "mariadb", "mongodb"];
    // Terminated chains never change: cache their window briefly so a status read does not start one runtime per chain.
    private static readonly ConcurrentDictionary<Guid, (DateTime At, EnginePitrWindow? Window)> ClosedWindows = new();

    public async Task<EnginePitrEvidence> ReadAsync(Guid companyId, Guid databaseId, CancellationToken ct)
    {
        var phase = (await protection.DescribeAsync(companyId, databaseId, ct)).Phase;
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s =>
            s.CompanyId == companyId && s.DatabaseInstanceId == databaseId && ChainEngines.Contains(s.Engine) && s.IsActive && s.State == "active", ct);
        if (source is null) return new(null, null, null, "unavailable", null, null, 0, phase);
        // EngineSource is instance-scoped (DatabaseName is empty); the managed keyspace lives on DatabaseInstance.
        var keyspace = await context.DatabaseInstances.AsNoTracking().Where(d => d.CompanyId == companyId && d.Id == databaseId)
            .Select(d => d.DatabaseName).SingleAsync(ct);
        var snapshot = await context.EngineSnapshots.AsNoTracking().Where(s => s.CompanyId == companyId &&
            s.SourceId == source.Id && s.Engine == source.Engine && s.RestoreValidated && s.State == "available")
            .OrderByDescending(s => s.NativeCreatedAtUtc).FirstOrDefaultAsync(ct);
        if (snapshot is null) return new(null, null, null, phase == "protection_chain_rebuilding" ? "rebuilding" : "pending", null, null, 0, phase);
        var cassandra = source.Engine == "cassandra";
        var completed = Completed(snapshot);
        var actor = await context.EngineActors.AsNoTracking().Where(a => a.CompanyId == companyId && a.SourceId == source.Id &&
            a.Engine == source.Engine && a.Kind == "collector")
            .OrderByDescending(a => a.CreatedAt).FirstOrDefaultAsync(ct);
        var evidence = new EnginePitrEvidence(snapshot.SnapshotId, completed, actor?.ActorId,
            phase == "protection_chain_rebuilding" ? "rebuilding" : "pending", null, null, 0, phase);
        if (actor is null) return evidence;
        // A manually verified newer snapshot does not change the base of the running collection.
        var basis = actor.SnapshotId == snapshot.Id ? snapshot : await context.EngineSnapshots.AsNoTracking()
            .SingleOrDefaultAsync(s => s.CompanyId == companyId && s.SourceId == source.Id && s.Id == actor.SnapshotId &&
                s.Engine == source.Engine && s.RestoreValidated && s.State == "available", ct);
        if (basis is null) return evidence with { ChainState = "unavailable", Code = cassandra ? "cassandra_collection_state_unavailable" : null };
        var baseCompleted = Completed(basis);
        evidence = evidence with { CollectionSnapshotId = basis.SnapshotId, CollectionSnapshotCompletedAtUtc = baseCompleted };
        try
        {
            var target = await TargetAsync(companyId, source.HostId, ct);
            var response = await runner.ExecuteAsync(source.Engine, "collection-status",
                new(companyId, Guid.NewGuid(), cassandra
                    ? JsonSerializer.SerializeToElement(new { collectionId = actor.ActorId })
                    : JsonSerializer.SerializeToElement(new { collectionId = actor.ActorId, snapshotId = basis.SnapshotId })) { Target = target }, ct);
            var d = response.Result.Details;
            if (response.StatusCode != 200 || d.GetProperty("collectionId").GetGuid() != actor.ActorId || d.GetProperty("snapshotId").GetGuid() != basis.SnapshotId)
                throw new InvalidOperationException("collection_identity_invalid");
            if (!cassandra)
            {
                // Exclusive UTC cut: the runtime reports its own base completion and the newest durable boundary.
                var nativeBase = d.GetProperty("snapshotCompletedAtUtc").GetDateTimeOffset().UtcDateTime;
                DateTime? nativeEnd = d.GetProperty("coverageEndUtc").ValueKind == JsonValueKind.String
                    ? d.GetProperty("coverageEndUtc").GetDateTimeOffset().UtcDateTime : null;
                var units = d.TryGetProperty("sealedFiles", out var files) ? files.GetInt32() : d.GetProperty("batches").GetInt32();
                var chainState = phase == "protection_chain_rebuilding" ? "rebuilding" : response.Result.State;
                return evidence with { ChainState = chainState, CollectionSnapshotCompletedAtUtc = nativeBase,
                    CoverageEndUtc = chainState is "collecting" or "stopped" && nativeEnd > nativeBase ? nativeEnd : null, SealedSegmentCount = units };
            }
            if (d.GetProperty("snapshotManifestSha256").GetString() != basis.ManifestSha256 ||
                d.GetProperty("sourceContainerId").GetString() != source.ContainerId || d.GetProperty("keyspace").GetString() != keyspace)
                throw new InvalidOperationException("collection_identity_invalid");
            var code = d.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var count = d.GetProperty("sealedSegmentCount").GetInt32();
            DateTime? end = d.TryGetProperty("coverageEndUtc", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetDateTimeOffset().UtcDateTime : null;
            var state = response.Result.State == "running" ? "collecting" : response.Result.State;
            if (phase == "protection_chain_rebuilding") state = "rebuilding";
            // Failed/rebuilding chains never advertise readiness; dates only describe durably closed segments.
            return evidence with { ChainState = state, Code = CassandraOperationErrors.Known(code) ? code : code is null ? null : "collection_failed",
                CoverageEndUtc = (state is "collecting" or "stopped") && count >= 2 && end > baseCompleted ? end : null,
                SealedSegmentCount = count };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return evidence with { ChainState = evidence.ChainState == "rebuilding" ? "rebuilding" : "unavailable", Code = cassandra ? "cassandra_collection_state_unavailable" : null }; }
    }

    public async Task<IReadOnlyList<EnginePitrWindow>> ReadClosedWindowsAsync(Guid companyId, Guid databaseId, Guid? currentCollectionId, CancellationToken ct)
    {
        // Only binlog chains keep a restorable prefix after the event that ends them.
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId &&
            s.DatabaseInstanceId == databaseId && (s.Engine == "mysql" || s.Engine == "mariadb") && s.IsActive && s.State == "active", ct);
        if (source is null) return [];
        var actors = await context.EngineActors.AsNoTracking().Where(a => a.CompanyId == companyId && a.SourceId == source.Id &&
                a.Engine == source.Engine && a.Kind == "collector" && a.SnapshotId != null && a.ActorId != currentCollectionId)
            .OrderByDescending(a => a.CreatedAt).Take(3).ToListAsync(ct);
        var windows = new List<EnginePitrWindow>();
        ServerAgentExecutionTarget? target = null;
        var targetResolved = false;
        foreach (var actor in actors)
        {
            // An expired or deleted base snapshot removes the window even if the runtime still has the logs.
            var basis = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId &&
                s.SourceId == source.Id && s.Id == actor.SnapshotId && s.Engine == source.Engine && s.RestoreValidated && s.State == "available", ct);
            if (basis is null) continue;
            if (ClosedWindows.TryGetValue(actor.ActorId, out var cached) && cached.At > DateTime.UtcNow.AddMinutes(-10))
            {
                if (cached.Window is { } known) windows.Add(known);
                continue;
            }
            try
            {
                if (!targetResolved) { target = await TargetAsync(companyId, source.HostId, ct); targetResolved = true; }
                var response = await runner.ExecuteAsync(source.Engine, "collection-status",
                    new(companyId, Guid.NewGuid(), JsonSerializer.SerializeToElement(new { collectionId = actor.ActorId, snapshotId = basis.SnapshotId })) { Target = target }, ct);
                var d = response.Result.Details;
                var state = response.Result.State;
                if (response.StatusCode != 200 || state is not ("failed" or "stopped") ||
                    d.GetProperty("collectionId").GetGuid() != actor.ActorId || d.GetProperty("snapshotId").GetGuid() != basis.SnapshotId)
                    continue;
                var start = d.GetProperty("snapshotCompletedAtUtc").GetDateTimeOffset().UtcDateTime;
                DateTime? end = d.GetProperty("coverageEndUtc").ValueKind == JsonValueKind.String
                    ? d.GetProperty("coverageEndUtc").GetDateTimeOffset().UtcDateTime : null;
                EnginePitrWindow? window = end > start ? new(actor.ActorId, basis.SnapshotId, start, end.Value) : null;
                if (ClosedWindows.Count > 1000) ClosedWindows.Clear();
                ClosedWindows[actor.ActorId] = (DateTime.UtcNow, window);
                if (window is not null) windows.Add(window);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* An unreadable earlier chain is simply not offered. */ }
        }
        return windows;
    }

    private async Task<ServerAgentExecutionTarget?> TargetAsync(Guid companyId, Guid hostId, CancellationToken ct)
    {
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.CompanyId == companyId && h.Id == hostId, ct);
        if (host.ServerAgentBindingId is { } bindingId)
        {
            var binding = await context.ServerAgentBindings.AsNoTracking().SingleAsync(b => b.CompanyId == companyId &&
                b.Id == bindingId && b.ServerId == host.ServerId && b.IsActive && b.State == "active", ct);
            return new(companyId, binding.ServerId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }
        if (host.ServerId is { } serverId && await context.ServerAgentBindings.AsNoTracking()
            .AnyAsync(b => b.CompanyId == companyId && b.ServerId == serverId && b.IsActive, ct))
            throw new InvalidOperationException("binding_reconciliation_required");
        return null;
    }

    private static DateTime Completed(DunckOps.Domain.Entities.EngineSnapshot snapshot)
    {
        using var manifest = JsonDocument.Parse(snapshot.ManifestJson);
        return snapshot.Engine == "cassandra" && manifest.RootElement.TryGetProperty("completedAtUtc", out var at)
            ? at.GetDateTimeOffset().UtcDateTime : snapshot.NativeCreatedAtUtc;
    }
}
