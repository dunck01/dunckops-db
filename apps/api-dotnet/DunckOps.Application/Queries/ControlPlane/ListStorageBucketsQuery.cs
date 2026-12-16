using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListStorageBucketsQuery(
    Guid CompanyId,
    Guid UserId,
    Guid StorageConfigId
) : IRequest<ListStorageBucketsResultDto>;

public record ListStorageBucketsResultDto(List<BucketDto> Buckets);

public record BucketDto(
    string Name,
    bool HasDatabaseLinked,
    string? LinkedDatabaseName
);

public class ListStorageBucketsQueryHandler : IRequestHandler<ListStorageBucketsQuery, ListStorageBucketsResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IStorageService _storageService;

    public ListStorageBucketsQueryHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IStorageService storageService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _storageService = storageService;
    }

    public async Task<ListStorageBucketsResultDto> Handle(ListStorageBucketsQuery request, CancellationToken cancellationToken)
    {
        // 1. Validar permissões do usuário
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        // 2. Carregar a configuração do storage com os secrets associados
        var storage = await _context.StorageConfigs
            .Include(sc => sc.AccessKeySecret)
            .Include(sc => sc.SecretKeySecret)
            .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

        if (storage == null)
        {
            throw new NotFoundException("Configuração de storage não encontrada.", "storage_config.not_found");
        }

        // 3. Obter a lista de buckets via serviço de storage
        List<string> s3Buckets;
        try
        {
            s3Buckets = await _storageService.ListBucketsAsync(storage, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new BusinessException($"Erro ao listar buckets no provedor de storage: {ex.Message}");
        }

        // 4. Buscar bancos de dados existentes no mesmo projeto para cruzar a informação de vínculo
        var projectDatabases = await _context.DatabaseInstances
            .AsNoTracking()
            .Include(db => db.StorageConfig)
            .Where(db => db.ProjectId == storage.ProjectId && !db.IsTemporary)
            .ToListAsync(cancellationToken);

        // 5. Mapear os buckets cruzando se já possuem banco vinculado no projeto
        var bucketsResult = s3Buckets.Select(bucketName =>
        {
            var linkedDb = projectDatabases.FirstOrDefault(db =>
                db.StorageConfig != null &&
                string.Equals(db.StorageConfig.Bucket, bucketName, StringComparison.OrdinalIgnoreCase));

            return new BucketDto(
                bucketName,
                linkedDb != null,
                linkedDb?.Name
            );
        }).OrderBy(b => b.Name).ToList();

        return new ListStorageBucketsResultDto(bucketsResult);
    }
}
