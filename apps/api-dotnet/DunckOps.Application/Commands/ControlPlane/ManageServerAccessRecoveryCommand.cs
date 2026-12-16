using System.Text.Json.Serialization;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using MediatR;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ManageServerAccessRecoveryCommand(Guid CompanyId, Guid UserId, string Action, Guid ServerId, bool Consent,
    [property: JsonIgnore] string? Passphrase = null, [property: JsonIgnore] string? Package = null,
    [property: JsonIgnore] string? RootPrivateKey = null, [property: JsonIgnore] string? RootPassword = null)
    : IRequest<ServerAccessRecoveryResult>, IAuditableCommand
{
    public string ActionName => "server.access.recovery." + Action;
    public string EntityType => "Server";
    public Guid? EntityId => ServerId == Guid.Empty ? null : ServerId;
    public object AuditMetadata => new { ServerId, Action, Consent };
    public object? AuditResultMetadata(object? result) => result is ServerAccessRecoveryResult r ? new { r.State, r.ServerId, r.Records, r.ActiveKeyId } : null;
    public override string ToString() => nameof(ManageServerAccessRecoveryCommand);
}
public sealed class ManageServerAccessRecoveryCommandHandler(IAuthorizationService authorization, IServerAccessRecovery service)
    : IRequestHandler<ManageServerAccessRecoveryCommand, ServerAccessRecoveryResult>
{
    public async Task<ServerAccessRecoveryResult> Handle(ManageServerAccessRecoveryCommand r, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "owner", ct)) throw new ForbiddenException();
        if (!r.Consent) throw new BusinessException(LocalizedText.Select("Confirme o impacto da operação de recuperação.", "Confirm the recovery operation impact."), "server.recovery_consent_required");
        try
        {
            return r.Action switch {
                "export" => await service.ExportAsync(r.CompanyId, r.ServerId, r.Passphrase!, ct),
                "preview" or "restore" => await service.RestoreAsync(r.CompanyId, r.UserId, r.Package!, r.Passphrase!, r.Action == "restore", ct, r.RootPrivateKey, r.RootPassword),
                "rewrap" => await service.RewrapAsync(r.CompanyId, ct),
                _ => throw new InvalidOperationException()
            };
        }
        catch (Exception e) when (e is not OperationCanceledException && e is not BusinessException)
        {
            throw new BusinessException(LocalizedText.Select(
                "A recuperação não foi confirmada. Confira pacote, senha, chaves disponíveis e conflitos no catálogo. Não repita alterações remotas nem exclua evidências.",
                "Recovery was not confirmed. Check the package, password, available keys, and catalog conflicts. Do not repeat remote changes or remove evidence."), "server.recovery_unconfirmed");
        }
    }
}
