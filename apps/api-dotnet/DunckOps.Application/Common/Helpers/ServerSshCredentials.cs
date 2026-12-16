using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

internal static class ServerSshCredentials
{
    public static async Task<(string? PrivateKey, string? Password)> ResolveAsync(
        IApplicationDbContext context, IEncryptionService encryption, Server server, CancellationToken cancellationToken)
    {
        async Task<string?> ResolveSecretAsync(Guid? id)
        {
            if (!id.HasValue) return null;
            var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(
                s => s.Id == id.Value && s.CompanyId == server.CompanyId, cancellationToken);
            return secret == null ? null : encryption.Decrypt(secret.EncryptedValue);
        }

        return (await ResolveSecretAsync(server.SshKeySecretId), await ResolveSecretAsync(server.SshPasswordSecretId));
    }
}
