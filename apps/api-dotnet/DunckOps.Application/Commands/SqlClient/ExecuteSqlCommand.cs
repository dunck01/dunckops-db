using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.SqlClient;

public record ExecuteSqlCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    string Query,
    bool ReadOnly,
    int? MaxRows = null,
    string? RequestIpAddress = null,
    string? RequestUserAgent = null
) : IRequest<ExecuteSqlResultDto>, IAuditableCommand
{
    public string ActionName => "sql_client.query";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        StatementSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Query))).ToLowerInvariant(),
        ReadOnly = true,
        MaxRows
    };
    public object? AuditResultMetadata(object? response) => response is ExecuteSqlResultDto result
        ? new { result.RowCount, result.Truncated }
        : null;
}

public record ExecuteSqlResultDto(
    List<Dictionary<string, object?>>? Rows,
    int RowCount,
    List<ExecuteSqlFieldDto>? Fields,
    bool Truncated
);

public record ExecuteSqlFieldDto(string Name, int DataTypeID);

public class ExecuteSqlCommandHandler : IRequestHandler<ExecuteSqlCommand, ExecuteSqlResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IConfiguration _configuration;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public ExecuteSqlCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator,
        IConfiguration configuration,
        IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _configuration = configuration;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<ExecuteSqlResultDto> Handle(ExecuteSqlCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new BusinessException("Query cannot be empty.");
        }

        if (request.Query.Length > 50_000)
        {
            throw new BusinessException("Query must not exceed 50000 characters.");
        }

        var readOnly = request.ReadOnly;
        if (!readOnly)
        {
            throw new ForbiddenException("SQL client only supports read-only queries.");
        }

        var maxRows = request.MaxRows ?? 1000;
        if (maxRows is < 1 or > 1000)
        {
            throw new BusinessException("MaxRows must be between 1 and 1000.");
        }

        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.DataRead, cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        var capabilities = _engineAdapterRegistry.GetStaticCapabilities(database.Engine);
        DunckOps.Application.Common.EngineCapabilityGuard.Require(capabilities.SupportsSqlClient, capabilities, "O cliente de consultas não está disponível para esta engine.", "The query client is not available for this engine.", "sql_client.engine_not_supported");

        var normalizedQuery = request.Query.Trim();
        // MongoDB and Cassandra (CQL) use engine-native guards in the orchestrator, not SQL keyword checks.
        var isMongo = database.Engine is DunckOps.Domain.Enums.DatabaseEngine.Mongodb or DunckOps.Domain.Enums.DatabaseEngine.Cassandra;
        var firstKeyword = GetFirstKeyword(normalizedQuery);

        if (readOnly && database.Engine is DunckOps.Domain.Enums.DatabaseEngine.Mysql or DunckOps.Domain.Enums.DatabaseEngine.Mariadb)
        {
            normalizedQuery = ReadOnlyQueryGuard.MySql(normalizedQuery, database.DatabaseName!, maxRows);
        }
        else if (readOnly && !isMongo)
        {
            if (firstKeyword is not ("SELECT" or "WITH" or "VALUES" or "TABLE" or "SHOW" or "EXPLAIN"))
            {
                throw new ForbiddenException("Only read-only SQL statements are allowed.");
            }

            var blockedKeywords = new[]
            {
                "INSERT", "UPDATE", "DELETE", "MERGE", "DROP", "ALTER", "CREATE", "TRUNCATE",
                "COPY", "CALL", "DO", "GRANT", "REVOKE", "COMMENT", "REFRESH", "REINDEX", "VACUUM", "INTO",
                "PG_READ_FILE", "PG_READ_BINARY_FILE", "PG_LS_DIR", "PG_STAT_FILE", "PG_LOGDIR_LS",
                "PG_LS_LOGDIR", "PG_LS_WALDIR", "PG_LS_ARCHIVE_STATUSDIR", "PG_LS_TMPDIR",
                "PG_TERMINATE_BACKEND", "PG_CANCEL_BACKEND", "PG_RELOAD_CONF", "PG_ROTATE_LOGFILE",
                "PG_CREATE_RESTORE_POINT", "PG_SWITCH_WAL", "PG_WAL_REPLAY_PAUSE", "PG_WAL_REPLAY_RESUME",
                "PG_NOTIFY", "PG_ADVISORY_LOCK", "PG_TRY_ADVISORY_LOCK", "PG_ADVISORY_XACT_LOCK",
                "NEXTVAL", "SETVAL", "PG_SLEEP", "DBLINK", "DBLINK_EXEC", "LO_IMPORT", "LO_EXPORT"
            };
            var upperQuery = normalizedQuery.ToUpperInvariant();

            if (blockedKeywords.Any(k => Regex.IsMatch(upperQuery, $@"\b{k}\b")))
            {
                throw new ForbiddenException("Write operations are not allowed in read-only mode.");
            }

            if (firstKeyword == "EXPLAIN" && Regex.IsMatch(upperQuery, @"\bANALYZE\b"))
            {
                throw new ForbiddenException("EXPLAIN ANALYZE is not allowed in read-only mode.");
            }

            if (HasMultipleStatements(normalizedQuery))
            {
                throw new BusinessException("Only one SQL statement is allowed.");
            }
        }

        var statementHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedQuery))).ToLowerInvariant();
        _context.AuditLogs.Add(new DunckOps.Domain.Entities.AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            EntityType = "DatabaseInstance",
            EntityId = request.DatabaseId,
            Action = "sql_client.query.attempt",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new { statementHash, readOnly = true, maxRows })
        });
        await _context.SaveChangesAsync(cancellationToken);

        var result = await _orchestrator.ExecuteSqlAsync(database, normalizedQuery, readOnly: readOnly, cancellationToken: cancellationToken, maxRows: maxRows);

        if (!result.Success)
        {
            throw new BusinessException(result.Error ?? "Query execution failed");
        }

        var fields = result.Fields?.Select(f => new ExecuteSqlFieldDto(f.Name, f.DataTypeID)).ToList();

        return new ExecuteSqlResultDto(result.Rows, result.RowCount, fields, result.Truncated);
    }

    private static bool HasMultipleStatements(string query)
    {
        var hasStatementContent = false;
        var hasSeparator = false;
        var blockCommentDepth = 0;
        var inSingleQuotedString = false;
        var inQuotedIdentifier = false;
        var inBacktickIdentifier = false;
        var inBracketIdentifier = false;
        var inLineComment = false;
        string? dollarQuote = null;

        for (var i = 0; i < query.Length; i++)
        {
            var current = query[i];
            var next = i + 1 < query.Length ? query[i + 1] : '\0';

            if (inLineComment)
            {
                if (current is '\r' or '\n') inLineComment = false;
                continue;
            }

            if (blockCommentDepth > 0)
            {
                if (current == '/' && next == '*')
                {
                    blockCommentDepth++;
                    i++;
                }
                else if (current == '*' && next == '/')
                {
                    blockCommentDepth--;
                    i++;
                }
                continue;
            }

            if (dollarQuote != null)
            {
                if (query.AsSpan(i).StartsWith(dollarQuote, StringComparison.Ordinal))
                {
                    i += dollarQuote.Length - 1;
                    dollarQuote = null;
                }
                continue;
            }

            if (inSingleQuotedString)
            {
                if (current == '\'')
                {
                    if (next == '\'') i++;
                    else inSingleQuotedString = false;
                }
                continue;
            }

            if (inQuotedIdentifier)
            {
                if (current == '"')
                {
                    if (next == '"') i++;
                    else inQuotedIdentifier = false;
                }
                continue;
            }

            if (inBacktickIdentifier)
            {
                if (current == '`')
                {
                    if (next == '`') i++;
                    else inBacktickIdentifier = false;
                }
                continue;
            }

            if (inBracketIdentifier)
            {
                if (current == ']')
                {
                    if (next == ']') i++;
                    else inBracketIdentifier = false;
                }
                continue;
            }

            if (current == '-' && next == '-')
            {
                inLineComment = true;
                i++;
                continue;
            }

            if (current == '/' && next == '*')
            {
                blockCommentDepth = 1;
                i++;
                continue;
            }

            if (hasSeparator && !char.IsWhiteSpace(current) && current != ';') return true;

            if (current == '$')
            {
                var tagEnd = query.IndexOf('$', i + 1);
                if (tagEnd >= 0 && (tagEnd == i + 1 || IsDollarTag(query.AsSpan(i + 1, tagEnd - i - 1))))
                {
                    dollarQuote = query[i..(tagEnd + 1)];
                    hasStatementContent = true;
                    i = tagEnd;
                    continue;
                }
            }

            if (current == '\'')
            {
                inSingleQuotedString = true;
                hasStatementContent = true;
                continue;
            }

            if (current == '"')
            {
                inQuotedIdentifier = true;
                hasStatementContent = true;
                continue;
            }

            if (current == '`')
            {
                inBacktickIdentifier = true;
                hasStatementContent = true;
                continue;
            }

            if (current == '[')
            {
                inBracketIdentifier = true;
                hasStatementContent = true;
                continue;
            }

            if (current == ';')
            {
                if (hasStatementContent) hasSeparator = true;
                hasStatementContent = false;
                continue;
            }

            if (!char.IsWhiteSpace(current))
            {
                if (hasSeparator) return true;
                hasStatementContent = true;
            }
        }

        return false;
    }

    private static string? GetFirstKeyword(string query)
    {
        var index = 0;
        while (index < query.Length)
        {
            while (index < query.Length && char.IsWhiteSpace(query[index])) index++;

            if (index + 1 < query.Length && query[index] == '-' && query[index + 1] == '-')
            {
                index += 2;
                while (index < query.Length && query[index] is not ('\r' or '\n')) index++;
                continue;
            }

            if (index + 1 < query.Length && query[index] == '/' && query[index + 1] == '*')
            {
                index += 2;
                var depth = 1;
                while (index < query.Length && depth > 0)
                {
                    if (index + 1 < query.Length && query[index] == '/' && query[index + 1] == '*')
                    {
                        depth++;
                        index += 2;
                    }
                    else if (index + 1 < query.Length && query[index] == '*' && query[index + 1] == '/')
                    {
                        depth--;
                        index += 2;
                    }
                    else
                    {
                        index++;
                    }
                }

                if (depth != 0) return null;
                continue;
            }

            break;
        }

        var start = index;
        while (index < query.Length && char.IsLetter(query[index])) index++;
        return start == index ? null : query[start..index].ToUpperInvariant();
    }

    private static bool IsDollarTag(ReadOnlySpan<char> tag)
    {
        if (tag.Length == 0 || !(char.IsLetter(tag[0]) || tag[0] == '_')) return false;
        for (var i = 1; i < tag.Length; i++)
        {
            if (!(char.IsLetterOrDigit(tag[i]) || tag[i] == '_')) return false;
        }
        return true;
    }
}
