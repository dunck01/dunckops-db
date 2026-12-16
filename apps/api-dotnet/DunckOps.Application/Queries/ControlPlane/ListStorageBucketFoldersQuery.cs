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

public record ListStorageBucketFoldersQuery(
    Guid CompanyId,
    Guid UserId,
    Guid StorageConfigId,
    string BucketName
) : IRequest<ListStorageBucketFoldersResultDto>;

public record ListStorageBucketFoldersResultDto(List<string> Folders);

public class ListStorageBucketFoldersQueryHandler : IRequestHandler<ListStorageBucketFoldersQuery, ListStorageBucketFoldersResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IStorageService _storageService;

    public ListStorageBucketFoldersQueryHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IStorageService storageService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _storageService = storageService;
    }

    public async Task<ListStorageBucketFoldersResultDto> Handle(ListStorageBucketFoldersQuery request, CancellationToken cancellationToken)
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

        // 3. Obter a lista de pastas do bucket
        List<string> folders;
        try
        {
            folders = await _storageService.ListBucketFoldersAsync(storage, request.BucketName, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new BusinessException($"Erro ao listar pastas do bucket no provedor de storage: {ex.Message}");
        }

        return new ListStorageBucketFoldersResultDto(folders.OrderBy(f => f).ToList());
    }
}
