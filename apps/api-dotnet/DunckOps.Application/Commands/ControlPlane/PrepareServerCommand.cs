using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record PrepareServerCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid? StorageConfigId) : IRequest<PrepareServerResultDto>;

public record PrepareServerResultDto(bool Success, string Message);

public class PrepareServerCommandHandler : IRequestHandler<PrepareServerCommand, PrepareServerResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEncryptionService _encryption;
    private readonly IAuthorizationService _authorization;
    private readonly IServerBootstrapDbContext _bootstrapContext;

    public PrepareServerCommandHandler(IApplicationDbContext context, IControlPlaneOrchestrator orchestrator, IEncryptionService encryption, IAuthorizationService authorization, IServerBootstrapDbContext bootstrapContext)
    {
        _context = context;
        _orchestrator = orchestrator;
        _encryption = encryption;
        _authorization = authorization;
        _bootstrapContext = bootstrapContext;
    }

    public async Task<PrepareServerResultDto> Handle(PrepareServerCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        var server = await _context.Servers
            .FirstOrDefaultAsync(s => s.Id == request.ServerId && s.CompanyId == request.CompanyId, cancellationToken);

        if (server == null) throw new NotFoundException("Server not found");

        await ServerBootstrapGuard.EnsureResolvedAsync(_bootstrapContext, request.CompanyId, server.Id, cancellationToken);

        StorageConfig? storageConfig = null;
        if (request.StorageConfigId.HasValue)
        {
            storageConfig = await _context.StorageConfigs
                .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

            if (storageConfig == null) throw new NotFoundException("Storage config not found");
        }

        var credentials = await ServerSshCredentials.ResolveAsync(_context, _encryption, server, cancellationToken);
        var result = await _orchestrator.SetupRemoteWalgAsync(
            server.Host,
            server.SshPort,
            server.SshUser,
            credentials.PrivateKey,
            credentials.Password,
            server.HostKeyFingerprint,
            cancellationToken);

        if (result.Success)
        {
            server.PreparedAt = DateTime.UtcNow;
            server.PreparationStatus = "prepared";
            server.LastSeenAt = DateTime.UtcNow;

            if (!string.IsNullOrEmpty(result.Platform))
            {
                server.WalgVersion = result.Platform;
            }

            if (!string.IsNullOrEmpty(result.NewFingerprint))
            {
                server.HostKeyFingerprint = result.NewFingerprint;
            }

            server.MarkAsUpdated();
            _context.Servers.Update(server);
            await _context.SaveChangesAsync(cancellationToken);
        }

        return new PrepareServerResultDto(result.Success, result.Success
            ? LocalizedText.Select("Preparação concluída.", "Preparation completed.")
            : LocalizedText.Select(
                "Não foi possível preparar o servidor. Confira a conexão e as permissões do usuário de serviço.",
                "Unable to prepare the server. Check the connection and service user permissions."));
    }
}
