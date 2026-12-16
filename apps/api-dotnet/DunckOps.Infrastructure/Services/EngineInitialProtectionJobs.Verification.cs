using System.Text.Json;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

// Recurring restore proof for native engines: capture a new snapshot and verify it by fingerprint in an isolated
// restore, exactly like the initial protection, but never stopping or starting the log collector.
public sealed partial class EngineInitialProtectionJobs
{
    public const string VerificationType = "engine_restore_verification";
    private sealed record VerificationPayload(Guid DatabaseId, Guid SourceId, Guid UserId, string Engine, DateTime? ExpiresAtUtc = null);

    private static bool VerificationFor(Guid databaseId, string? payloadJson) =>
        payloadJson != null && payloadJson.Contains($"\"databaseId\":\"{databaseId:D}\"", StringComparison.Ordinal);

    public async Task<Guid> RequestVerificationAsync(Guid companyId, Guid userId, Guid projectId, Guid databaseId, Guid sourceId,
        string engine, CancellationToken ct)
    {
        // One verification per database at a time; a second request joins the one already queued or running.
        var active = await context.JobExecutions.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.Type == VerificationType && j.PayloadJson != null &&
                j.PayloadJson.Contains($"\"databaseId\":\"{databaseId:D}\"") &&
                (j.Status == JobStatus.Pending || j.Status == JobStatus.Running))
            .Select(j => (Guid?)j.Id).FirstOrDefaultAsync(ct);
        if (active is { } existing) return existing;
        var job = new JobExecution
        {
            CompanyId = companyId,
            ProjectId = projectId,
            Type = VerificationType,
            Status = JobStatus.Pending,
            QueueName = "backup",
            MaxRetries = 0,
            PayloadJson = JsonSerializer.Serialize(new VerificationPayload(databaseId, sourceId, userId, engine, DateTime.UtcNow.AddHours(24)), PayloadJson),
            ResultJson = Result("verification_scheduled", null)
        };
        context.JobExecutions.Add(job);
        await context.SaveChangesAsync(ct);
        try { background.EnqueueExecutionJob(job.Id, "backup"); }
        catch { /* The pending row is dispatched again by the generic job reconciler. */ }
        return job.Id;
    }

    public async Task<EngineInitialProtectionView> ExecuteVerificationAsync(Guid jobId, CancellationToken ct)
    {
        var job = await context.JobExecutions.AsNoTracking().SingleAsync(j => j.Id == jobId && j.Type == VerificationType && j.Status == JobStatus.Running, ct);
        var payload = JsonSerializer.Deserialize<VerificationPayload>(job.PayloadJson ?? "", PayloadJson)
            ?? throw new InvalidOperationException("engine_restore_verification.payload_invalid");
        if ((payload.ExpiresAtUtc ?? job.CreatedAt.AddHours(24)) <= DateTime.UtcNow)
            return await Finish(jobId, false, "verification_failed", "verification_expired");
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == job.CompanyId &&
            s.Id == payload.SourceId && s.DatabaseInstanceId == payload.DatabaseId && s.Engine == payload.Engine && s.IsActive && s.State == "active", ct);
        if (source?.CredentialSecretId is not { } secretId)
            return await Finish(jobId, false, "verification_failed", "engine_source.inactive");
        // The snapshot takes the same brief locks the operator authorized for the initial protection.
        var consented = await context.JobExecutions.AsNoTracking()
            .Where(j => j.CompanyId == job.CompanyId && j.Type == "engine_initial_protection" && j.PayloadJson != null &&
                (j.PayloadJson.Contains($"\"databaseId\":\"{payload.DatabaseId:D}\"") || j.PayloadJson.Contains($"\"DatabaseId\":\"{payload.DatabaseId:D}\"")))
            .OrderByDescending(j => j.CreatedAt).Select(j => j.PayloadJson).FirstOrDefaultAsync(ct);
        if (consented is null || !Matches(payload.DatabaseId, consented) || JsonSerializer.Deserialize<Payload>(consented, PayloadJson) is not { Consent: true })
            return await Finish(jobId, false, "verification_failed", "protection_not_consented");

        var secret = await context.Secrets.AsNoTracking().SingleAsync(s => s.Id == secretId && s.CompanyId == job.CompanyId, ct);
        using var credentials = JsonDocument.Parse(encryption.Decrypt(secret.EncryptedValue));
        var username = credentials.RootElement.GetProperty("username").GetString()!;
        var password = credentials.RootElement.GetProperty("password").GetString()!;
        var keyspace = payload.Engine == "cassandra"
            ? await context.DatabaseInstances.AsNoTracking().Where(d => d.Id == payload.DatabaseId && d.CompanyId == job.CompanyId)
                .Select(d => d.DatabaseName).SingleOrDefaultAsync(ct)
            : null;

        var checkpoint = ReadAdmissionCheckpoint(job.ResultJson, "verification_scheduled");
        var snapshotId = checkpoint.SnapshotId ?? Guid.NewGuid();
        if (checkpoint.SnapshotId is null)
        {
            await SavePhase(jobId, "verification_running", snapshotId);
            var captured = await RunStep(SnapshotStep(job.CompanyId, payload.UserId, source, payload.Engine, keyspace, username, password, snapshotId), ct);
            if (RetryableRefusal(captured)) return await Defer(jobId, "verification_scheduled", refusedCode!);
            if (captured != StepResult.Completed)
                return await Finish(jobId, false, captured == StepResult.Uncertain ? "verification_reconciliation_required" : "verification_failed",
                    captured == StepResult.Uncertain ? "engine_job.native_completion_unknown" :
                    captured == StepResult.WaitingForSchema ? "cassandra_waiting_for_schema" : refusedCode ?? "verification_capture_failed", snapshotId);
        }

        var verify = payload.Engine is "mongodb" or "cassandra"
            ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "verify-restore",
                JsonSerializer.SerializeToElement(new { snapshotId }), null, false, Guid.NewGuid())
            : new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "verify-restore",
                JsonSerializer.SerializeToElement(new { snapshotId, username, password }), null, false, Guid.NewGuid());
        var verified = await RunStep(verify, ct);
        if (RetryableRefusal(verified)) return await Defer(jobId, "verification_scheduled", refusedCode!, snapshotId: snapshotId);
        if (verified != StepResult.Completed)
            return await Finish(jobId, false, verified == StepResult.Uncertain ? "verification_reconciliation_required" : "verification_failed",
                verified == StepResult.Uncertain ? "engine_job.native_completion_unknown" : refusedCode ?? "verification_restore_failed", snapshotId);
        return await Finish(jobId, true, "verification_passed", "verified", snapshotId);
    }

    private static EngineJobSubmission SnapshotStep(Guid companyId, Guid userId, EngineSource source, string engine, string? keyspace,
        string username, string password, Guid snapshotId) => engine switch
    {
        "cassandra" => new(companyId, userId, source.Id, engine, "snapshot",
            JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, keyspace, username, password }), source.StorageConfigId, true, snapshotId),
        "mongodb" => new(companyId, userId, source.Id, engine, "snapshot",
            JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, replicaSet = "rs0", username, password }), source.StorageConfigId, true, snapshotId),
        _ => new(companyId, userId, source.Id, engine, "physical-snapshot",
            JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, username, password, allowBriefLocks = true }), source.StorageConfigId, true, snapshotId)
    };

    [Hangfire.AutomaticRetry(Attempts = 0)]
    [Hangfire.DisableConcurrentExecution(600)]
    public async Task ScheduleVerificationsAsync(CancellationToken ct)
    {
        var engines = new[] { "cassandra", "mysql", "mariadb", "mongodb" }.Where(FlagsReady).ToArray();
        if (engines.Length == 0) return;
        var candidates = await (from source in context.EngineSources.AsNoTracking()
            join database in context.DatabaseInstances.AsNoTracking() on source.DatabaseInstanceId equals database.Id
            where engines.Contains(source.Engine) && source.IsActive && source.State == "active" && database.IsActive &&
                database.NativeVerificationSchedule != "manual"
            select new { source.CompanyId, source.ProjectId, SourceId = source.Id, source.Engine, DatabaseId = database.Id, database.NativeVerificationSchedule, database.NativeVerificationCron, database.NativeScheduleChangedAtUtc })
            .ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            // Only databases whose protection finished; the initial protection already proved its own base snapshot.
            var protection = await context.JobExecutions.AsNoTracking()
                .Where(j => j.CompanyId == candidate.CompanyId && j.Type == "engine_initial_protection" && j.PayloadJson != null &&
                    (j.PayloadJson.Contains($"\"databaseId\":\"{candidate.DatabaseId:D}\"") || j.PayloadJson.Contains($"\"DatabaseId\":\"{candidate.DatabaseId:D}\"")))
                .OrderByDescending(j => j.CreatedAt).Select(j => new { j.Status, j.PayloadJson }).FirstOrDefaultAsync(ct);
            if (protection is not { Status: JobStatus.Completed } || !Matches(candidate.DatabaseId, protection.PayloadJson) ||
                JsonSerializer.Deserialize<Payload>(protection.PayloadJson!, PayloadJson) is not { Consent: true } consent) continue;
            var lastVerified = await context.EngineSnapshots.AsNoTracking()
                .Where(s => s.CompanyId == candidate.CompanyId && s.SourceId == candidate.SourceId && s.RestoreValidated && s.State == "available")
                .MaxAsync(s => (DateTime?)s.CreatedAt, ct);
            var lastAttempt = await context.JobExecutions.AsNoTracking()
                .Where(j => j.CompanyId == candidate.CompanyId && j.Type == VerificationType && j.PayloadJson != null &&
                    j.PayloadJson.Contains($"\"databaseId\":\"{candidate.DatabaseId:D}\""))
                .MaxAsync(j => (DateTime?)j.CreatedAt, ct);
            var next = NextVerification(candidate.NativeVerificationSchedule, candidate.NativeVerificationCron, lastVerified, lastAttempt, candidate.NativeScheduleChangedAtUtc);
            if (next is null || next > DateTime.UtcNow) continue;
            await RequestVerificationAsync(candidate.CompanyId, consent.UserId, candidate.ProjectId, candidate.DatabaseId, candidate.SourceId, candidate.Engine, ct);
        }
    }

    private static DateTime? NextVerification(string? schedule, string? cron, DateTime? verified, DateTime? attempted, DateTime? changedAt)
    {
        var last = new[] { verified, attempted }.Max();
        if (schedule == "manual") return null;
        if (schedule != "cron") return last?.AddDays(schedule == "weekly" ? 7 : 1) ?? DateTime.UtcNow;
        var after = new[] { last, changedAt }.Max() ?? DateTime.UtcNow;
        return cron != null && Cronos.CronExpression.TryParse(cron, out var expression)
            ? expression.GetNextOccurrence(DateTime.SpecifyKind(after, DateTimeKind.Utc)) : null;
    }

    public async Task<NativeVerificationView> DescribeVerificationsAsync(Guid companyId, Guid databaseId, Guid sourceId, string? schedule, CancellationToken ct, string? cron = null, DateTime? changedAt = null)
    {
        var lastVerified = await context.EngineSnapshots.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.SourceId == sourceId && s.RestoreValidated && s.State == "available")
            .MaxAsync(s => (DateTime?)s.CreatedAt, ct);
        var jobs = await context.JobExecutions.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.Type == VerificationType && j.PayloadJson != null &&
                j.PayloadJson.Contains($"\"databaseId\":\"{databaseId:D}\""))
            .OrderByDescending(j => j.CreatedAt).Take(10)
            .Select(j => new { j.Id, j.Status, j.ResultJson, j.ErrorMessage, j.CreatedAt, j.FinishedAt, j.PayloadJson })
            .ToListAsync(ct);
        var runs = jobs.Where(j => VerificationFor(databaseId, j.PayloadJson))
            .Select(j => new NativeVerificationRun(j.Id, j.Status.ToString().ToLowerInvariant(), PhaseOf(j.ResultJson),
                j.Status == JobStatus.Completed ? null : VerificationMessage(j.ErrorMessage),
                j.CreatedAt, j.FinishedAt))
            .ToList();
        return new(schedule ?? "daily", lastVerified, runs) { Cron = cron, NextAtUtc = NextVerification(schedule, cron, lastVerified, jobs.FirstOrDefault()?.CreatedAt, changedAt) };
    }

    internal static async Task RecordVerificationAlertAsync(IEngineDbContext db, IAlertNotificationService notifications, JobExecution job, CancellationToken ct)
    {
        if (job.Status is not (JobStatus.Completed or JobStatus.Failed or JobStatus.DeadLetter)) return;
        var payload = JsonSerializer.Deserialize<VerificationPayload>(job.PayloadJson!, PayloadJson);
        if (payload == null || await db.Alerts.AnyAsync(a => a.Id == job.Id, ct)) return;
        var name = await db.DatabaseInstances.AsNoTracking().Where(d => d.CompanyId == job.CompanyId && d.Id == payload.DatabaseId)
            .Select(d => d.Name).FirstOrDefaultAsync(ct) ?? payload.DatabaseId.ToString();
        using var result = JsonDocument.Parse(job.ResultJson ?? "{}");
        var snapshot = result.RootElement.TryGetProperty("operationId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var guid)
            ? guid : (Guid?)null;
        var json = snapshot == null ? null : await (from e in db.EngineOperationExecutions.AsNoTracking()
            join s in db.EngineSnapshots.AsNoTracking() on e.SnapshotId equals s.Id
            where e.CompanyId == job.CompanyId && e.SourceId == payload.SourceId && e.Operation == "verify-restore" &&
                s.SnapshotId == snapshot && e.ResultJson != null && e.CreatedAt >= job.CreatedAt
            orderby e.CreatedAt descending select e.ResultJson).FirstOrDefaultAsync(ct);
        using var proof = JsonDocument.Parse(json ?? "{}");
        var details = proof.RootElement;
        var proofPt = "Sem prova de igualdade.";
        var proofEn = "No equality proof.";
        if (details.TryGetProperty("baseDataset", out var first) && details.TryGetProperty("restoredDataset", out var second))
        {
            proofPt = $"SHA-256 no restore isolado (base / restaurado): {first} / {second}.";
            proofEn = $"Isolated restore SHA-256 (base / restored): {first} / {second}.";
        }
        else if (details.TryGetProperty("manifestSha256", out var manifest))
        {
            var integrity = details.TryGetProperty("dataIntegrityCertified", out var check) && check.ValueKind == JsonValueKind.True;
            proofPt = $"SHA-256 do manifesto: {manifest}. CHECK TABLE: {(integrity ? "confirmado" : "sem certificação")}. Igualdade com a origem não medida.";
            proofEn = $"Manifest SHA-256: {manifest}. CHECK TABLE: {(integrity ? "confirmed" : "uncertified")}. Equality with the source was not measured.";
        }
        var finished = job.FinishedAt ?? DateTime.UtcNow;
        var seconds = Math.Max(0, (long)(finished - (job.StartedAt ?? job.CreatedAt)).TotalSeconds);
        var engine = payload.Engine switch { "mysql" => "MySQL", "mariadb" => "MariaDB", "mongodb" => "MongoDB", _ => "Apache Cassandra" };
        var success = job.Status == JobStatus.Completed;
        string Reason(string language)
        {
            if (success) return string.Empty;
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                return " " + VerificationMessage(job.ErrorMessage ?? "verification_restore_failed");
            }
            finally { System.Globalization.CultureInfo.CurrentUICulture = culture; }
        }
        var alert = new Alert { Id = job.Id, CompanyId = job.CompanyId, ResourceId = payload.DatabaseId, ResourceType = "database",
            Type = AlertType.NativeRestoreVerification, Severity = success ? AlertSeverity.Info : AlertSeverity.Warning,
            Message = $"Verificação {(success ? "concluída" : "falhou")} · {engine} · {name} · snapshot {snapshot?.ToString() ?? "indisponível"} · {finished:u} · {seconds} s. {proofPt}{Reason("pt-BR")}",
            MessageEn = $"Verification {(success ? "completed" : "failed")} · {engine} · {name} · snapshot {snapshot?.ToString() ?? "unavailable"} · {finished:u} · {seconds} s. {proofEn}{Reason("en")}" };
        db.Alerts.Add(alert);
        await db.SaveChangesAsync(ct);
        await notifications.DispatchAlertNotificationAsync(alert, ct);
    }

    private static string? VerificationMessage(string? code) => code switch
    {
        null => null,
        "engine_operation.busy" => LocalizedText.Select("O agente está ocupado. Uma nova tentativa foi agendada.", "The agent is busy. A retry has been scheduled."),
        _ when RetryableAdmission(code) => LocalizedText.Select("A comunicação com o agente falhou temporariamente. Uma nova tentativa foi agendada.", "Communication with the agent failed temporarily. A retry has been scheduled."),
        "verification_capture_failed" => LocalizedText.Select("Falha ao capturar o snapshot.", "Snapshot capture failed."),
        "verification_restore_failed" => LocalizedText.Select("O restore isolado falhou.", "The isolated restore failed."),
        "engine_source.inactive" or "engine_source.not_running" => LocalizedText.Select("A origem está inativa.", "The source is inactive."),
        "protection_not_consented" => LocalizedText.Select("A captura não foi autorizada.", "Snapshot capture was not authorized."),
        "verification_expired" => LocalizedText.Select("A verificação de restore expirou.", "Restore verification expired."),
        "engine_job.interrupted_by_restart" => LocalizedText.Select("A verificação foi interrompida pelo reinício do servidor. A próxima execução agendada a repete.", "The verification was interrupted by a server restart. The next scheduled run repeats it."),
        "engine_job.native_completion_unknown" => LocalizedText.Select("Não foi possível confirmar o resultado da verificação no agente.", "The verification result could not be confirmed on the agent."),
        _ when CassandraOperationErrors.Known(code) => CassandraOperationErrors.Message(code),
        _ => LocalizedText.Select("Não foi possível concluir a verificação do restore. Consulte os logs do worker.", "Restore verification could not be completed. Check the worker logs.")
    };
}
