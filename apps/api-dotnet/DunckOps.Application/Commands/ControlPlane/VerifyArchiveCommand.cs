using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record VerifyArchiveCommand(Guid CompanyId, Guid UserId, Guid ServerId) : IRequest<VerifyArchiveResultDto>;

public record VerifyArchiveResultDto(bool Success, string Message);

public class VerifyArchiveCommandHandler : IRequestHandler<VerifyArchiveCommand, VerifyArchiveResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IAuthorizationService _authorization;
    private readonly IServerBootstrapDbContext _bootstrapContext;

    public VerifyArchiveCommandHandler(IApplicationDbContext context, IControlPlaneOrchestrator orchestrator, IAuthorizationService authorization, IServerBootstrapDbContext bootstrapContext)
    {
        _context = context;
        _orchestrator = orchestrator;
        _authorization = authorization;
        _bootstrapContext = bootstrapContext;
    }

    public async Task<VerifyArchiveResultDto> Handle(VerifyArchiveCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        var server = await _context.Servers
            .FirstOrDefaultAsync(s => s.Id == request.ServerId && s.CompanyId == request.CompanyId, cancellationToken);

        if (server == null) throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."));

        await ServerBootstrapGuard.EnsureResolvedAsync(_bootstrapContext, request.CompanyId, server.Id, cancellationToken);

        var storageConfig = await _context.StorageConfigs.AsNoTracking()
            .FirstOrDefaultAsync(sc => sc.CompanyId == request.CompanyId, cancellationToken);

        if (storageConfig == null)
        {
            return new VerifyArchiveResultDto(false, LocalizedText.Select(
                "Nenhuma configuração de storage foi encontrada para esta empresa.",
                "No storage configuration was found for this company."));
        }

        var result = await _orchestrator.VerifyArchiveCommandAsync(server, storageConfig, cancellationToken);

        if (result.Success && !string.IsNullOrEmpty(result.NewFingerprint))
        {
            server.HostKeyFingerprint = result.NewFingerprint;
            server.MarkAsUpdated();
            _context.Servers.Update(server);
            await _context.SaveChangesAsync(cancellationToken);
        }

        return new VerifyArchiveResultDto(result.Success, result.Success
            ? LocalizedText.Select(
                "Solicitação enviada ao servidor. A presença de artefatos no storage ainda não foi verificada.",
                "Request sent to the server. Artifact presence in storage has not yet been verified.")
            : LocalizedText.Select(
                "Não foi possível executar a solicitação. Verifique a conexão e as permissões do servidor.",
                "Unable to execute the request. Check the server connection and permissions."));
    }
}
