using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record VerifyAuditLogsCommand(
    Guid CompanyId,
    Guid UserId,
    Guid? ProjectId = null
) : IRequest<VerifyAuditLogsResultDto>;

public record VerifyAuditLogsResultDto(
    bool Success,
    int TotalVerified,
    string Message,
    Guid? CorruptedLogId = null,
    string? Reason = null
);

public class VerifyAuditLogsCommandHandler : IRequestHandler<VerifyAuditLogsCommand, VerifyAuditLogsResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public VerifyAuditLogsCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<VerifyAuditLogsResultDto> Handle(VerifyAuditLogsCommand request, CancellationToken cancellationToken)
    {
        // Assert view permission (only authorized members can verify/audit logs)
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.AuditView, cancellationToken);
        if (accessibleDatabaseIds != null)
        {
            return new VerifyAuditLogsResultDto(false, 0, DunckOps.Application.Common.Helpers.LocalizedText.Select("A validação da cadeia completa exige acesso de auditoria da empresa inteira.", "Full chain validation requires company-wide audit access."), null, "unauthorized");
        }

        // Buscar logs ordenados do mais antigo para o mais novo
        var query = _context.AuditLogs
            .AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId);

        if (request.ProjectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == request.ProjectId.Value);
        }

        var logs = await query
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);

        // Filtrar logs assinados (retrocompatibilidade: ignora logs antigos sem hash)
        var signedLogs = logs.Where(l => !string.IsNullOrEmpty(l.Hash)).ToList();

        if (!signedLogs.Any())
        {
            return new VerifyAuditLogsResultDto(
                Success: true,
                TotalVerified: 0,
                Message: DunckOps.Application.Common.Helpers.LocalizedText.Select("Nenhum log com assinatura digital encontrado. A cadeia de custódia iniciará com a próxima alteração.", "No digitally signed logs found. The chain of custody starts with the next change.")
            );
        }

        for (int i = 0; i < signedLogs.Count; i++)
        {
            var log = signedLogs[i];

            // 1. Validar se o PreviousHash é o esperado da sequência
            // Se for o primeiro log com hash da empresa, aceitamos qualquer PreviousHash dele (será a raiz/gênesis da cadeia daquela empresa)
            if (i > 0)
            {
                var previousLog = signedLogs[i - 1];
                if (log.PreviousHash != previousLog.Hash)
                {
                    return new VerifyAuditLogsResultDto(
                        Success: false,
                        TotalVerified: i,
                        Message: DunckOps.Application.Common.Helpers.LocalizedText.Select("Quebra de sequência criptográfica detectada na cadeia de logs.", "Cryptographic sequence break detected in the log chain."),
                        CorruptedLogId: log.Id,
                        Reason: DunckOps.Application.Common.Helpers.LocalizedText.Select($"O log com ID '{log.Id}' aponta para o PreviousHash '{log.PreviousHash}', mas o log anterior registrado tem o hash '{previousLog.Hash}'. Indica deleção ou reordenação de logs.", $"Log '{log.Id}' points to PreviousHash '{log.PreviousHash}', but the preceding log has hash '{previousLog.Hash}'. This indicates deleted or reordered logs.")
                    );
                }
            }

            // 2. Validar se o conteúdo do log foi modificado recalculando o Hash SHA-256
            var recalculatedHash = ComputeHashForAuditLog(log);
            if (log.Hash != recalculatedHash)
            {
                return new VerifyAuditLogsResultDto(
                    Success: false,
                    TotalVerified: i,
                    Message: DunckOps.Application.Common.Helpers.LocalizedText.Select("Adulteração de conteúdo detectada na cadeia de logs.", "Content tampering detected in the log chain."),
                    CorruptedLogId: log.Id,
                    Reason: DunckOps.Application.Common.Helpers.LocalizedText.Select($"O conteúdo do log com ID '{log.Id}' foi modificado. O hash registrado é '{log.Hash}', mas o hash calculado a partir do conteúdo atual é '{recalculatedHash}'.", $"Content of log '{log.Id}' was modified. Recorded hash is '{log.Hash}', but the current content produces hash '{recalculatedHash}'.")
                );
            }
        }

        return new VerifyAuditLogsResultDto(
            Success: true,
            TotalVerified: signedLogs.Count,
            Message: DunckOps.Application.Common.Helpers.LocalizedText.Select($"Verificação concluída com sucesso. Todos os {signedLogs.Count} logs assinados estão íntegros e a cadeia de custódia está intacta.", $"Verification successful. All {signedLogs.Count} signed logs and the chain of custody are intact.")
        );
    }

    private static string ComputeHashForAuditLog(AuditLog log)
    {
        var payload = $"{log.PreviousHash}|{log.Id}|{log.CompanyId}|{log.UserId}|{log.Action}|{log.EntityType}|{log.EntityId}|{log.Metadata}|{log.CreatedAt.Ticks}";
        
        using var sha256 = SHA256.Create();
        var bytes = Encoding.UTF8.GetBytes(payload);
        var hashBytes = sha256.ComputeHash(bytes);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
