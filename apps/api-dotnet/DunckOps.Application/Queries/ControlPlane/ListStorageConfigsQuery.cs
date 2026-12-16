using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListStorageConfigsQuery(Guid CompanyId) : IRequest<ListStorageConfigsResultDto>;

public record ListStorageConfigsResultDto(List<StorageConfigDto> StorageConfigs);

public record StorageConfigDto(
    Guid Id,
    Guid CompanyId,
    Guid ProjectId,
    string Name,
    string Provider,
    string Endpoint,
    string Bucket,
    string? Region,
    string? Prefix,
    string AccessKeyId,
    string SecretAccessKey,
    string Status,
    DateTime? LastTestedAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    Guid? ReplicationStorageConfigId,
    string? HostKeyFingerprint = null
);

public class ListStorageConfigsQueryHandler : IRequestHandler<ListStorageConfigsQuery, ListStorageConfigsResultDto>
{
    private readonly IApplicationDbContext _context;

    public ListStorageConfigsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ListStorageConfigsResultDto> Handle(ListStorageConfigsQuery request, CancellationToken cancellationToken)
    {
        var configs = await _context.StorageConfigs
            .AsNoTracking()
            .Include(sc => sc.AccessKeySecret)
            .Include(sc => sc.SecretKeySecret)
            .Where(sc => sc.CompanyId == request.CompanyId)
            .OrderByDescending(sc => sc.CreatedAt)
            .ToListAsync(cancellationToken);

        var dtos = configs.Select(sc => new StorageConfigDto(
            sc.Id,
            sc.CompanyId,
            sc.ProjectId,
            sc.Name,
            sc.Provider.ToString().ToLower(),
            sc.Endpoint,
            sc.Bucket,
            sc.Region,
            sc.Prefix,
            MaskSecret(sc.AccessKeySecret?.EncryptedValue),
            MaskSecret(sc.SecretKeySecret?.EncryptedValue),
            sc.Status.ToString().ToLower(),
            sc.LastTestedAt,
            sc.CreatedAt,
            sc.UpdatedAt,
            sc.ReplicationStorageConfigId,
            sc.HostKeyFingerprint
        )).ToList();

        return new ListStorageConfigsResultDto(dtos);
    }

    private static string MaskSecret(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "••••••••";
        if (value.Length <= 4) return "••••••••";
        return value[..2] + "••••••••" + value[^2..];
    }
}
