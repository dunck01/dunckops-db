using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Common.Behaviors;

public class AuditBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<AuditBehavior<TRequest, TResponse>> _logger;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public AuditBehavior(
        ILogger<AuditBehavior<TRequest, TResponse>> logger,
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _logger = logger;
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not Interfaces.IAuditableCommand auditable)
        {
            return await next();
        }

        TResponse response;
        try
        {
            response = await next();
        }
        catch (Exception ex)
        {
            await WriteAuditLogAsync(auditable, request, "failed", ex.GetType().Name, null, cancellationToken);
            throw;
        }

        await WriteAuditLogAsync(
            auditable,
            request,
            "succeeded",
            null,
            auditable.AuditResultMetadata(response),
            cancellationToken);
        return response;
    }

    private async Task WriteAuditLogAsync(
        Interfaces.IAuditableCommand auditable,
        TRequest request,
        string outcome,
        string? errorType,
        object? resultMetadata,
        CancellationToken cancellationToken)
    {
        try
        {
            var auditLog = new AuditLog
            {
                Action = auditable.ActionName,
                EntityType = auditable.EntityType,
                EntityId = auditable.EntityId,
                UserId = _currentUserService.UserId,
                CompanyId = _currentUserService.CompanyId,
                IpAddress = auditable.IpAddress,
                UserAgent = auditable.UserAgent,
                Metadata = JsonSerializer.Serialize(new
                {
                    outcome,
                    errorType,
                    request = auditable.AuditMetadata ?? request,
                    result = resultMetadata
                })
            };

            _context.AuditLogs.Add(auditLog);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao gravar AuditLog para o comando {CommandName}", typeof(TRequest).Name);
        }
    }
}
