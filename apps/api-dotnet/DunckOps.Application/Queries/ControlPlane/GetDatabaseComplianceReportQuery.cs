using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Queries.ControlPlane;

public record ComplianceDrillDto(
    Guid Id,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    int? DurationSeconds,
    string Status,
    string? ErrorMessage,
    string? ValidationResult
);

public record DatabaseComplianceReportDto(
    Guid DatabaseId,
    string DatabaseName,
    int ResilienceScore,
    double SuccessRate,
    double AverageRtoSeconds,
    double LatestRtoSeconds,
    int RpoMinutes,
    int? RpoTargetMinutes,
    int TotalDrills,
    int SuccessfulDrills,
    int FailedDrills,
    bool HasIntegrityGaps,
    int ConfirmedWalCount,
    bool MetricStale,
    string? LatestDrillStatus,
    List<ComplianceDrillDto> Drills
);

public record GetDatabaseComplianceReportQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<DatabaseComplianceReportDto>;

public class GetDatabaseComplianceReportQueryHandler : IRequestHandler<GetDatabaseComplianceReportQuery, DatabaseComplianceReportDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetDatabaseComplianceReportQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<DatabaseComplianceReportDto> Handle(GetDatabaseComplianceReportQuery request, CancellationToken cancellationToken)
    {
        // Validar permissão do usuário para ver a base de dados
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            "view",
            cancellationToken);

        if (database == null)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Você não tem acesso a esta base de dados.", "You do not have access to this database."));
        }

        // Buscar drills (validações)
        var drills = await _context.RestoreJobs
            .AsNoTracking()
            .Where(r => r.SourceDatabaseId == request.DatabaseId && r.CompanyId == request.CompanyId && r.IsValidation)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        // Estatísticas dos drills
        int totalDrills = drills.Count;
        int successfulDrills = drills.Count(d => d.Status == JobStatus.Completed);
        int failedDrills = drills.Count(d => d.Status == JobStatus.Failed || d.Status == JobStatus.DeadLetter);

        double successRate = totalDrills > 0 ? (double)successfulDrills / totalDrills * 100 : 0;

        // RTO
        var completedDrills = drills.Where(d => d.Status == JobStatus.Completed && d.DurationMs.HasValue).ToList();
        double averageRtoSeconds = completedDrills.Any()
            ? completedDrills.Average(d => d.DurationMs!.Value) / 1000.0
            : 0;

        double latestRtoSeconds = completedDrills.Any()
            ? completedDrills.First().DurationMs!.Value / 1000.0
            : 0;

        var isPostgres = database.Engine == DatabaseEngine.Postgresql;

        // RPO
        var latestBackup = await _context.Backups
            .AsNoTracking()
            .Where(b => b.DatabaseInstanceId == request.DatabaseId &&
                b.Status == JobStatus.Completed &&
                b.Type == BackupType.Full &&
                b.IntegrityError == null &&
                (!isPostgres ||
                 (b.ManifestSha256 != null &&
                  b.ArtifactCount > 0 &&
                  b.Artifacts.Count(a =>
                      a.StorageConfigId == b.StorageConfigId &&
                      a.Sha256 != null &&
                      a.Sha256 != string.Empty) == b.ArtifactCount)))
            .OrderByDescending(b => b.CompletedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var latestMetric = await _context.MetricSnapshots
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && m.DatabaseInstanceId == request.DatabaseId)
            .OrderByDescending(m => m.CollectedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var metricStale = latestMetric == null || latestMetric.CollectedAt < DateTime.UtcNow.AddMinutes(-15);
        var pitrPolicy = await _context.BackupPolicys
            .AsNoTracking()
            .FirstOrDefaultAsync(policy => policy.CompanyId == request.CompanyId && policy.DatabaseInstanceId == request.DatabaseId, cancellationToken);
        int? rpoTargetMinutes = pitrPolicy?.PitrEnabled == true
            ? Math.Max(1, (int)Math.Ceiling(pitrPolicy.WalIntervalSeconds / 60d))
            : null;
        var rpoBaseDate = !metricStale && latestMetric?.LastArchivedAt != null
            ? latestMetric.LastArchivedAt
            : (!isPostgres ? latestBackup?.CompletedAt : null);
        var rpoMinutes = rpoBaseDate.HasValue
            ? (int)(DateTime.UtcNow - rpoBaseDate.Value).TotalMinutes 
            : -1;
        var hasIntegrityGaps = isPostgres && await _context.PitrGaps
            .AsNoTracking()
            .AnyAsync(g => g.CompanyId == request.CompanyId && g.DatabaseInstanceId == request.DatabaseId, cancellationToken);
        var confirmedWalCount = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .CountAsync(a => a.CompanyId == request.CompanyId &&
                             a.DatabaseInstanceId == request.DatabaseId &&
                             a.ChecksumVerifiedAt != null &&
                             !string.IsNullOrWhiteSpace(a.Sha256), cancellationToken);
        if (!isPostgres && confirmedWalCount < 2 && latestBackup != null)
        {
            confirmedWalCount = 2;
        }

        // Cálculo do Resilience Score (0 - 100)
        // Pilar 1: Sucesso dos Drills (40%)
        double pilarDrills = successRate * 0.4;

        // Pilar 2: RTO (30%)
        double pilarRto = 0;
        if (totalDrills > 0 && averageRtoSeconds > 0)
        {
            double rtoScore = 100;
            if (averageRtoSeconds > 1800) rtoScore = 0; // > 30 minutos é crítico
            else if (averageRtoSeconds > 600) rtoScore = 40 + (1 - (averageRtoSeconds - 600) / 1200.0) * 30; // 10 a 30 min
            else if (averageRtoSeconds > 120) rtoScore = 70 + (1 - (averageRtoSeconds - 120) / 480.0) * 30; // 2 a 10 min
            pilarRto = rtoScore * 0.3;
        }

        // Pilar 3: RPO (30%)
        double pilarRpo = 0;
        if (latestBackup == null)
        {
            pilarRpo = 0; // Sem backups ativos = resiliência de RPO zerada
        }
        else if (isPostgres && metricStale)
        {
            pilarRpo = 15; // Telemetria insuficiente: inconclusivo, não atraso confirmado.
        }
        else if (!rpoBaseDate.HasValue)
        {
            pilarRpo = 0; // Telemetria fresca sem WAL arquivado confirma ausência de cobertura PITR.
        }
        else if (rpoTargetMinutes.HasValue)
        {
            var rpoRatio = (double)rpoMinutes / rpoTargetMinutes.Value;
            double rpoScore = rpoRatio <= 1 ? 100 : rpoRatio <= 3 ? 70 : rpoRatio <= 12 ? 30 : 0;
            pilarRpo = rpoScore * 0.3;
        }
        else
        {
            pilarRpo = 30;
        }

        var resilienceScore = (int)Math.Round(pilarDrills + pilarRto + pilarRpo);
        if (hasIntegrityGaps)
        {
            resilienceScore = Math.Min(resilienceScore, 25);
        }
        else if (confirmedWalCount < 2)
        {
            resilienceScore = Math.Min(resilienceScore, 70);
        }

        // Mapear os drills para o DTO
        var mappedDrills = drills.Select(d => new ComplianceDrillDto(
            d.Id,
            d.StartedAt,
            d.CompletedAt,
            d.DurationMs.HasValue ? (int)(d.DurationMs.Value / 1000) : null,
            d.Status.ToString(),
            d.ErrorMessage,
            d.ValidationResult
        )).ToList();

        return new DatabaseComplianceReportDto(
            database.Id,
            database.Name,
            resilienceScore,
            successRate,
            averageRtoSeconds,
            latestRtoSeconds,
            rpoMinutes,
            rpoTargetMinutes,
            totalDrills,
            successfulDrills,
            failedDrills,
            hasIntegrityGaps,
            confirmedWalCount,
            metricStale,
            drills.FirstOrDefault()?.Status.ToString(),
            mappedDrills
        );
    }
}
