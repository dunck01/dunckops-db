using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.Auth;

// Creates the first owner of a fresh installation. Open to the first visitor unless the operator set DUNCKOPS_SETUP_TOKEN.
// That owner installed the server, so it is also its administrator (sees containers and services outside DunckOps).
public sealed record BootstrapOwnerCommand(
    string CompanyName, string AdminName, string AdminEmail, string AdminPassword,
    string? Phone = null, string? SetupToken = null) : IRequest<AuthResultDto>;

public sealed class BootstrapOwnerCommandHandler(
    IApplicationDbContext context, IConfiguration configuration,
    IIdentityProvisioningTransaction transaction, IMediator mediator)
    : IRequestHandler<BootstrapOwnerCommand, AuthResultDto>
{
    public async Task<AuthResultDto> Handle(BootstrapOwnerCommand request, CancellationToken cancellationToken)
    {
        SetupAuthorization.Validate(configuration, request.SetupToken);

        // Serialize bootstrap across API instances.
        await using var provisioning = transaction;
        await provisioning.BeginAsync(cancellationToken);
        if (await context.Companies.AsNoTracking().AnyAsync(cancellationToken))
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Sistema já configurado.", "System already configured."), "setup.already_configured");

        // The first-run screen only asks for the administrator; the organization can be renamed later in Settings.
        var companyName = string.IsNullOrWhiteSpace(request.CompanyName)
            ? DunckOps.Application.Common.Helpers.LocalizedText.Select("Minha organização", "My organization")
            : request.CompanyName.Trim();
        var result = await mediator.Send(new RegisterCommand(companyName, request.AdminName,
            request.AdminEmail, request.AdminPassword, request.Phone, DunckOps.Domain.Enums.SystemRole.SystemAdmin), cancellationToken);
        await provisioning.CommitAsync(cancellationToken);
        return result;
    }
}
