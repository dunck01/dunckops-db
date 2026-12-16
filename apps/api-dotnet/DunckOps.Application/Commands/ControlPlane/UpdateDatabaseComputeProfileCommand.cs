using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record UpdateDatabaseComputeProfileCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, string ComputeProfile) : IRequest<UpdateDatabaseComputeProfileResultDto>;

public record UpdateDatabaseComputeProfileResultDto(bool Success, string ComputeProfile, string? Message);

public class UpdateDatabaseComputeProfileCommandHandler : IRequestHandler<UpdateDatabaseComputeProfileCommand, UpdateDatabaseComputeProfileResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public UpdateDatabaseComputeProfileCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<UpdateDatabaseComputeProfileResultDto> Handle(UpdateDatabaseComputeProfileCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Forbidden");
        }

        var database = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado.", "database.not_found");
        }

        var profile = ParseProfile(request.ComputeProfile);
        if (database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            await ApplyProfileToDockerPostgresAsync(database.Name, profile, cancellationToken);
        }

        database.SetComputeProfile(profile);

        await _context.SaveChangesAsync(cancellationToken);

        var message = database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone
            ? DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil aplicado. O PostgreSQL foi reiniciado para ativar as configurações.", "Profile applied. PostgreSQL was restarted to activate the settings.")
            : DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil salvo nos metadados. Bancos externos devem ser ajustados no provedor de origem.", "Profile saved in metadata. External databases must be adjusted at the source provider.");

        return new UpdateDatabaseComputeProfileResultDto(true, profile.ToString().ToLower(), message);
    }

    private async Task ApplyProfileToDockerPostgresAsync(string containerName, DatabaseComputeProfile profile, CancellationToken cancellationToken)
    {
        await _dockerAgentRunner.StartContainerAsync(containerName, cancellationToken);

        var command = profile switch
        {
            DatabaseComputeProfile.Production => "printf '%s\\n' \"shared_buffers = '128MB'\" \"max_connections = 100\" \"work_mem = '4MB'\" \"maintenance_work_mem = '64MB'\" \"jit = off\" >> \"$PGDATA/postgresql.auto.conf\"",
            DatabaseComputeProfile.Standard => "printf '%s\\n' \"shared_buffers = '64MB'\" \"max_connections = 50\" \"work_mem = '2MB'\" \"maintenance_work_mem = '32MB'\" \"effective_cache_size = '256MB'\" \"jit = off\" >> \"$PGDATA/postgresql.auto.conf\"",
            _ => "printf '%s\\n' \"shared_buffers = '32MB'\" \"max_connections = 20\" \"work_mem = '1MB'\" \"maintenance_work_mem = '16MB'\" \"effective_cache_size = '128MB'\" \"jit = off\" >> \"$PGDATA/postgresql.auto.conf\""
        };

        var result = await _dockerAgentRunner.ExecInContainerAsync(containerName, new[] { "/bin/sh", "-lc", command }, cancellationToken: cancellationToken);
        if (result.Code != 0)
        {
            throw new ServiceUnavailableException($"Falha ao aplicar perfil no PostgreSQL: {result.StdErr}", "database.compute_profile.apply_failed");
        }

        await _dockerAgentRunner.RestartContainerAsync(containerName, cancellationToken);
    }

    private static DatabaseComputeProfile ParseProfile(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "production" => DatabaseComputeProfile.Production,
            "standard" => DatabaseComputeProfile.Standard,
            "light" => DatabaseComputeProfile.Light,
            _ => throw new ArgumentException(LocalizedText.Select("Perfil de compute inválido.", "Invalid compute profile."), nameof(value))
        };
    }
}
