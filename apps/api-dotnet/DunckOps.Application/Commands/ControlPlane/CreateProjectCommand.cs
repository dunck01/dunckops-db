using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateProjectCommand(Guid CompanyId, Guid UserId, string Name, string Slug) : IRequest<Guid>;

public class CreateProjectCommandHandler : IRequestHandler<CreateProjectCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IConfiguration _configuration;
    private readonly IEncryptionService _encryptionService;

    public CreateProjectCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IConfiguration configuration,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _configuration = configuration;
        _encryptionService = encryptionService;
    }

    public async Task<Guid> Handle(CreateProjectCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var project = new Project
        {
            CompanyId = request.CompanyId,
            Name = request.Name,
            Slug = request.Slug
        };

        _context.Projects.Add(project);

        if (StorageFallbackHelper.IsLocalEnvironmentEnabled(_configuration))
        {
            var storage = StorageFallbackHelper.GetLocalMinioFallback(
                request.CompanyId,
                project.Id,
                project.Name,
                _configuration,
                _encryptionService);

            _context.Secrets.Add(storage.AccessKeySecret);
            _context.Secrets.Add(storage.SecretKeySecret);
            _context.StorageConfigs.Add(storage);
        }

        var auditLog = new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            ProjectId = project.Id,
            Action = "project_created",
            EntityType = "Project",
            EntityId = project.Id,
            Metadata = $"{{\"name\":\"{project.Name}\",\"slug\":\"{project.Slug}\"}}"
        };

        _context.AuditLogs.Add(auditLog);

        await _context.SaveChangesAsync(cancellationToken);

        return project.Id;
    }
}
