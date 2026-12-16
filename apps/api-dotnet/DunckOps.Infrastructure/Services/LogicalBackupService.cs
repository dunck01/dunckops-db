using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Cronos;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;
using Hangfire;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Npgsql;

namespace DunckOps.Infrastructure.Services;

// Runs on the worker. The local agent runs the dump/verify/restore tools; files move through the shared backups volume.
public sealed class LogicalBackupService(IApplicationDbContext context, IEncryptionService encryption, IConfiguration configuration,
    IBackgroundJobClient jobs, ISender mediator, ILogger<LogicalBackupService> logger) : ILogicalBackupService
{
    public const string RestoreJobType = "logical_backup_restore";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool Eligible(DatabaseInstance database) =>
        database.LogicalBackupOnly && LogicalBackupSupport.Engine(database.Engine) != null && database.IsActive;

    public async Task<Guid> StartAsync(Guid companyId, Guid databaseId, string trigger, CancellationToken ct)
    {
        var database = await context.DatabaseInstances.AsNoTracking().SingleOrDefaultAsync(d => d.Id == databaseId && d.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Database not found.");
        if (!Eligible(database) || database.StorageConfigId is not { } storageId)
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Configure um storage no projeto antes do backup lógico.", "Configure a project storage before the logical backup."), "logical_backup.storage_missing");
        if (await context.LogicalBackups.AnyAsync(b => b.DatabaseInstanceId == databaseId && (b.Status == "pending" || b.Status == "running"), ct))
            throw new DunckOps.Application.Common.Exceptions.ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Já existe um backup lógico em andamento para este banco.", "A logical backup is already running for this database."), "logical_backup.in_progress");
        var backup = new LogicalBackup
        {
            CompanyId = companyId, DatabaseInstanceId = databaseId, StorageConfigId = storageId,
            Engine = LogicalBackupSupport.Engine(database.Engine)!, Trigger = trigger
        };
        context.LogicalBackups.Add(backup);
        await context.SaveChangesAsync(ct);
        jobs.Enqueue<LogicalBackupService>(s => s.RunAsync(backup.Id, CancellationToken.None));
        return backup.Id;
    }

    public async Task<Guid> RequestVerificationAsync(Guid companyId, Guid backupId, CancellationToken ct)
    {
        var backup = await context.LogicalBackups.SingleAsync(b => b.Id == backupId && b.CompanyId == companyId, ct);
        if (backup.Status != "completed")
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Só um backup concluído pode ser verificado.", "Only a completed backup can be verified."), "logical_backup.not_completed");
        jobs.Enqueue<LogicalBackupService>(s => s.VerifyAsync(backup.Id, CancellationToken.None));
        return backup.Id;
    }

    public async Task<Guid> RequestRestoreAsync(Guid companyId, Guid userId, Guid backupId, string name, string username, string password, CancellationToken ct)
    {
        var backup = await context.LogicalBackups.Include(b => b.DatabaseInstance).SingleAsync(b => b.Id == backupId && b.CompanyId == companyId, ct);
        if (backup.Status != "completed")
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Só um backup concluído pode ser restaurado.", "Only a completed backup can be restored."), "logical_backup.not_completed");
        // A second request with the same name would only fail later, after the first one created the database.
        var trimmed = name.Trim();
        var nameTaken = await context.DatabaseInstances.AnyAsync(d => d.CompanyId == companyId && d.ProjectId == backup.DatabaseInstance.ProjectId &&
                d.Name == trimmed, ct) ||
            await context.JobExecutions.AnyAsync(j => j.CompanyId == companyId && j.Type == RestoreJobType &&
                (j.Status == JobStatus.Pending || j.Status == JobStatus.Running) && j.PayloadJson!.Contains("\"name\":" + JsonSerializer.Serialize(trimmed, Json)), ct);
        if (nameTaken)
            throw new DunckOps.Application.Common.Exceptions.ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Já existe um banco ou uma restauração em andamento com esse nome neste projeto. Escolha outro nome.",
                "A database or a running restore with this name already exists in this project. Choose another name."), "logical_backup.restore_name_taken");
        var job = new JobExecution
        {
            CompanyId = companyId, ProjectId = backup.DatabaseInstance.ProjectId, Type = RestoreJobType, Status = JobStatus.Pending,
            QueueName = "backup", MaxRetries = 0,
            PayloadJson = JsonSerializer.Serialize(new RestorePayload(backup.Id, userId, trimmed, username, encryption.Encrypt(password)), Json),
            ResultJson = JsonSerializer.Serialize(new { phase = "restore_scheduled" }, Json)
        };
        context.JobExecutions.Add(job);
        await context.SaveChangesAsync(ct);
        jobs.Enqueue<LogicalBackupService>(s => s.RestoreAsync(job.Id, CancellationToken.None));
        return job.Id;
    }

    public async Task DeleteAsync(Guid companyId, Guid backupId, CancellationToken ct)
    {
        var backup = await context.LogicalBackups.SingleAsync(b => b.Id == backupId && b.CompanyId == companyId, ct);
        if (backup.Status is "pending" or "running")
            throw new DunckOps.Application.Common.Exceptions.ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Aguarde o backup terminar antes de excluí-lo.", "Wait for the backup to finish before deleting it."), "logical_backup.in_progress");
        if (backup.ObjectKey != null)
        {
            using var store = await StoreAsync(backup.StorageConfigId, companyId, ct);
            await store.DeleteAsync(backup.ObjectKey, backup.ObjectVersionId, ct);
        }
        context.LogicalBackups.Remove(backup);
        await context.SaveChangesAsync(ct);
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(Guid backupId, CancellationToken ct)
    {
        var backup = await context.LogicalBackups.Include(b => b.DatabaseInstance).ThenInclude(d => d.ConnectionSecret)
            .SingleOrDefaultAsync(b => b.Id == backupId, ct);
        if (backup is null || backup.Status != "pending") return;
        backup.Status = "running";
        backup.StartedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(ct);
        var directory = LocalDirectory(backup.CompanyId, backup.Id);
        try
        {
            var target = Target(backup.DatabaseInstance, backup.DatabaseInstance.ConnectionSecret is { } secret ? encryption.Decrypt(secret.EncryptedValue) : null);
            var code = await AgentAsync("dump", new
            {
                companyId = backup.CompanyId, backupId = backup.Id, engine = backup.Engine, host = target.Host, port = target.Port,
                database = target.Database, username = target.Username, password = target.Password, tls = target.Tls, mongoUri = target.MongoUri
            }, ct);
            if (code != null) { await FailAsync(backup, code, ct); return; }

            backup.ServerVersion = Truncate(await ReadTextAsync(Path.Combine(directory, "version.txt"), ct), 100);
            backup.SourceManifestJson = JsonSerializer.Serialize(ReadManifest(Path.Combine(directory, "manifest.tsv")), Json);
            using var store = await StoreAsync(backup.StorageConfigId, backup.CompanyId, ct);
            var key = RandomNumberGenerator.GetBytes(32);
            try
            {
                backup.EncryptedDataKey = encryption.Encrypt(Convert.ToBase64String(key));
                await using var dump = File.OpenRead(Path.Combine(directory, "dump"));
                await using var spool = Spool();
                var digest = await EngineArtifactCrypto.TransferLogicalAsync(dump, spool, key, backup.CompanyId, backup.DatabaseInstanceId, backup.Id, backup.Engine, true, ct);
                spool.Position = 0;
                var objectKey = ObjectKey(backup);
                backup.ObjectVersionId = await store.PutAsync(objectKey, spool, spool.Length, "application/octet-stream", ifNoneMatch: true, ct);
                // Read the object back: a lost or truncated upload must never be reported as a backup.
                var stored = await store.OpenReadAsync(objectKey, backup.ObjectVersionId, ct) ?? throw new IOException("Uploaded object missing.");
                await using (stored.Content)
                {
                    var check = await EngineArtifactCrypto.TransferLogicalAsync(stored.Content, Stream.Null, key, backup.CompanyId, backup.DatabaseInstanceId, backup.Id, backup.Engine, false, ct);
                    if (check.CipherSha256 != digest.CipherSha256 || check.PlainSha256 != digest.PlainSha256) throw new InvalidDataException("Uploaded object mismatch.");
                }
                backup.ObjectKey = objectKey;
                backup.PlainBytes = digest.PlainSizeBytes;
                backup.CipherBytes = digest.CipherSizeBytes;
                backup.PlainSha256 = digest.PlainSha256;
                backup.CipherSha256 = digest.CipherSha256;
            }
            catch (Exception ex) when (ex is ObjectStoreException or IOException or InvalidDataException)
            {
                logger.LogWarning(ex, "Logical backup {BackupId} upload failed.", backup.Id);
                await FailAsync(backup, "logical_backup.storage_failed", ct);
                return;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
            backup.Status = "completed";
            backup.CompletedAt = DateTime.UtcNow;
            backup.MarkAsUpdated();
            await context.SaveChangesAsync(ct);
            await ApplyRetentionAsync(backup.CompanyId, backup.DatabaseInstanceId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Logical backup {BackupId} failed.", backup.Id);
            await FailAsync(backup, ex is DunckOps.Domain.Exceptions.BusinessException b ? b.Code ?? "logical_backup.tool_failed" : "logical_backup.tool_failed", ct);
        }
        finally { DeleteDirectory(directory); }
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task VerifyAsync(Guid backupId, CancellationToken ct)
    {
        var backup = await context.LogicalBackups.SingleOrDefaultAsync(b => b.Id == backupId && b.Status == "completed", ct);
        if (backup is null) return;
        var directory = LocalDirectory(backup.CompanyId, backup.Id);
        try
        {
            await DownloadAsync(backup, directory, ct);
            var code = await AgentAsync("verify", new { companyId = backup.CompanyId, backupId = backup.Id, engine = backup.Engine }, ct);
            var restored = code == null ? ReadManifest(Path.Combine(directory, "verify-manifest.tsv")) : new Dictionary<string, long>();
            var expected = JsonSerializer.Deserialize<Dictionary<string, long>>(backup.SourceManifestJson ?? "{}", Json) ?? [];
            var missing = expected.Keys.Except(restored.Keys, StringComparer.Ordinal).ToList();
            code ??= missing.Count > 0 ? "logical_backup.tables_missing" : null;
            backup.VerificationStatus = code == null ? "verified" : "failed";
            backup.VerifiedAt = DateTime.UtcNow;
            backup.VerificationJson = JsonSerializer.Serialize(new { code, tables = restored.Count, rows = restored.Values.Sum(), missing = missing.Take(20) }, Json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Logical backup {BackupId} verification failed.", backup.Id);
            backup.VerificationStatus = "failed";
            backup.VerifiedAt = DateTime.UtcNow;
            backup.VerificationJson = JsonSerializer.Serialize(new { code = "logical_backup.tool_failed" }, Json);
        }
        finally { DeleteDirectory(directory); }
        backup.MarkAsUpdated();
        await context.SaveChangesAsync(CancellationToken.None);
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RestoreAsync(Guid jobId, CancellationToken ct)
    {
        var job = await context.JobExecutions.SingleOrDefaultAsync(j => j.Id == jobId && j.Type == RestoreJobType && j.Status == JobStatus.Pending, ct);
        if (job is null) return;
        var payload = JsonSerializer.Deserialize<RestorePayload>(job.PayloadJson!, Json)!;
        job.Status = JobStatus.Running;
        job.StartedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(ct);
        var backup = await context.LogicalBackups.Include(b => b.DatabaseInstance).SingleAsync(b => b.Id == payload.BackupId, ct);
        var directory = LocalDirectory(backup.CompanyId, backup.Id);
        Guid? destinationId = null;
        try
        {
            var password = encryption.Decrypt(payload.EncryptedPassword);
            await DownloadAsync(backup, directory, ct);
            var version = backup.Engine switch
            {
                "postgresql" => (backup.ServerVersion ?? "17").Split('.', ' ')[0],
                "mysql" => "8.4", "mariadb" => "11.4", _ => "8.0"
            };
            // A logical dump carries no binlog/oplog chain: protection of the new database starts from its own first snapshot.
            var created = await mediator.Send(new CreateDatabaseInstanceCommand(backup.CompanyId, payload.UserId, backup.DatabaseInstance.ProjectId,
                payload.Name, "docker", null, backup.StorageConfigId, null, backup.Engine, IsProvision: true, PostgresVersion: version,
                DbUsername: payload.Username, DbPassword: password, NativeProtectionIoAccepted: true), ct);
            destinationId = created.Id;
            var destination = await context.DatabaseInstances.AsNoTracking().SingleAsync(d => d.Id == created.Id, ct);
            var code = await AgentAsync("restore-into", new
            {
                companyId = backup.CompanyId, backupId = backup.Id, engine = backup.Engine, targetContainer = destination.ContainerId,
                username = payload.Username, password, database = destination.DatabaseName, sourceDatabase = backup.DatabaseInstance.DatabaseName
            }, ct);
            var restored = code == null ? ReadManifest(Path.Combine(directory, "restored-manifest.tsv")) : new Dictionary<string, long>();
            var expected = JsonSerializer.Deserialize<Dictionary<string, long>>(backup.SourceManifestJson ?? "{}", Json) ?? [];
            if (code == null && expected.Keys.Except(restored.Keys, StringComparer.Ordinal).Any()) code = "logical_backup.tables_missing";
            job.Status = code == null ? JobStatus.Completed : JobStatus.Failed;
            job.ErrorMessage = code == null ? null : LogicalBackupSupport.Message(code);
            job.ResultJson = JsonSerializer.Serialize(new { phase = code == null ? "restore_completed" : "restore_failed", code, databaseId = destinationId,
                tables = restored.Count, rows = restored.Values.Sum() }, Json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Logical restore {JobId} failed.", job.Id);
            job.Status = JobStatus.Failed;
            // Our own business/conflict messages are safe and localized (e.g. name taken, quota); anything else stays generic.
            job.ErrorMessage = ex is DunckOps.Domain.Exceptions.BusinessException or DunckOps.Application.Common.Exceptions.ConflictException
                ? ex.Message : LogicalBackupSupport.Message("logical_backup.restore_failed");
            // The new database (if created) is preserved for inspection, never deleted automatically.
            job.ResultJson = JsonSerializer.Serialize(new { phase = "restore_failed", code = "logical_backup.restore_failed", databaseId = destinationId }, Json);
        }
        finally { DeleteDirectory(directory); }
        job.FinishedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(CancellationToken.None);
    }

    // Recurring (every 5 min): due policy schedules, weekly restore proof of the newest backup, interrupted runs.
    [AutomaticRetry(Attempts = 0)]
    public async Task ScheduleAsync(CancellationToken ct)
    {
        var stale = await context.LogicalBackups.Where(b => b.Status == "running" && b.StartedAt < DateTime.UtcNow.AddHours(-13)).ToListAsync(ct);
        foreach (var backup in stale) { backup.Status = "failed"; backup.ErrorCode = "logical_backup.interrupted"; backup.CompletedAt = DateTime.UtcNow; }
        if (stale.Count > 0) await context.SaveChangesAsync(ct);

        var policies = await context.BackupPolicys.Include(p => p.DatabaseInstance)
            .Where(p => p.DatabaseInstanceId != null && p.DatabaseInstance!.LogicalBackupOnly &&
                p.DatabaseInstance.IsActive && !string.IsNullOrWhiteSpace(p.Schedule))
            .ToListAsync(ct);
        foreach (var policy in policies.Where(p => Eligible(p.DatabaseInstance!)))
        {
            try
            {
                if (!Due(policy)) continue;
                policy.LastEnqueuedAt = DateTime.UtcNow;
                policy.MarkAsUpdated();
                await context.SaveChangesAsync(ct);
                await StartAsync(policy.CompanyId, policy.DatabaseInstanceId!.Value, "scheduled", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Scheduled logical backup for {DatabaseId} not started.", policy.DatabaseInstanceId); }

            var newest = await context.LogicalBackups.Where(b => b.DatabaseInstanceId == policy.DatabaseInstanceId && b.Status == "completed")
                .OrderByDescending(b => b.CompletedAt).FirstOrDefaultAsync(ct);
            var lastProof = await context.LogicalBackups.Where(b => b.DatabaseInstanceId == policy.DatabaseInstanceId && b.VerifiedAt != null)
                .MaxAsync(b => (DateTime?)b.VerifiedAt, ct);
            if (newest is { VerificationStatus: "not_verified" } && (lastProof is null || lastProof < DateTime.UtcNow.AddDays(-7)))
                jobs.Enqueue<LogicalBackupService>(s => s.VerifyAsync(newest.Id, CancellationToken.None));
        }
    }

    private async Task ApplyRetentionAsync(Guid companyId, Guid databaseId, CancellationToken ct)
    {
        var policy = await context.BackupPolicys.AsNoTracking().FirstOrDefaultAsync(p => p.CompanyId == companyId && p.DatabaseInstanceId == databaseId, ct);
        if (policy is null) return;
        var completed = await context.LogicalBackups.Where(b => b.DatabaseInstanceId == databaseId && b.Status == "completed")
            .OrderByDescending(b => b.CompletedAt).ToListAsync(ct);
        HashSet<int> keep;
        switch (policy.RetentionMode)
        {
            case RetentionMode.Gfs:
                keep = GfsRetention.Select(completed.Select(b => b.CompletedAt!.Value).ToList(), policy.GfsDaily ?? 7, policy.GfsWeekly ?? 4,
                    policy.GfsMonthly ?? 0, policy.GfsHourly ?? 0, policy.GfsYearly ?? 0).Keep;
                break;
            case RetentionMode.Count:
                keep = Enumerable.Range(0, Math.Max(1, policy.RetentionValue)).ToHashSet();
                break;
            default:
                var cutoff = DateTime.UtcNow - (policy.RetentionMode == RetentionMode.Hours ? TimeSpan.FromHours(policy.RetentionValue) : TimeSpan.FromDays(policy.RetentionValue));
                keep = completed.Select((b, i) => (b, i)).Where(x => x.i == 0 || x.b.CompletedAt >= cutoff).Select(x => x.i).ToHashSet();
                break;
        }
        keep.Add(0); // never delete the newest backup
        for (var i = 0; i < completed.Count; i++)
        {
            if (keep.Contains(i)) continue;
            try { await DeleteAsync(companyId, completed[i].Id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Logical backup {BackupId} retention delete failed.", completed[i].Id); }
        }
    }

    private static bool Due(BackupPolicy policy)
    {
        CronExpression expression;
        try { expression = CronExpression.Parse(policy.Schedule); }
        catch (CronFormatException) { return false; }
        var from = DateTime.SpecifyKind(policy.LastEnqueuedAt ?? policy.CreatedAt, DateTimeKind.Utc);
        return expression.GetOccurrences(from, DateTime.UtcNow, TimeZoneInfo.Utc).Any();
    }

    private async Task FailAsync(LogicalBackup backup, string code, CancellationToken ct)
    {
        backup.Status = "failed";
        backup.ErrorCode = code;
        backup.CompletedAt = DateTime.UtcNow;
        backup.MarkAsUpdated();
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private async Task DownloadAsync(LogicalBackup backup, string directory, CancellationToken ct)
    {
        if (backup.ObjectKey is null || backup.EncryptedDataKey is null) throw new InvalidDataException("Backup has no stored object.");
        Directory.CreateDirectory(directory);
        using var store = await StoreAsync(backup.StorageConfigId, backup.CompanyId, ct);
        var stored = await store.OpenReadAsync(backup.ObjectKey, backup.ObjectVersionId, ct) ?? throw new InvalidDataException("Stored object missing.");
        var key = Convert.FromBase64String(encryption.Decrypt(backup.EncryptedDataKey));
        try
        {
            await using var content = stored.Content;
            await using var file = new FileStream(Path.Combine(directory, "dump"), FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
            var digest = await EngineArtifactCrypto.TransferLogicalAsync(content, file, key, backup.CompanyId, backup.DatabaseInstanceId, backup.Id, backup.Engine, false, ct);
            if (digest.PlainSha256 != backup.PlainSha256 || digest.CipherSha256 != backup.CipherSha256) throw new InvalidDataException("Stored backup integrity mismatch.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private async Task<IObjectStore> StoreAsync(Guid storageId, Guid companyId, CancellationToken ct)
    {
        var storage = await context.StorageConfigs.AsNoTracking().Include(s => s.AccessKeySecret).Include(s => s.SecretKeySecret)
            .SingleAsync(s => s.Id == storageId && s.CompanyId == companyId, ct);
        return ObjectStoreFactory.Create(storage, encryption);
    }

    // Returns null on success or a fixed error code.
    private async Task<string?> AgentAsync(string operation, object body, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = new Uri(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080"), Timeout = TimeSpan.FromHours(13) };
        http.DefaultRequestHeaders.Add("X-Agent-Key", configuration["DOCKER_AGENT_KEY"]);
        using var response = await http.PostAsJsonAsync($"/api/logical-backups/{operation}", body, ct);
        if (response.IsSuccessStatusCode) return null;
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("code", out var code) && code.GetString() is { } value &&
                System.Text.RegularExpressions.Regex.IsMatch(value, @"\Alogical_backup\.[a-z_]{1,60}\z")) return value;
        }
        catch (JsonException) { }
        return "logical_backup.tool_failed";
    }

    internal sealed record ConnectionTarget(string Host, int Port, string Database, string Username, string Password, string Tls, string? MongoUri);

    private static ConnectionTarget Target(DatabaseInstance database, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new DunckOps.Domain.Exceptions.BusinessException("missing", "logical_backup.auth_failed");
        var name = database.DatabaseName ?? "";
        switch (database.Engine)
        {
            case DatabaseEngine.Mongodb:
                return new(database.Host ?? "", database.Port > 0 ? database.Port : 27017, name, "-", "", "require", raw);
            case DatabaseEngine.Postgresql:
            {
                if (raw.StartsWith("postgres", StringComparison.OrdinalIgnoreCase) && raw.Contains("://"))
                {
                    var uri = new Uri(raw);
                    var user = uri.UserInfo.Split(':', 2);
                    var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                    return new(uri.Host, uri.Port > 0 ? uri.Port : 5432, string.IsNullOrEmpty(name) ? uri.AbsolutePath.Trim('/') : name,
                        Uri.UnescapeDataString(user[0]), user.Length > 1 ? Uri.UnescapeDataString(user[1]) : "", PgTls(query["sslmode"]), null);
                }
                var b = new NpgsqlConnectionStringBuilder(raw);
                return new(b.Host ?? "", b.Port, string.IsNullOrEmpty(name) ? b.Database ?? "" : name, b.Username ?? "", b.Password ?? "",
                    raw.Contains("ssl", StringComparison.OrdinalIgnoreCase) ? PgTls(b.SslMode.ToString()) : "prefer", null);
            }
            default:
            {
                if (raw.Contains("://"))
                {
                    var uri = new Uri(raw);
                    var user = uri.UserInfo.Split(':', 2);
                    var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                    return new(uri.Host, uri.Port > 0 ? uri.Port : 3306, string.IsNullOrEmpty(name) ? uri.AbsolutePath.Trim('/') : name,
                        Uri.UnescapeDataString(user[0]), user.Length > 1 ? Uri.UnescapeDataString(user[1]) : "",
                        MyTls(query["sslMode"] ?? query["ssl-mode"] ?? query["tlsMode"]), null);
                }
                var b = new MySqlConnectionStringBuilder(raw);
                return new(b.Server, (int)b.Port, string.IsNullOrEmpty(name) ? b.Database : name, b.UserID, b.Password,
                    raw.Contains("ssl", StringComparison.OrdinalIgnoreCase) ? MyTls(b.SslMode.ToString()) : "prefer", null);
            }
        }
    }

    private static string PgTls(string? mode) => mode?.ToLowerInvariant().Replace("-", "") switch
    {
        "disable" => "disable", "require" => "require", "verifyca" or "verifyfull" => "verify-full", _ => "prefer"
    };

    private static string MyTls(string? mode) => mode?.ToLowerInvariant().Replace("-", "").Replace("_", "") switch
    {
        "disabled" or "none" => "disable", "required" => "require", "verifyca" or "verifyfull" or "verifyidentity" => "verify-full", _ => "prefer"
    };

    private static Dictionary<string, long> ReadManifest(string path)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!File.Exists(path)) return result;
        foreach (var line in File.ReadLines(path))
        {
            var tab = line.LastIndexOf('\t');
            if (tab > 0 && long.TryParse(line[(tab + 1)..], out var rows)) result[line[..tab]] = rows;
        }
        return result;
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct) =>
        File.Exists(path) ? (await File.ReadAllTextAsync(path, ct)).Trim() : null;

    private static string? Truncate(string? value, int max) => value is null ? null : value.Length <= max ? value : value[..max];

    private static string LocalDirectory(Guid companyId, Guid backupId) =>
        Path.Combine(DunckOps.Application.Common.Helpers.WalGStoragePaths.LocalRoot, "logical", companyId.ToString("N"), backupId.ToString("N"));

    private static string ObjectKey(LogicalBackup backup) =>
        $"logical-backups/v1/{backup.CompanyId:N}/{backup.DatabaseInstanceId:N}/{backup.Id:N}/dump.dkea";

    private static FileStream Spool()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            BufferSize = 65536, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), "dunckops-logical-" + Guid.NewGuid().ToString("N")), options);
    }

    private static void DeleteDirectory(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record RestorePayload(Guid BackupId, Guid UserId, string Name, string Username, string EncryptedPassword);
}
