using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

public sealed class ServerBootstrapAccess(Server server, string privateKey)
{
    public Server Server { get; } = server;
    [System.Text.Json.Serialization.JsonIgnore]
    public string PrivateKey { get; } = privateKey;
}

public static class ServerBootstrapAccessResolver
{
    public static async Task<ServerBootstrapAccess> ResolveAsync(IApplicationDbContext context,
        IEncryptionService encryption, ServerBootstrapOperation operation, CancellationToken cancellationToken)
    {
        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(s => s.Id == operation.ServerId &&
            s.CompanyId == operation.CompanyId && s.IsActive, cancellationToken);
        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(s => s.Id == operation.ServiceKeySecretId &&
            s.CompanyId == operation.CompanyId, cancellationToken);
        if (server == null || secret == null || server.SshUser != "db-pitr-agent" || server.Host != operation.Host ||
            server.SshPort != operation.SshPort || server.SshKeySecretId != operation.ServiceKeySecretId ||
            server.HostKeyFingerprint != operation.ExpectedFingerprint)
            throw new BusinessException(LocalizedText.Select(
                "A reserva do servidor precisa de reconciliação antes da conexão.",
                "The server reservation requires reconciliation before connecting."), "server.bootstrap_identity_mismatch");

        return new ServerBootstrapAccess(server, encryption.Decrypt(secret.EncryptedValue));
    }
}
