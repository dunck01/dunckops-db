using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

/// <summary>
/// Turns internet access to a managed database on or off. The agent publishes a proxy port on every interface of the
/// server and forwards to the database over its Docker network: the database is not recreated or restarted.
/// </summary>
public record UpdateDatabasePublicAccessCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, bool Enabled, int? PublicPort, string? AllowedSources)
    : IRequest<DatabasePublicAccessDto>;

public record DatabasePublicAccessDto(bool Enabled, int? PublicPort, string? AllowedSources, bool Running);

public class UpdateDatabasePublicAccessCommandHandler : IRequestHandler<UpdateDatabasePublicAccessCommand, DatabasePublicAccessDto>
{
    // Ports DunckOps itself or common services use on the server: refused up front with a clear message.
    private static readonly int[] ReservedPorts = [22, 80, 443, 8585, 8586, 9000, 9100];

    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public UpdateDatabasePublicAccessCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<DatabasePublicAccessDto> Handle(UpdateDatabasePublicAccessCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException("Forbidden");

        var database = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken)
            ?? throw new NotFoundException("Banco de dados não encontrado.", "database.not_found");

        if (database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone) || string.IsNullOrWhiteSpace(database.ContainerId) && string.IsNullOrWhiteSpace(database.Name))
            throw new BusinessException(LocalizedText.Select(
                "O acesso pela internet está disponível para bancos criados pelo DunckOps neste servidor.",
                "Internet access is available for databases created by DunckOps on this server."), "public_access.unsupported_database");
        var internalPort = database.Engine switch
        {
            DatabaseEngine.Postgresql => 5432,
            DatabaseEngine.Mysql or DatabaseEngine.Mariadb => 3306,
            DatabaseEngine.Mongodb => 27017,
            // The Cassandra driver discovers the node by its internal address after connecting: not reachable through a proxy.
            _ => throw new BusinessException(LocalizedText.Select(
                "O acesso pela internet ainda não está disponível para Apache Cassandra. Use um túnel SSH até o servidor.",
                "Internet access is not available for Apache Cassandra yet. Use an SSH tunnel to the server."), "public_access.unsupported_engine")
        };

        int? port = null;
        string? allowed = null;
        if (request.Enabled)
        {
            if (request.PublicPort is { } wanted)
            {
                if (wanted is < 1024 or > 65535)
                    throw new BusinessException(LocalizedText.Select("Escolha uma porta entre 1024 e 65535.", "Choose a port between 1024 and 65535."), "public_access.invalid_port");
                if (ReservedPorts.Contains(wanted) || wanted == database.PublishedPort)
                    throw new BusinessException(LocalizedText.Select(
                        "Essa porta já é usada pelo DunckOps ou por este banco. Escolha outra.", "That port is already used by DunckOps or by this database. Choose another."),
                        "public_access.port_in_use");
                port = wanted;
            }
            allowed = NormalizeAllowedSources(request.AllowedSources);
        }

        var state = await _dockerAgentRunner.SetPublicAccessAsync(database.ResolveContainerName(), request.Enabled, internalPort, port, allowed, cancellationToken);
        database.SetPublicAccess(state.Enabled, state.PublicPort, state.Allow);

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            ProjectId = database.ProjectId,
            UserId = request.UserId,
            Action = state.Enabled ? "database.public_access.enabled" : "database.public_access.disabled",
            EntityType = "DatabaseInstance",
            EntityId = database.Id,
            Metadata = JsonSerializer.Serialize(new { databaseName = database.Name, publicPort = state.PublicPort, allowedSources = state.Allow })
        });
        await _context.SaveChangesAsync(cancellationToken);
        return new DatabasePublicAccessDto(state.Enabled, state.PublicPort, state.Allow, state.Running);
    }

    // Accepts IPs and CIDRs separated by commas, spaces or lines; stored comma-separated. Empty = any source.
    private static string? NormalizeAllowedSources(string? raw)
    {
        var items = (raw ?? "").Split([',', ' ', '\n', '\r', ';', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (items.Count > 50)
            throw new BusinessException(LocalizedText.Select("Informe no máximo 50 IPs ou faixas.", "Enter at most 50 IPs or ranges."), "public_access.too_many_sources");
        foreach (var item in items)
        {
            if (!IPAddress.TryParse(item, out _) && !IPNetwork.TryParse(item, out _))
                throw new BusinessException(LocalizedText.Select(
                    $"\"{item}\" não é um IP nem uma faixa válida (ex.: 203.0.113.10 ou 203.0.113.0/24).",
                    $"\"{item}\" is not a valid IP or range (e.g. 203.0.113.10 or 203.0.113.0/24)."), "public_access.invalid_source");
        }
        var joined = string.Join(',', items);
        return joined.Length == 0 ? null : joined.Length <= 1024 ? joined
            : throw new BusinessException(LocalizedText.Select("Lista de IPs longa demais.", "IP list is too long."), "public_access.too_many_sources");
    }
}
