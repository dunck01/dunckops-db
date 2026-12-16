using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

// Internal admission step. Temporary SSH credentials must never be persisted here.
public sealed record ReserveServerBootstrapCommand(Guid CompanyId, Guid UserId, Guid OperationId,
    string Name, string Host, int SshPort, string ExpectedFingerprint)
    : IRequest<ServerBootstrapReservation>, IQuotaMutationCommand;

public sealed record ServerBootstrapReservation(Guid ServerId, Guid OperationId);

public sealed class ReserveServerBootstrapCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IAuthorizationService authorization,
    IEncryptionService encryption,
    IControlPlaneOrchestrator orchestrator) : IRequestHandler<ReserveServerBootstrapCommand, ServerBootstrapReservation>
{
    public async Task<ServerBootstrapReservation> Handle(ReserveServerBootstrapCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        if (request.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 160 ||
            string.IsNullOrWhiteSpace(request.Host) || request.Host.Length > 255 || request.Host != request.Host.Trim() ||
            request.Host.Any(char.IsControl) || request.SshPort is < 1 or > 65535 ||
            request.ExpectedFingerprint is null || !Regex.IsMatch(request.ExpectedFingerprint,
                @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            throw new BusinessException(LocalizedText.Select("Dados da reserva de servidor inválidos.", "Invalid server reservation data."),
                "server.bootstrap_invalid_reservation");

        var prior = await bootstrapContext.ServerBootstrapOperations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == request.OperationId && o.CompanyId == request.CompanyId, cancellationToken);
        if (prior != null)
        {
            var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(
                s => s.Id == prior.ServerId && s.CompanyId == request.CompanyId, cancellationToken);
            if (server == null || prior.RequestedByUserId != request.UserId || server.Name != request.Name ||
                prior.Host != request.Host || prior.SshPort != request.SshPort || prior.ExpectedFingerprint != request.ExpectedFingerprint)
                throw new BusinessException(LocalizedText.Select(
                    "Esta operação já está vinculada a outra solicitação.",
                    "This operation is already associated with a different request."), "server.bootstrap_reservation_conflict");
            return new ServerBootstrapReservation(prior.ServerId, prior.Id);
        }

        var company = await context.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Empresa não encontrada.", "Company not found."), "company.not_found");
        if (await context.Servers.AsNoTracking().AnyAsync(s => s.CompanyId == request.CompanyId && s.IsActive &&
                s.Host.ToLower() == request.Host.ToLower() && s.SshPort == request.SshPort, cancellationToken))
            throw new BusinessException(LocalizedText.Select(
                "Já existe um servidor cadastrado com este endereço e porta SSH.",
                "A server with this address and SSH port is already registered."), "server.host_already_registered");

        var keys = orchestrator.GenerateServiceUserKeyPair();
        var secret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"server-{request.Name}-ssh-private-key",
            EncryptedValue = encryption.Encrypt(keys.PrivateKey),
            Provider = SecretProvider.Local
        };
        var serverToReserve = new Server
        {
            CompanyId = request.CompanyId,
            Name = request.Name,
            Host = request.Host,
            SshPort = request.SshPort,
            SshUser = "db-pitr-agent",
            SshKeySecretId = secret.Id,
            HostKeyFingerprint = request.ExpectedFingerprint,
            Status = HealthStatus.Unknown
        };
        var operation = ServerBootstrapOperation.Reserve(request.CompanyId, serverToReserve.Id, request.UserId,
            secret.Id, request.Host, request.SshPort, request.ExpectedFingerprint, request.OperationId);
        context.Secrets.Add(secret);
        context.Servers.Add(serverToReserve);
        bootstrapContext.ServerBootstrapOperations.Add(operation);
        await context.SaveChangesAsync(cancellationToken);
        return new ServerBootstrapReservation(serverToReserve.Id, operation.Id);
    }
}
