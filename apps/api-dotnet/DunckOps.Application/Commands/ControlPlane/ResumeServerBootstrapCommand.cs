using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ResumeServerBootstrapCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId, string SshUser,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshKey,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshPassword) : IRequest<CreateServerResult>, IAuditableCommand
{
    public string ActionName => "server.bootstrap.resume";
    public string EntityType => "ServerBootstrapOperation";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId };
    public object? AuditResultMetadata(object? response) => response is CreateServerResult result
        ? new { result.BootstrapState } : null;
    public override string ToString() => nameof(ResumeServerBootstrapCommand);
}

public sealed class ResumeServerBootstrapCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IAuthorizationService authorization,
    IMediator mediator) : IRequestHandler<ResumeServerBootstrapCommand, CreateServerResult>
{
    public async Task<CreateServerResult> Handle(ResumeServerBootstrapCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (string.IsNullOrWhiteSpace(request.SshUser) || request.SshUser.Length > 100 || request.SshUser.Any(char.IsControl) ||
            request.SshKey?.Length > 10000 || request.SshPassword?.Length > 500)
            throw new BusinessException(LocalizedText.Select("Dados de acesso SSH inválidos.", "Invalid SSH access details."),
                "server.bootstrap_invalid_access");

        var operation = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(o =>
            o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Operação de cadastro não encontrada.", "Registration operation not found."), "server.bootstrap_operation_not_found");
        if (operation.RequestedByUserId != request.UserId)
            throw new ForbiddenException(LocalizedText.Select(
                "Somente o solicitante original pode retomar ou recuperar esta reserva.",
                "Only the original requester can resume or recover this reservation."), "server.bootstrap_requester_required");
        if (operation.State != ServerBootstrapState.Reserved)
            return new CreateServerResult(operation.ServerId, operation.Id, ServerBootstrapGuard.ToClientState(operation.State));

        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(s => s.Id == operation.ServerId &&
            s.CompanyId == request.CompanyId && s.IsActive, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."), "server.not_found");
        return await mediator.Send(new CreateServerCommand(request.CompanyId, request.UserId, server.Name, operation.Host,
            operation.SshPort, request.SshUser, request.SshKey, request.SshPassword, operation.ExpectedFingerprint, operation.Id), cancellationToken);
    }
}
