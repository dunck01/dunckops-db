using System.Text.Json;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

// Restore into a NEW managed database: create the destination without automatic protection, load the reconstructed
// data natively (restore-into), then start protection. Protection only starts after the load: a base snapshot taken
// mid-import would miss imported data, which never passes through the commitlog.
public sealed class EngineDatabaseRestoreJobs(
    IEngineDbContext context,
    IEncryptionService encryption,
    IBackgroundJobService background,
    IMediator mediator,
    IEngineOperationRunner runner,
    IEngineInitialProtectionJobs protection) : IEngineDatabaseRestoreJobs
{
    private const string JobType = "engine_database_restore";
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private sealed record Payload(Guid SourceDatabaseId, Guid UserId, string Engine, string Name, string Username,
        string EncryptedPassword, Guid SnapshotId, Guid? CollectionId, string? TargetTimeUtc, bool ProtectionConsent);

    public async Task<EngineDatabaseRestoreSchedule> ScheduleAsync(EngineDatabaseRestoreRequest request, CancellationToken cancellationToken)
    {
        var job = new JobExecution
        {
            CompanyId = request.CompanyId,
            ProjectId = request.ProjectId,
            Type = JobType,
            Status = JobStatus.Pending,
            QueueName = "backup",
            MaxRetries = 0,
            PayloadJson = JsonSerializer.Serialize(new Payload(request.SourceDatabaseId, request.UserId, request.Engine, request.Name,
                request.Username, encryption.Encrypt(request.Password), request.SnapshotId, request.CollectionId, request.TargetTimeUtc,
                request.ProtectionConsent), PayloadJson),
            ResultJson = Result("restore_scheduled", null, null)
        };
        context.JobExecutions.Add(job);
        await context.SaveChangesAsync(cancellationToken);
        try { background.EnqueueExecutionJob(job.Id, "backup"); }
        catch { /* The pending row stays visible; the operator can retry from the job. */ }
        return new(job.Id, "restore_scheduled");
    }

    public async Task<EngineDatabaseRestoreOutcome> ExecuteAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await context.JobExecutions.AsNoTracking().SingleAsync(j => j.Id == jobId && j.Type == JobType, cancellationToken);
        var payload = JsonSerializer.Deserialize<Payload>(job.PayloadJson!, PayloadJson)!;
        if (payload.Engine is not ("cassandra" or "mysql" or "mariadb" or "mongodb"))
            return Outcome(false, "restore_failed", "restore.engine_not_supported", null);
        var password = encryption.Decrypt(payload.EncryptedPassword);
        // The destination runs the source's engine version (protection images are pinned per version).
        var origin = await context.DatabaseInstances.AsNoTracking().SingleAsync(d => d.Id == payload.SourceDatabaseId && d.CompanyId == job.CompanyId, cancellationToken);

        // For Cassandra, verify the host has enough memory for BOTH the new destination node and the isolated restore
        // runtime BEFORE provisioning an empty container that would otherwise be left running after refusal.
        if (payload.Engine == "cassandra")
        {
            var originSource = await context.EngineSources.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == job.CompanyId &&
                s.DatabaseInstanceId == payload.SourceDatabaseId && s.Engine == "cassandra" && s.IsActive, cancellationToken);
            var originTarget = originSource is null ? null : await HostTarget(originSource, cancellationToken);
            var memoryRefusal = await runner.CheckCassandraRestoreMemoryAsync(originTarget, cancellationToken);
            if (!string.IsNullOrWhiteSpace(memoryRefusal))
                return Outcome(false, "restore_failed", memoryRefusal, null);
        }

        // 1. Destination: a new managed database with the operator's credentials, protection deferred.
        Guid destinationId;
        try
        {
            // Provisioning is serialized per company (quota lock taken before any effect): wait for it instead of failing.
            DunckOps.Application.DTOs
.DatabaseInstanceDto? created = null;
            for (var attempt = 0; created is null; attempt++)
            {
                try
                {
                    created = await mediator.Send(new CreateDatabaseInstanceCommand(job.CompanyId, payload.UserId, job.ProjectId!.Value,
                // A remote origin restores on its own server, where its agent keeps the snapshot and log chain.
                payload.Name, "docker", origin.Provider == DunckOps.Domain.Enums.DatabaseProvider.RemoteAgent ? origin.ServerId : null,
                null, null, payload.Engine, IsProvision: true,
                PostgresVersion: payload.Engine == "cassandra" ? null : Family(origin.Version), DbUsername: payload.Username,
                DbPassword: password, NativeProtectionIoAccepted: false), cancellationToken);
                }
                catch (DunckOps.Application.Common.Exceptions.ConflictException busy) when (busy.Code == "company_quota.busy" && attempt < 40)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
                }
            }
            destinationId = created.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Outcome(false, "restore_destination_failed", "restore.destination_create_failed", null);
        }
        var database = await context.DatabaseInstances.AsNoTracking().SingleAsync(d => d.Id == destinationId && d.CompanyId == job.CompanyId, cancellationToken);
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == job.CompanyId &&
            s.DatabaseInstanceId == destinationId && s.Engine == payload.Engine && s.IsActive && s.State == "active", cancellationToken);
        if (source is null)
            return await DestinationFailed(job.CompanyId, "restore.destination_not_registered", destinationId, cancellationToken);

        // 2. Native load of the reconstructed data into the destination keyspace.
        JsonElement parameters;
        if (payload.Engine == "cassandra")
            parameters = JsonSerializer.SerializeToElement(new
            {
                sourceContainer = source.ContainerId, keyspace = database.DatabaseName, username = payload.Username, password,
                snapshotId = payload.SnapshotId, collectionId = payload.CollectionId, targetTimeUtc = payload.TargetTimeUtc
            });
        else if (payload.Engine == "mongodb")
            parameters = JsonSerializer.SerializeToElement(new
            {
                sourceContainer = source.ContainerId, replicaSet = "rs0", username = payload.Username, password,
                snapshotId = payload.SnapshotId, collectionId = payload.CollectionId, targetTimeUtc = payload.TargetTimeUtc,
                sourceDatabase = origin.DatabaseName, targetDatabase = database.DatabaseName
            });
        else
        {
            // The isolated copy keeps the source's accounts: read it with the source's registered credentials.
            var originSource = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == job.CompanyId &&
                s.DatabaseInstanceId == payload.SourceDatabaseId && s.Engine == payload.Engine && s.IsActive, cancellationToken);
            if (originSource?.CredentialSecretId is not { } secretId)
                return await DestinationFailed(job.CompanyId, "restore.load_failed", destinationId, cancellationToken);
            var secret = await context.Secrets.AsNoTracking().SingleAsync(x => x.Id == secretId && x.CompanyId == job.CompanyId, cancellationToken);
            using var credentials = JsonDocument.Parse(encryption.Decrypt(secret.EncryptedValue));
            parameters = JsonSerializer.SerializeToElement(new
            {
                snapshotId = payload.SnapshotId, username = credentials.RootElement.GetProperty("username").GetString(),
                password = credentials.RootElement.GetProperty("password").GetString(),
                collectionId = payload.CollectionId, targetTimeUtc = payload.TargetTimeUtc,
                destinationContainer = source.ContainerId, destinationUsername = payload.Username, destinationPassword = password,
                sourceDatabase = origin.DatabaseName, destinationDatabase = database.DatabaseName
            });
        }
        EngineOperationResponse response;
        try
        {
            // The engine module rejects a busy agent (409) before any effect: wait for the gate instead of failing.
            var attempt = 0;
            while (true)
            {
                response = await runner.ExecuteAsync(payload.Engine, "restore-into",
                    new(job.CompanyId, Guid.NewGuid(), parameters) { Target = await HostTarget(source, cancellationToken) }, cancellationToken);
                if (response.StatusCode != 409 || ++attempt >= 40) break;
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await DestinationFailed(job.CompanyId, "restore.load_unconfirmed", destinationId, cancellationToken);
        }
        if (response.StatusCode != 200 || response.Result.State != "completed")
        {
            var code = response.Result.Details.ValueKind == JsonValueKind.Object && response.Result.Details.TryGetProperty("code", out var c) &&
                c.ValueKind == JsonValueKind.String && (CassandraOperationErrors.Known(c.GetString()) || EngineRestoreErrors.Codes.Contains(c.GetString()!))
                ? c.GetString()! : "restore.load_failed";
            // The destination and its partial content are preserved as evidence; the source is untouched.
            return await DestinationFailed(job.CompanyId, code, destinationId, cancellationToken);
        }
        var details = response.Result.Details;

        // 3. Protection of the restored database (snapshot -> verify -> collection), now that the data is final.
        var phase = "restore_completed";
        if (payload.ProtectionConsent)
        {
            try
            {
                await protection.RestartAsync(new EngineInitialProtectionRequest(job.CompanyId, payload.UserId, job.ProjectId!.Value,
                    destinationId, source.Id, payload.Engine, database.Version, true), cancellationToken);
                phase = "restore_completed_protection_started";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                phase = "restore_completed_protection_pending";
            }
        }
        return new(true, phase, null, JsonSerializer.Serialize(new
        {
            phase, destinationDatabaseId = destinationId, sourceDatabaseId = payload.SourceDatabaseId, snapshotId = payload.SnapshotId,
            collectionId = payload.CollectionId, targetTimeUtc = payload.TargetTimeUtc,
            restoredDataset = JsonSerializer.Deserialize<JsonElement>(details.GetProperty("targetDataset").GetRawText()),
            productionReady = false
        }));
    }

    // Provisioning takes the engine family (8.4, 11.4, 8.0); the observed server version carries build suffixes.
    private static string? Family(string? version) =>
        version is null ? null : System.Text.RegularExpressions.Regex.Match(version, @"^\d+\.\d+") is { Success: true } m ? m.Value : version;

    private async Task<ServerAgentExecutionTarget?> HostTarget(EngineSource source, CancellationToken ct)
    {
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.Id == source.HostId && h.CompanyId == source.CompanyId, ct);
        if (host.ServerAgentBindingId is { } bindingId)
        {
            var binding = await context.ServerAgentBindings.AsNoTracking().SingleAsync(b => b.Id == bindingId &&
                b.CompanyId == source.CompanyId && b.ServerId == host.ServerId && b.IsActive && b.State == "active", ct);
            return new(source.CompanyId, binding.ServerId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }
        return null;
    }

    // A failed load preserves the destination as evidence. Its protection job (created without consent) must say
    // why nothing is protected instead of a generic missing-consent message.
    private async Task<EngineDatabaseRestoreOutcome> DestinationFailed(Guid companyId, string code, Guid destinationId, CancellationToken ct)
    {
        var lowerMarker = $"\"databaseId\":\"{destinationId:D}\"";
        var upperMarker = $"\"DatabaseId\":\"{destinationId:D}\"";
        var json = JsonSerializer.Serialize(new { phase = "protection_restore_failed", code, operationId = (Guid?)null, productionReady = false, protectedDatabase = false });
        var errorMessage = CassandraOperationErrors.Known(code) ? code : EngineInitialProtectionJobs.RestoreFailedMessage;
        await context.JobExecutions.Where(j => j.CompanyId == companyId && j.Type == "engine_initial_protection" && j.PayloadJson != null &&
                (j.PayloadJson.Contains(lowerMarker) || j.PayloadJson.Contains(upperMarker)) &&
                (j.Status == JobStatus.Pending || j.Status == JobStatus.Failed || j.Status == JobStatus.Cancelled))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, JobStatus.Failed).SetProperty(j => j.ResultJson, json)
                .SetProperty(j => j.ErrorMessage, errorMessage).SetProperty(j => j.FinishedAt, (DateTime?)DateTime.UtcNow), ct);
        return Outcome(false, "restore_failed", code, destinationId);
    }
    private static EngineDatabaseRestoreOutcome Outcome(bool completed, string phase, string? code, Guid? destinationId) =>
        new(completed, phase, code, Result(phase, code, destinationId));

    private static string Result(string phase, string? code, Guid? destinationId) =>
        JsonSerializer.Serialize(new { phase, code, destinationDatabaseId = destinationId, productionReady = false });
}
