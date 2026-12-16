using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Common;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateDelayedStandbyCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    int ApplyDelaySeconds,
    string? Name = null
) : IRequest<CreateDelayedStandbyResultDto>;

public record CreateDelayedStandbyResultDto(Guid RestoreJobId, string Message);

public class CreateDelayedStandbyCommandHandler : IRequestHandler<CreateDelayedStandbyCommand, CreateDelayedStandbyResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    private readonly IBackgroundJobService _backgroundJobService;

    public CreateDelayedStandbyCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEngineAdapterRegistry engineAdapterRegistry,
        IBackgroundJobService backgroundJobService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
        _backgroundJobService = backgroundJobService;
    }

    public async Task<CreateDelayedStandbyResultDto> Handle(CreateDelayedStandbyCommand request, CancellationToken cancellationToken)
    {
        DelayedStandbyLimits.EnsureAllowed(request.ApplyDelaySeconds);

        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.StandbyManage,
            cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }


        if (database.Engine != DatabaseEngine.Postgresql)
        {
            throw new BusinessException(LocalizedText.Select("O banco espelho com atraso está disponível apenas para PostgreSQL.", "The delayed mirror database is available only for PostgreSQL."), "delayed_standby.engine_unsupported");
        }

        if (database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone))
        {
            throw new BusinessException(LocalizedText.Select("O banco espelho exige um PostgreSQL gerenciado em Docker.", "The mirror database requires a Docker-managed PostgreSQL."), "delayed_standby.provider_unsupported");
        }

        if (database.IsDelayedStandby)
        {
            throw new BusinessException(LocalizedText.Select("Este banco já é um espelho com atraso. Crie o espelho a partir do banco principal.", "This database is already a delayed mirror. Create the mirror from the primary database."), "delayed_standby.source_is_standby");
        }

        var existingStandby = await _context.DatabaseInstances
            .AsNoTracking()
            .AnyAsync(d =>
                d.CompanyId == request.CompanyId &&
                d.ClonedFromId == database.Id &&
                d.BranchRole == DatabaseBranchRole.DelayedStandby &&
                d.IsActive,
                cancellationToken);

        if (existingStandby)
        {
            throw new BusinessException(
                LocalizedText.Select("Já existe um banco espelho com atraso para esta origem. Use o espelho atual ou remova-o antes de criar outro.", "A delayed mirror already exists for this source. Use the current mirror or remove it before creating another."),
                "delayed_standby.already_exists");
        }

        var pendingStandby = await _context.RestoreJobs
            .AsNoTracking()
            .AnyAsync(j =>
                j.CompanyId == request.CompanyId &&
                j.SourceDatabaseId == database.Id &&
                (j.Status == JobStatus.Pending || j.Status == JobStatus.Running) &&
                j.SourceDataDirectory != null &&
                j.SourceDataDirectory.Contains("KeepStandby"),
                cancellationToken);

        if (pendingStandby)
        {
            throw new BusinessException(
                LocalizedText.Select("Já existe um job criando o banco espelho desta origem. Acompanhe o job em andamento.", "A job is already creating the mirror for this source. Follow the running job."),
                "delayed_standby.job_in_progress");
        }

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        if (!capabilities.SupportsPitr && !capabilities.SupportsCloneRestore)
        {
            throw new BusinessException(LocalizedText.Select("Este banco não possui backup/PITR suficientes para manter um espelho com atraso.", "This database does not have enough backup/PITR to maintain a delayed mirror."), "delayed_standby.capability_missing");
        }

        var targetName = string.IsNullOrWhiteSpace(request.Name)
            ? $"{database.Name}-espelho"
            : request.Name.Trim();

        var nameTaken = await _context.DatabaseInstances
            .AsNoTracking()
            .AnyAsync(d => d.CompanyId == request.CompanyId && d.Name == targetName, cancellationToken);
        if (nameTaken)
        {
            throw new BusinessException(LocalizedText.Select($"Já existe um banco chamado '{targetName}'. Escolha outro nome para o espelho.", $"A database named '{targetName}' already exists. Choose another name for the mirror."), "delayed_standby.name_taken");
        }

        var prerequisitePlan = await RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            _context,
            database,
            request.CompanyId,
            request.UserId,
            "latest",
            seedInitialBackupWhenMissing: false,
            cancellationToken);

        var restoreJob = new RestoreJob
        {
            CompanyId = request.CompanyId,
            SourceDatabaseId = database.Id,
            SourceBackupId = prerequisitePlan.SourceBackupId,
            RestorePoint = DateTime.UtcNow,
            Status = JobStatus.Pending,
            IsValidation = false,
            IsClone = true,
            TargetName = targetName,
            TargetDataDirectory = CreateRestoreJobCommandHandler.LatestBackupTargetMarker,
            SourceDataDirectory = JsonSerializer.Serialize(new BranchRestoreOptions(
                database.DatabaseName,
                null,
                null,
                "backup",
                null,
                KeepStandby: true,
                ApplyDelaySeconds: request.ApplyDelaySeconds)),
            UserId = request.UserId,
            RequestedBy = request.UserId.ToString()
        };

        _context.RestoreJobs.Add(restoreJob);
        await _context.SaveChangesAsync(cancellationToken);
        _backgroundJobService.EnqueueRestoreJob(restoreJob.Id.ToString());

        return new CreateDelayedStandbyResultDto(
            restoreJob.Id,
            DunckOps.Application.Common.Helpers.LocalizedText.Select($"Criando banco espelho com atraso de {DelayedStandbyLimits.ToDisplay(request.ApplyDelaySeconds)}. Acompanhe o job para conectar quando estiver pronto.", $"Creating a database mirror with a delay of {DelayedStandbyLimits.ToDisplay(request.ApplyDelaySeconds)}. Follow the job and connect when it is ready."));
    }
}
