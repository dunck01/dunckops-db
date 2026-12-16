using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record TestStorageConfigCommand(Guid CompanyId, Guid UserId, Guid StorageConfigId) : IRequest<TestStorageConfigResult>;

public record TestStorageConfigResult(string Status, string? Message);

public class TestStorageConfigCommandHandler : IRequestHandler<TestStorageConfigCommand, TestStorageConfigResult>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IStorageService _storageService;

    public TestStorageConfigCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IStorageService storageService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _storageService = storageService;
    }

    public async Task<TestStorageConfigResult> Handle(TestStorageConfigCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var config = await _context.StorageConfigs
            .Include(sc => sc.AccessKeySecret)
            .Include(sc => sc.SecretKeySecret)
            .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

        if (config == null)
        {
            throw new NotFoundException("Storage config not found");
        }

        try
        {
            var buckets = await _storageService.ListBucketsAsync(config, cancellationToken);
            if (!buckets.Contains(config.Bucket, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(LocalizedText.Select($"O bucket configurado '{config.Bucket}' não está acessível com estas credenciais.", $"The configured bucket '{config.Bucket}' is not accessible with these credentials."));
            }

            config.Status = HealthStatus.Healthy;
            config.LastTestedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);

            return new TestStorageConfigResult("healthy", DunckOps.Application.Common.Helpers.LocalizedText.Select("Bucket acessível com as credenciais configuradas.", "Bucket accessible with the configured credentials."));
        }
        catch (Exception ex)
        {
            config.Status = HealthStatus.Unreachable;
            config.LastTestedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);

            return new TestStorageConfigResult("unhealthy", ex.Message);
        }
    }
}
