using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record TestServerCommand(Guid CompanyId, Guid UserId, Guid ServerId) : IRequest<TestServerResultDto>;

public record TestServerResultDto(bool Success, string? Error);

public class TestServerCommandHandler : IRequestHandler<TestServerCommand, TestServerResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEncryptionService _encryption;
    private readonly IAuthorizationService _authorization;
    private readonly IServerBootstrapDbContext _bootstrapContext;

    public TestServerCommandHandler(IApplicationDbContext context, IControlPlaneOrchestrator orchestrator, IEncryptionService encryption, IAuthorizationService authorization, IServerBootstrapDbContext bootstrapContext)
    {
        _context = context;
        _orchestrator = orchestrator;
        _encryption = encryption;
        _authorization = authorization;
        _bootstrapContext = bootstrapContext;
    }

    public async Task<TestServerResultDto> Handle(TestServerCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        var server = await _context.Servers
            .FirstOrDefaultAsync(s => s.Id == request.ServerId && s.CompanyId == request.CompanyId, cancellationToken);

        if (server == null) throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."));

        await ServerBootstrapGuard.EnsureResolvedAsync(_bootstrapContext, request.CompanyId, server.Id, cancellationToken);

        var credentials = await ServerSshCredentials.ResolveAsync(_context, _encryption, server, cancellationToken);
        var result = await _orchestrator.TestSshConnectionAsync(server.Host, server.SshPort, server.SshUser, credentials.PrivateKey, credentials.Password, server.HostKeyFingerprint, cancellationToken);

        server.Status = result.Success ? HealthStatus.Healthy : HealthStatus.Unreachable;
        if (result.Success)
        {
            server.LastSeenAt = DateTime.UtcNow;
            if (result.Platform != null)
            {
                server.Metadata = $"{{\"platform\":\"{result.Platform}\"}}";
            }
            if (!string.IsNullOrEmpty(result.NewFingerprint))
            {
                server.HostKeyFingerprint = result.NewFingerprint;
            }
        }
        
        server.MarkAsUpdated();
        _context.Servers.Update(server);
        await _context.SaveChangesAsync(cancellationToken);

        return new TestServerResultDto(result.Success, result.Success ? null : LocalizedText.Select(
            "Não foi possível conectar ao servidor. Confira o endereço, a identidade SSH e as credenciais.",
            "Unable to connect to the server. Check the address, SSH identity and credentials."));
    }
}
