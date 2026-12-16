using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Utils;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Queries.ControlPlane;

public record UpdateStatusDto(bool UpdateAvailable, string CurrentVersion, string LatestVersion, string? ReleaseNotes,
    SystemUpdateOperationDto? Operation, bool OperationStatusAvailable);

public record GetUpdateStatusQuery(Guid CompanyId, Guid UserId) : IRequest<UpdateStatusDto>;

public class GetUpdateStatusQueryHandler : IRequestHandler<GetUpdateStatusQuery, UpdateStatusDto>
{
    private readonly IAuthorizationService _authorizationService;
    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ILogger<GetUpdateStatusQueryHandler> _logger;
    private readonly IDockerAgentRunner _agent;

    public GetUpdateStatusQueryHandler(IAuthorizationService authorizationService, ILogger<GetUpdateStatusQueryHandler> logger, IDockerAgentRunner agent)
    {
        _authorizationService = authorizationService;
        _logger = logger;
        _agent = agent;
    }

    public async Task<UpdateStatusDto> Handle(GetUpdateStatusQuery request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para verificar atualizações.", "You do not have permission to check for updates."));
        }

        var currentVersion = AppVersionResolver.GetCurrentVersion();
        var latestVersion = currentVersion;
        var releaseNotes = (string?)null;
        var updateAvailable = false;

        try
        {
            using var response = await _httpClient.GetAsync("https://get.dunckops.com/version.json", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var data = await response.Content.ReadFromJsonAsync<VersionInfo>(cancellationToken: cancellationToken);
                if (data != null && System.Text.RegularExpressions.Regex.IsMatch(data.Version ?? "", @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
                {
                    latestVersion = data.Version!;
                    releaseNotes = data.ReleaseNotes;
                    
                    var comparableCurrentVersion = NormalizeVersion(currentVersion);
                    var comparableLatestVersion = NormalizeVersion(latestVersion);

                    if (Version.TryParse(comparableCurrentVersion, out var current) && Version.TryParse(comparableLatestVersion, out var latest))
                    {
                        updateAvailable = latest > current;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check for updates");
        }

        SystemUpdateOperationDto? operation = null;
        var operationStatusAvailable = true;
        try
        {
            operation = await _agent.GetSystemUpdateOperationAsync(cancellationToken);
            if (operation != null)
            {
                var comparableCurrent = NormalizeVersion(currentVersion);
                var comparableTarget = NormalizeVersion(operation.TargetVersion);

                if (Version.TryParse(comparableCurrent, out var curr) &&
                    Version.TryParse(comparableTarget, out var target) &&
                    curr >= target)
                {
                    operation = null;
                }
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { operationStatusAvailable = false; }
        return new UpdateStatusDto(updateAvailable, currentVersion, latestVersion, releaseNotes, operation, operationStatusAvailable);
    }

    private static string NormalizeVersion(string version)
    {
        var normalized = version.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
        {
            normalized = normalized[1..];
        }

        var metadataIndex = normalized.IndexOf('+');
        return metadataIndex >= 0 ? normalized[..metadataIndex] : normalized;
    }

    private class VersionInfo
    {
        public string? Version { get; set; }
        public string? ReleaseNotes { get; set; }
    }
}
