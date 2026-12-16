using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

// Logical backups of external / cloud-managed databases (RDS, Cloud SQL, Azure Database, Atlas...): pg_dump, mysqldump,
// mariadb-dump or mongodump on the policy schedule, encrypted into the project storage, weekly restore proof, restore into a new database.
public interface ILogicalBackupService
{
    Task<Guid> StartAsync(Guid companyId, Guid databaseId, string trigger, CancellationToken ct);
    Task<Guid> RequestVerificationAsync(Guid companyId, Guid backupId, CancellationToken ct);
    Task<Guid> RequestRestoreAsync(Guid companyId, Guid userId, Guid backupId, string name, string username, string password, CancellationToken ct);
    Task DeleteAsync(Guid companyId, Guid backupId, CancellationToken ct);
}

public sealed record LogicalBackupView(Guid Id, string Status, string Trigger, DateTime CreatedAt, DateTime? CompletedAt, long? SizeBytes,
    string? ServerVersion, int? TableCount, long? RowCount, string? Error, string VerificationStatus, DateTime? VerifiedAt, string? VerificationMessage);
public sealed record LogicalBackupsView(bool Supported, string? Reason, IReadOnlyList<LogicalBackupView> Items);

public static class LogicalBackupSupport
{
    public static string? Engine(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Postgresql => "postgresql", DatabaseEngine.Mysql => "mysql", DatabaseEngine.Mariadb => "mariadb", DatabaseEngine.Mongodb => "mongodb", _ => null
    };

    public static string Message(string? code) => code switch
    {
        null => "",
        "logical_backup.tls_failed" => LocalizedText.Select("Falha de TLS ao conectar no banco. Confira o modo TLS da string de conexão e o certificado do provedor.", "TLS failed while connecting to the database. Check the connection string TLS mode and the provider certificate."),
        "logical_backup.auth_failed" => LocalizedText.Select("Usuário ou senha recusados pelo banco.", "The database refused the user or password."),
        "logical_backup.privileges_missing" => LocalizedText.Select("O usuário não tem permissão para ler todas as tabelas. Conceda leitura (SELECT) no banco inteiro.", "The user cannot read every table. Grant read (SELECT) on the whole database."),
        "logical_backup.connect_failed" => LocalizedText.Select("Não foi possível alcançar o banco a partir deste servidor. Confira host, porta, firewall e o grupo de segurança do provedor.", "Could not reach the database from this server. Check host, port, firewall and the provider security group."),
        "logical_backup.database_missing" => LocalizedText.Select("O banco informado não existe no servidor.", "The given database does not exist on the server."),
        "logical_backup.disk_full" => LocalizedText.Select("Sem espaço em disco para o dump neste servidor.", "No disk space for the dump on this server."),
        "logical_backup.timeout" => LocalizedText.Select("O dump excedeu o tempo limite.", "The dump exceeded the time limit."),
        "logical_backup.agent_busy" => LocalizedText.Select("O agente está ocupado com outros dumps. A próxima execução tenta de novo.", "The agent is busy with other dumps. The next run retries."),
        "logical_backup.image_unavailable" => LocalizedText.Select("A imagem da ferramenta de dump não está disponível neste servidor.", "The dump tool image is not available on this server."),
        "logical_backup.storage_failed" => LocalizedText.Select("O dump terminou, mas o envio ao storage falhou.", "The dump finished but uploading it to storage failed."),
        "logical_backup.interrupted" => LocalizedText.Select("O backup foi interrompido por um reinício do servidor.", "The backup was interrupted by a server restart."),
        "logical_backup.tables_missing" => LocalizedText.Select("A restauração de prova não trouxe todas as tabelas do dump.", "The proof restore did not bring back every table of the dump."),
        "logical_backup.restore_failed" => LocalizedText.Select("A restauração no banco novo falhou.", "Restoring into the new database failed."),
        _ => LocalizedText.Select("A ferramenta de dump falhou. Veja os logs do agente.", "The dump tool failed. Check the agent logs."),
    };
}

public sealed record GetLogicalBackupsQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<LogicalBackupsView>;

public sealed class GetLogicalBackupsHandler(IApplicationDbContext context, IAuthorizationService authorization)
    : IRequestHandler<GetLogicalBackupsQuery, LogicalBackupsView>
{
    public async Task<LogicalBackupsView> Handle(GetLogicalBackupsQuery r, CancellationToken ct)
    {
        var database = await authorization.AssertDatabasePermissionAsync(r.CompanyId, r.UserId, r.DatabaseId, "view_backups", ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco não encontrado.", "Database not found."));
        if (!database.LogicalBackupOnly || LogicalBackupSupport.Engine(database.Engine) is null)
            return new(false, LocalizedText.Select("Backup lógico vale para bancos externos ou gerenciados em nuvem (PostgreSQL, MySQL, MariaDB e MongoDB).",
                "Logical backup applies to external or cloud-managed databases (PostgreSQL, MySQL, MariaDB and MongoDB)."), []);
        var rows = await context.LogicalBackups.AsNoTracking().Where(b => b.CompanyId == r.CompanyId && b.DatabaseInstanceId == r.DatabaseId)
            .OrderByDescending(b => b.CreatedAt).Take(50).ToListAsync(ct);
        return new(true, null, rows.Select(b =>
        {
            var counts = Counts(b.SourceManifestJson);
            return new LogicalBackupView(b.Id, b.Status, b.Trigger, b.CreatedAt, b.CompletedAt, b.PlainBytes, b.ServerVersion,
                counts?.Count, counts?.Values.Sum(), LogicalBackupSupport.Message(b.ErrorCode) is { Length: > 0 } m ? m : null,
                b.VerificationStatus, b.VerifiedAt, VerificationMessage(b.VerificationStatus, b.VerificationJson));
        }).ToList());
    }

    private static Dictionary<string, long>? Counts(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, long>>(json);

    private static string? VerificationMessage(string status, string? json)
    {
        if (status == "not_verified" || string.IsNullOrWhiteSpace(json)) return null;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var tables = doc.RootElement.TryGetProperty("tables", out var t) ? t.GetInt32() : 0;
        var rows = doc.RootElement.TryGetProperty("rows", out var rr) ? rr.GetInt64() : 0;
        var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
        return status == "verified"
            ? LocalizedText.Select($"Restaurado num banco descartável: {tables} tabelas/coleções, {rows} linhas/documentos.",
                $"Restored into a throwaway database: {tables} tables/collections, {rows} rows/documents.")
            : LogicalBackupSupport.Message(code ?? "logical_backup.tool_failed");
    }
}

public sealed record StartLogicalBackupCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<Guid>, IAuditableCommand
{
    public string ActionName => "logical_backup.start";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { };
}

public sealed record VerifyLogicalBackupCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, Guid BackupId) : IRequest<Guid>, IAuditableCommand
{
    public string ActionName => "logical_backup.verify";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { BackupId };
}

public sealed record RestoreLogicalBackupCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, Guid BackupId, string Name, string Username, string Password)
    : IRequest<Guid>, IAuditableCommand
{
    public string ActionName => "logical_backup.restore";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { BackupId, Name };
    public override string ToString() => nameof(RestoreLogicalBackupCommand);
}

public sealed record DeleteLogicalBackupCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, Guid BackupId) : IRequest<Unit>, IAuditableCommand
{
    public string ActionName => "logical_backup.delete";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { BackupId };
}

public sealed class LogicalBackupCommandHandlers(IApplicationDbContext context, IAuthorizationService authorization, ILogicalBackupService service)
    : IRequestHandler<StartLogicalBackupCommand, Guid>, IRequestHandler<VerifyLogicalBackupCommand, Guid>,
      IRequestHandler<RestoreLogicalBackupCommand, Guid>, IRequestHandler<DeleteLogicalBackupCommand, Unit>
{
    public async Task<Guid> Handle(StartLogicalBackupCommand r, CancellationToken ct)
    {
        await RequireAsync(r.CompanyId, r.UserId, r.DatabaseId, "backup", ct);
        return await service.StartAsync(r.CompanyId, r.DatabaseId, "manual", ct);
    }

    public async Task<Guid> Handle(VerifyLogicalBackupCommand r, CancellationToken ct)
    {
        await RequireAsync(r.CompanyId, r.UserId, r.DatabaseId, "backup", ct);
        await OwnedAsync(r.CompanyId, r.DatabaseId, r.BackupId, ct);
        return await service.RequestVerificationAsync(r.CompanyId, r.BackupId, ct);
    }

    public async Task<Guid> Handle(RestoreLogicalBackupCommand r, CancellationToken ct)
    {
        await RequireAsync(r.CompanyId, r.UserId, r.DatabaseId, "restore", ct);
        await OwnedAsync(r.CompanyId, r.DatabaseId, r.BackupId, ct);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 63 || !System.Text.RegularExpressions.Regex.IsMatch(r.Name, @"\A[A-Za-z0-9_-]+\z") ||
            string.IsNullOrWhiteSpace(r.Username) || r.Username.Length > 63 || string.IsNullOrEmpty(r.Password) || r.Password.Length is < 8 or > 128)
            throw new BusinessException(LocalizedText.Select("Informe nome (letras, números, _ e -), usuário e senha (8 a 128 caracteres) do banco novo.",
                "Enter the new database name (letters, digits, _ and -), user and password (8 to 128 characters)."), "logical_backup.restore_input_invalid");
        return await service.RequestRestoreAsync(r.CompanyId, r.UserId, r.BackupId, r.Name, r.Username, r.Password, ct);
    }

    public async Task<Unit> Handle(DeleteLogicalBackupCommand r, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "admin", ct)) throw new ForbiddenException();
        await OwnedAsync(r.CompanyId, r.DatabaseId, r.BackupId, ct);
        await service.DeleteAsync(r.CompanyId, r.BackupId, ct);
        return Unit.Value;
    }

    private async Task RequireAsync(Guid companyId, Guid userId, Guid databaseId, string permission, CancellationToken ct)
    {
        var database = await authorization.AssertDatabasePermissionAsync(companyId, userId, databaseId, permission, ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco não encontrado.", "Database not found."));
        if (!database.LogicalBackupOnly || LogicalBackupSupport.Engine(database.Engine) is null)
            throw new BusinessException(LocalizedText.Select("Backup lógico vale para bancos externos ou gerenciados em nuvem (PostgreSQL, MySQL, MariaDB e MongoDB).",
                "Logical backup applies to external or cloud-managed databases (PostgreSQL, MySQL, MariaDB and MongoDB)."), "logical_backup.unsupported");
    }

    private async Task OwnedAsync(Guid companyId, Guid databaseId, Guid backupId, CancellationToken ct)
    {
        if (!await context.LogicalBackups.AsNoTracking().AnyAsync(b => b.Id == backupId && b.CompanyId == companyId && b.DatabaseInstanceId == databaseId, ct))
            throw new NotFoundException(LocalizedText.Select("Backup não encontrado.", "Backup not found."));
    }
}
