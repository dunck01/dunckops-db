using System;
using System.Linq;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Data;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseSeeder");
        var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var configuration = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        var encryptionService = scope.ServiceProvider.GetRequiredService<IEncryptionService>();

        try
        {
            if (context.Database.IsRelational())
            {
                await context.Database.MigrateAsync();
            }

            await SeedSystemAdminAsync(context, passwordHasher, configuration, logger);
            await EnsureInstallationOwnerIsServerAdminAsync(context, logger);
            await EncryptExistingSecretsAsync(context, encryptionService, configuration, logger);

            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while seeding the database.");
            throw;
        }
    }

    private static async Task SeedSystemAdminAsync(
        ApplicationDbContext context,
        IPasswordHasher passwordHasher,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        ILogger logger)
    {
        if (IsProduction(configuration))
        {
            logger.LogInformation("Skipping legacy SystemAdmin seed in Production. Use /setup for first access.");
            return;
        }

        var adminEmail = configuration["SEED_ADMIN_EMAIL"];
        var adminPassword = configuration["SEED_ADMIN_PASSWORD"];

        adminEmail ??= "admin@dunckops.com";
        adminPassword ??= "Admin@123";

        if (await context.Users.AnyAsync(u => u.Email == adminEmail))
        {
            logger.LogInformation("SystemAdmin already seeded ({Email}). Skipping.", adminEmail);
            return;
        }

        logger.LogInformation("Seeding SystemAdmin with email: {Email}...", adminEmail);

        var adminUser = User.Create("Super Admin", adminEmail, passwordHasher.HashPassword(adminPassword), SystemRole.SystemAdmin);

        var adminCompany = new Company
        {
            Name = "DunckOps Admin",
            Slug = "dunckops-admin",
            Status = CompanyStatus.Active
        };

        var adminMember = new CompanyMember
        {
            Company = adminCompany,
            User = adminUser,
            Role = CompanyRole.Owner,
            AccessScope = AccessScope.AllDatabases
        };

        await context.Users.AddAsync(adminUser);
        await context.Companies.AddAsync(adminCompany);
        await context.CompanyMembers.AddAsync(adminMember);

        logger.LogInformation("SystemAdmin seeded successfully.");
    }

    // Installations created before the setup owner became the server administrator: when nobody is, the first owner of
    // the oldest organization (the one created at /setup) is promoted, so it sees the server's containers again.
    // Owners of other organizations are never promoted.
    private static async Task EnsureInstallationOwnerIsServerAdminAsync(ApplicationDbContext context, ILogger logger)
    {
        if (await context.Users.AnyAsync(u => u.SystemRole == SystemRole.SystemAdmin)) return;
        var ownerId = await context.CompanyMembers.AsNoTracking()
            .Where(m => m.Role == CompanyRole.Owner)
            .Join(context.Companies.AsNoTracking(), m => m.CompanyId, c => c.Id, (m, c) => new { m.UserId, CompanyCreated = c.CreatedAt, MemberCreated = m.CreatedAt })
            .OrderBy(x => x.CompanyCreated).ThenBy(x => x.MemberCreated)
            .Select(x => (Guid?)x.UserId)
            .FirstOrDefaultAsync();
        if (ownerId is null) return;
        var owner = await context.Users.SingleOrDefaultAsync(u => u.Id == ownerId.Value && u.Status == UserStatus.Active);
        if (owner is null) return;
        owner.PromoteToSystemAdmin();
        logger.LogInformation("Installation owner {UserId} promoted to server administrator.", owner.Id);
    }

    private static bool IsProduction(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var environment = configuration["ASPNETCORE_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"];
        return string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVersioned(string value) =>
        value.StartsWith("v1:gcm:", StringComparison.Ordinal) || value.StartsWith("v2:gcm:", StringComparison.Ordinal);

    private static async Task EncryptExistingSecretsAsync(ApplicationDbContext context, IEncryptionService encryptionService,
        Microsoft.Extensions.Configuration.IConfiguration configuration, ILogger logger)
    {
        logger.LogInformation("Checking for legacy or multiply-encrypted secrets to comply with LGPD...");

        var secrets = await context.Secrets.ToListAsync();
        var fixedCount = 0;

        foreach (var secret in secrets)
        {
            var stored = secret.EncryptedValue;
            if (string.IsNullOrEmpty(stored)) continue;
            try
            {
                string plaintext;
                var layers = 0;
                if (IsVersioned(stored))
                {
                    // Never treat an undecryptable ciphertext as plaintext (missing key, corruption): keep it untouched.
                    try { plaintext = encryptionService.Decrypt(stored); layers = 1; }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Secret {Id} ({Name}) could not be decrypted; left unchanged.", secret.Id, secret.Name);
                        continue;
                    }
                    // Only an explicitly versioned inner value is a further encryption layer. A decrypted plaintext is
                    // never fed to the legacy decryptor: random keys/passwords often look like base64 and would be corrupted.
                    while (IsVersioned(plaintext))
                    {
                        try { plaintext = encryptionService.Decrypt(plaintext); layers++; }
                        catch { break; }
                    }
                    if (layers == 1) continue; // Already correctly encrypted once.
                }
                else if (IsProbablyLegacyEncrypted(stored))
                {
                    try
                    {
                        plaintext = encryptionService.Decrypt(stored);
                        if (plaintext == stored) continue;
                    }
                    catch { plaintext = stored; }
                }
                else
                {
                    plaintext = stored;
                }

                secret.UpdateValue(encryptionService.Encrypt(plaintext));
                fixedCount++;
                logger.LogInformation("Secret {Id} ({Name}) re-encrypted ({Layers} layer(s) removed).", secret.Id, secret.Name, layers);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to verify or encrypt secret {Id}.", secret.Id);
            }
        }

        fixedCount += await ResyncLocalMinioCredentialsAsync(context, encryptionService, configuration, logger);

        if (fixedCount > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Successfully fixed and/or encrypted {FixedCount} secrets in the database.", fixedCount);
        }
        else
        {
            logger.LogInformation("All secrets in the database are secure and correctly encrypted.");
        }
    }

    // The built-in local MinIO storage always uses the installation credentials from the environment. Re-sync them so
    // a secret corrupted by an earlier startup (multi-decrypt bug) or a credential rotation in .env heals on restart.
    private static async Task<int> ResyncLocalMinioCredentialsAsync(ApplicationDbContext context, IEncryptionService encryptionService,
        Microsoft.Extensions.Configuration.IConfiguration configuration, ILogger logger)
    {
        var accessKey = configuration["LOCAL_MINIO_ACCESS_KEY"];
        var secretKey = configuration["LOCAL_MINIO_SECRET_KEY"];
        if (string.IsNullOrEmpty(accessKey) || string.IsNullOrEmpty(secretKey)) return 0;
        var endpoint = configuration["LOCAL_MINIO_ENDPOINT"] ?? configuration["LOCAL_MINIO_INTERNAL_ENDPOINT"] ?? "http://minio:9000";
        var bucket = configuration["LOCAL_MINIO_BUCKET"] ?? "pitr-local";
        var storages = await context.StorageConfigs.Include(s => s.AccessKeySecret).Include(s => s.SecretKeySecret)
            .Where(s => s.Provider == StorageProvider.Minio && s.Endpoint == endpoint && s.Bucket == bucket).ToListAsync();
        var count = 0;
        foreach (var storage in storages)
        {
            foreach (var (secret, expected) in new[] { (storage.AccessKeySecret, accessKey), (storage.SecretKeySecret, secretKey) })
            {
                if (secret is null) continue;
                string? current;
                try { current = encryptionService.Decrypt(secret.EncryptedValue); }
                catch { current = null; }
                if (current == expected) continue;
                secret.UpdateValue(encryptionService.Encrypt(expected));
                count++;
                logger.LogWarning("Local MinIO storage {StorageId}: credential {Name} re-synchronized from the installation environment.", storage.Id, secret.Name);
            }
        }
        return count;
    }

    private static bool IsProbablyLegacyEncrypted(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 24 || value.Contains(':')) return false;

        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length > 16;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryStrictDecrypt(string cipherText, IEncryptionService encryptionService)
    {
        if (string.IsNullOrEmpty(cipherText)) return false;

        if (cipherText.StartsWith("v1:gcm:"))
        {
            return true;
        }

        try
        {
            var decrypted = encryptionService.Decrypt(cipherText);
            return !string.IsNullOrEmpty(decrypted) && decrypted != cipherText;
        }
        catch
        {
            return false;
        }
    }
}
