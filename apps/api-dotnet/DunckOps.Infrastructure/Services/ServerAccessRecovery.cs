using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DunckOps.Infrastructure.Services;

public sealed class ServerAccessRecovery(ApplicationDbContext db, IEncryptionService encryption, IEncryptionKeyRotation rotation,
    IServerAgentIdentityProbe identity, IServerAgentOperationsTransport transport, IAgentAdministrativeAccessProbe accessProbe,
    IControlPlaneOrchestrator orchestrator) : IServerAccessRecovery
{
    private sealed record Row(string Type, Dictionary<string, JsonElement> Values);
    private sealed record Bundle(int Schema, Guid ExportId, Guid CompanyId, Guid ServerId, DateTime CreatedAtUtc, List<Row> Rows);
    private sealed record Envelope(int Schema, string Salt, string Nonce, string Tag, string Ciphertext);
    private static readonly Type[] Allowed = [typeof(Server), typeof(Secret), typeof(ServerBootstrapOperation), typeof(ServerAgentBinding),
        typeof(ServerAgentCredential), typeof(ServerAgentPreparationAttempt), typeof(ServerAgentWorkflow), typeof(ServerConnectionObservation)];
    private const int MaxBytes = 3 * 1024 * 1024;
    private static readonly byte[] Aad = Encoding.ASCII.GetBytes("dunckops:ssh-recovery:v1");

    public async Task<ServerAccessRecoveryResult> ExportAsync(Guid company, Guid server, string passphrase, CancellationToken ct)
    {
        ValidatePassphrase(passphrase);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var host = await db.Servers.SingleAsync(x => x.CompanyId == company && x.Id == server && x.IsActive, ct);
        if (host.SshUser != "db-pitr-agent" || host.SshPasswordSecretId != null) throw new InvalidOperationException("Temporary administrative credentials cannot be exported.");
        if (await db.ServerAgentWorkflows.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.HoldsSlot, ct)) throw new InvalidOperationException();
        var entities = new List<object> { host };
        entities.AddRange(await db.Secrets.Where(x => x.Id == host.SshKeySecretId && x.CompanyId == company).ToListAsync(ct));
        entities.AddRange(await db.ServerBootstrapOperations.Where(x => x.CompanyId == company && x.ServerId == server).ToListAsync(ct));
        var bindings = await db.ServerAgentBindings.Where(x => x.CompanyId == company && x.ServerId == server).ToListAsync(ct);
        var active = bindings.Single(x => x.IsActive && x.State == "active");
        if (!await db.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.BindingId == active.Id && x.IsActive && x.State == "verified", ct)) throw new InvalidOperationException();
        entities.AddRange(await db.ServerAgentCredentials.Where(x => x.CompanyId == company && bindings.Select(b => b.CredentialId).Contains(x.Id)).ToListAsync(ct));
        entities.AddRange(bindings);
        entities.AddRange(await db.ServerAgentPreparationAttempts.Where(x => x.CompanyId == company && x.ServerId == server).ToListAsync(ct));
        entities.AddRange(await db.ServerAgentWorkflows.Where(x => x.CompanyId == company && x.ServerId == server).Take(1001).ToListAsync(ct));
        entities.AddRange(await db.ServerConnectionObservations.Where(x => x.CompanyId == company && x.ServerId == server).OrderByDescending(x => x.CreatedAt).Take(1).ToListAsync(ct));
        if (entities.Count > 1000) throw new InvalidOperationException();
        var rows = entities.Select(entity => new Row(entity.GetType().Name, db.Entry(entity).Properties.ToDictionary(p => p.Metadata.Name,
            p => JsonSerializer.SerializeToElement(IsEncrypted(p.Metadata.Name) && p.CurrentValue is string value && value.Length > 0
                ? encryption.Decrypt(value) : p.CurrentValue, p.Metadata.ClrType)))).ToList();
        var bundle = new Bundle(1, Guid.NewGuid(), company, server, DateTime.UtcNow, rows);
        var clear = JsonSerializer.SerializeToUtf8Bytes(bundle);
        try
        {
            if (clear.Length > MaxBytes) throw new InvalidOperationException();
            var encrypted = Seal(clear, passphrase);
            await tx.CommitAsync(ct);
            return new("exported", server, rows.Count, rotation.KeyStatus.ActiveKeyId, encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public async Task<ServerAccessRecoveryResult> RestoreAsync(Guid company, Guid user, string package, string passphrase, bool apply, CancellationToken ct,
        string? rootPrivateKey = null, string? rootPassword = null)
    {
        ValidatePassphrase(passphrase);
        if (package.Length > 6 * 1024 * 1024) throw new InvalidOperationException();
        var envelopeBytes = Convert.FromBase64String(package);
        var clear = Open(envelopeBytes, passphrase);
        try
        {
            var bundle = JsonSerializer.Deserialize<Bundle>(clear)!;
            if (bundle.Schema != 1 || bundle.CompanyId != company || bundle.ExportId == Guid.Empty || bundle.Rows.Count is < 3 or > 1000 ||
                bundle.CreatedAtUtc.Kind != DateTimeKind.Utc || bundle.CreatedAtUtc > DateTime.UtcNow.AddMinutes(2)) throw new InvalidOperationException();
            var objects = Materialize(bundle);
            var server = objects.OfType<Server>().Single();
            var binding = objects.OfType<ServerAgentBinding>().Single(x => x.State == "active");
            var attempt = objects.OfType<ServerAgentPreparationAttempt>().Single(x => x.BindingId == binding.Id && x.State == "verified");
            var ssh = objects.OfType<Secret>().Single(x => x.Id == server.SshKeySecretId);
            var agent = objects.OfType<ServerAgentCredential>().Single(x => x.Id == binding.CredentialId);
            if (server.Id != bundle.ServerId || server.CompanyId != company || binding.ServerId != server.Id || attempt.ServerId != server.Id ||
                server.SshUser != "db-pitr-agent" || server.SshPasswordSecretId != null || objects.OfType<ServerAgentWorkflow>().Any(x => x.HoldsSlot)) throw new InvalidOperationException();
            if (!apply) return new("preview_verified", server.Id, bundle.Rows.Count, rotation.KeyStatus.ActiveKeyId);
            var hash = Convert.ToHexStringLower(SHA256.HashData(envelopeBytes));
            var receipt = await db.ServerAccessRecoveryReceipts.SingleOrDefaultAsync(x => x.Id == bundle.ExportId, ct);
            if (receipt != null && (receipt.CompanyId != company || receipt.ServerId != server.Id || receipt.RequestedByUserId != user || receipt.PackageSha256 != hash)) throw new InvalidOperationException();
            if (receipt?.State == "completed") return new("already_restored", server.Id, bundle.Rows.Count);
            if (receipt == null)
            {
                if (await db.Servers.AnyAsync(x => x.Id == server.Id, ct)) throw new InvalidOperationException();
                receipt = new() { Id = bundle.ExportId, CompanyId = company, ServerId = server.Id, RequestedByUserId = user, PackageSha256 = hash, PreviousOwnerUserId = attempt.RequestedByUserId };
                db.ServerAccessRecoveryReceipts.Add(receipt); await db.SaveChangesAsync(ct);
            }
            var access = new ServerSshAccess(server.Host, server.SshPort, server.SshUser, server.HostKeyFingerprint!, encryption.Decrypt(ssh.EncryptedValue));
            var agentKey = encryption.Decrypt(agent.EncryptedValue);
            var execution = attempt.LaunchExecutionId ?? attempt.Id;
            if (receipt.State == "prepared")
            {
                if (!await identity.VerifyAsync(server.Host, server.SshPort, server.SshUser, access.PrivateKey!, server.HostKeyFingerprint!, agentKey,
                    binding.AgentInstanceId, company, server.Id, binding.Id, execution, ct))
                {
                    if (string.IsNullOrWhiteSpace(rootPrivateKey) == string.IsNullOrEmpty(rootPassword) || rootPrivateKey?.Length > 32768 || rootPassword?.Length > 500 ||
                        await accessProbe.CheckAsync(server.Host, server.SshPort, "root", rootPrivateKey, server.HostKeyFingerprint!, ct, rootPassword) != AgentAdministrativeAccessStatus.Ready)
                        throw new InvalidOperationException();
                    var rootAccess = new ServerSshAccess(server.Host, server.SshPort, "root", server.HostKeyFingerprint!, rootPrivateKey, rootPassword);
                    var publicKey = orchestrator.GetServiceUserPublicKey(access.PrivateKey!);
                    if (await transport.MaintainAsync(rootAccess, binding.Id, binding.AgentInstanceId, execution, bundle.ExportId, "ssh_restore",
                        publicKey + "\n" + publicKey, null, false, ct) != "maintenance_verified" ||
                        !await identity.VerifyAsync(server.Host, server.SshPort, server.SshUser, access.PrivateKey!, server.HostKeyFingerprint!, agentKey,
                            binding.AgentInstanceId, company, server.Id, binding.Id, execution, ct)) throw new InvalidOperationException();
                }
                if (receipt.GuardedRevision == null)
                {
                    var floor = await transport.MaintenanceGateAsync(access, agentKey, company, server.Id, binding.Id, binding.AgentInstanceId, execution,
                        bundle.ExportId, binding.Revision, "floor", ct);
                    if (!floor.StartsWith("floor:", StringComparison.Ordinal) || !long.TryParse(floor[6..], out var value) || value < binding.Revision || value > long.MaxValue - 2) throw new InvalidOperationException();
                    receipt.GuardedRevision = value; receipt.Revision++; await db.SaveChangesAsync(ct);
                }
                var gate = await transport.MaintenanceGateAsync(access, agentKey, company, server.Id, binding.Id, binding.AgentInstanceId,
                    execution, bundle.ExportId, receipt.GuardedRevision.Value, "acquire", ct);
                if (gate != "gate") throw new InvalidOperationException();
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (await db.Servers.AnyAsync(x => x.Id == server.Id, ct)) throw new InvalidOperationException();
                // All IDs and remote controls are preserved. Old-panel job generations are invalidated by the remote floor.
                foreach (var entity in objects)
                {
                    var entry = db.Entry(entity);
                    if (entity is ServerAgentBinding b && b.Id == binding.Id) entry.Property(nameof(ServerAgentBinding.Revision)).CurrentValue = receipt.GuardedRevision.Value + 2;
                    if (entity is ServerAgentPreparationAttempt a && a.Id == attempt.Id) entry.Property(nameof(ServerAgentPreparationAttempt.RequestedByUserId)).CurrentValue = user;
                    if (entity is ServerConnectionObservation) entry.Property(nameof(ServerConnectionObservation.ValidUntilUtc)).CurrentValue = DateTime.UtcNow;
                    entry.State = EntityState.Added;
                }
                receipt.State = "imported"; receipt.Revision++; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            }
            if (receipt.State == "imported")
            {
                if (await transport.MaintenanceGateAsync(access, agentKey, company, server.Id, binding.Id, binding.AgentInstanceId, execution,
                    bundle.ExportId, receipt.GuardedRevision!.Value + 2, "release", ct) != "released") throw new InvalidOperationException();
                receipt.State = "completed"; receipt.Revision++; await db.SaveChangesAsync(ct);
            }
            return new("restored", server.Id, bundle.Rows.Count, rotation.KeyStatus.ActiveKeyId);
        }
        catch
        {
            foreach (var entry in db.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified).ToList()) entry.State = EntityState.Detached;
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public async Task<ServerAccessRecoveryResult> RewrapAsync(Guid company, CancellationToken ct)
    {
        if (rotation.KeyStatus.ActiveKeyId == "legacy") throw new InvalidOperationException("Configure an active versioned key first.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var total = 0;
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", ct);
            var types = db.Model.GetEntityTypes().Where(x => x.FindProperty("CompanyId") != null && x.GetProperties().Any(p => IsEncrypted(p.Name))).ToArray();
            foreach (var type in types.Append(db.Model.FindEntityType(typeof(ServerAgentWorkflow))!).Distinct())
            {
                // SQL identifiers are quoted EF metadata, never package/request values; identifiers cannot be SQL parameters.
                await using var tableLock = db.Database.GetDbConnection().CreateCommand();
                tableLock.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
                tableLock.CommandText = "LOCK TABLE \"" + type.GetTableName()!.Replace("\"", "\"\"") + "\" IN SHARE ROW EXCLUSIVE MODE";
                await tableLock.ExecuteNonQueryAsync(ct);
            }
            if (await db.ServerAgentWorkflows.AnyAsync(x => x.CompanyId == company && x.HoldsSlot, ct)) throw new InvalidOperationException();
            foreach (var type in types)
            {
                var table = type.GetTableName()!;
                var column = type.FindProperty("CompanyId")!.GetColumnName();
                // Identifiers come only from the EF model. The tenant remains a database parameter.
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
                command.CommandText = "SELECT * FROM \"" + table + "\" WHERE \"" + column + "\" = @company";
                var parameter = command.CreateParameter(); parameter.ParameterName = "company"; parameter.Value = company; command.Parameters.Add(parameter);
                var updates = new List<(object Id, string Column, string Old, string New)>();
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        if (total++ >= 10000) throw new InvalidOperationException();
                        foreach (var property in type.GetProperties().Where(p => IsEncrypted(p.Name)))
                        {
                            var name = property.GetColumnName(); var ordinal = reader.GetOrdinal(name);
                            if (reader.IsDBNull(ordinal) || reader.GetString(ordinal).Length == 0) continue;
                            var old = reader.GetString(ordinal); var fresh = rotation.Reencrypt(old);
                            if (old != fresh) updates.Add((reader["id"], name, old, fresh));
                        }
                    }
                }
                foreach (var update in updates)
                {
                    await using var write = db.Database.GetDbConnection().CreateCommand(); write.Transaction = command.Transaction;
                    write.CommandText = "UPDATE \"" + table + "\" SET \"" + update.Column + "\" = @value WHERE id = @id AND \"" + column + "\" = @company AND \"" + update.Column + "\" = @old";
                    foreach (var item in new[] { ("value", (object)update.New), ("id", update.Id), ("company", (object)company), ("old", (object)update.Old) })
                    { var p = write.CreateParameter(); p.ParameterName = item.Item1; p.Value = item.Item2; write.Parameters.Add(p); }
                    if (await write.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException();
                }
            }
            await tx.CommitAsync(ct);
            return new("rewrapped", Guid.Empty, total, rotation.KeyStatus.ActiveKeyId);
        }
        catch { await tx.RollbackAsync(CancellationToken.None); throw; }
    }

    private List<object> Materialize(Bundle bundle)
    {
        var rows = new List<object>();
        foreach (var row in bundle.Rows)
        {
            var type = Allowed.Single(x => x.Name == row.Type);
            var entity = Activator.CreateInstance(type, nonPublic: true)!;
            var entry = db.Entry(entity);
            foreach (var field in row.Values)
            {
                var property = entry.Metadata.FindProperty(field.Key) ?? throw new InvalidOperationException();
                object? value = JsonSerializer.Deserialize(field.Value.GetRawText(), property.ClrType);
                if (IsEncrypted(field.Key) && value is string text && text.Length > 0) value = encryption.Encrypt(text);
                entry.Property(field.Key).CurrentValue = value;
            }
            if ((Guid?)entry.Property("CompanyId").CurrentValue != bundle.CompanyId || (Guid)entry.Property("Id").CurrentValue! == Guid.Empty) throw new InvalidOperationException();
            if (type != typeof(Server) && type != typeof(Secret) && type != typeof(ServerAgentCredential) && (Guid?)entry.Property("ServerId").CurrentValue != bundle.ServerId) throw new InvalidOperationException();
            rows.Add(entity);
        }
        if (rows.Select(x => (x.GetType(), ((Entity)x).Id)).Distinct().Count() != rows.Count) throw new InvalidOperationException();
        return rows;
    }
    private static bool IsEncrypted(string name) => name.StartsWith("Encrypted", StringComparison.Ordinal) || name is "CandidateEncryptedValue" or "PreviousEncryptedValue";
    private static void ValidatePassphrase(string value) { if (value is null || value.Length is < 20 or > 1024) throw new InvalidOperationException(); }
    private static byte[] Seal(byte[] clear, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 310000, HashAlgorithmName.SHA256, 32);
        try
        {
            var cipher = new byte[clear.Length]; var tag = new byte[16]; using var aes = new AesGcm(key, 16); aes.Encrypt(nonce, clear, cipher, tag, Aad);
            return JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(cipher)));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static byte[] Open(byte[] bytes, string passphrase)
    {
        if (bytes.Length > 5 * 1024 * 1024) throw new InvalidOperationException();
        var e = JsonSerializer.Deserialize<Envelope>(bytes)!; if (e.Schema != 1) throw new InvalidOperationException();
        var salt = Convert.FromBase64String(e.Salt); if (salt.Length != 16) throw new InvalidOperationException();
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 310000, HashAlgorithmName.SHA256, 32);
        var cipher = Convert.FromBase64String(e.Ciphertext); if (cipher.Length > MaxBytes) throw new InvalidOperationException();
        var clear = new byte[cipher.Length];
        try { using var aes = new AesGcm(key, 16); aes.Decrypt(Convert.FromBase64String(e.Nonce), cipher, Convert.FromBase64String(e.Tag), clear, Aad); return clear; }
        catch { CryptographicOperations.ZeroMemory(clear); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
