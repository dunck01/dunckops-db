param(
    [Parameter(Mandatory = $true)][string]$ApiUrl,
    [Parameter(Mandatory = $true)][string]$Token,
    [Parameter(Mandatory = $true)][string]$DatabaseId,
    [int]$TimeoutMinutes = 30
)

$ErrorActionPreference = "Stop"
$headers = @{ Authorization = "Bearer $Token" }
$api = $ApiUrl.TrimEnd('/')
$session = $null

function Invoke-ApiGet([string]$Uri) {
    if ($script:session) {
        return Invoke-RestMethod -Uri $Uri -WebSession $script:session
    }
    return Invoke-RestMethod -Uri $Uri -Headers $script:headers
}

function Invoke-ApiPost([string]$Uri, [string]$Body) {
    if ($script:session) {
        return Invoke-RestMethod -Method Post -Uri $Uri -WebSession $script:session `
            -Headers $script:headers -ContentType 'application/json' -Body $Body
    }
    return Invoke-RestMethod -Method Post -Uri $Uri -Headers $script:headers `
        -ContentType 'application/json' -Body $Body
}

# $Token must be an API key accepted by the API as a Bearer token (Settings > API tokens).
$pitr = Invoke-ApiGet "$api/api/v1/databases/$DatabaseId/pitr"
if ($pitr.healthState -notin @('Healthy', 'Degraded')) {
    throw "PITR nao possui evidencia suficiente para o drill: $($pitr.healthState)"
}

$created = Invoke-ApiPost "$api/api/v1/databases/$DatabaseId/validate-restore" '{"restorePoint":"latest"}'
$jobId = $created.restoreJob.id
if (-not $jobId) { throw "A API nao retornou o ID do restore drill." }

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
do {
    Start-Sleep -Seconds 5
    $response = Invoke-ApiGet "$api/api/v1/restore-jobs/$jobId"
    $job = $response.restoreJob
    Write-Output "Restore drill ${jobId}: $($job.status)"
    $normalizedStatus = "$($job.status)".ToLowerInvariant()
    if ($normalizedStatus -in @('completed', 'failed', 'deadletter')) { break }
} while ((Get-Date) -lt $deadline)

if ($normalizedStatus -ne 'completed') {
    throw "Restore drill nao concluiu com sucesso: $($job.status) $($job.errorMessage)"
}
$after = Invoke-ApiGet "$api/api/v1/databases/$DatabaseId/pitr"
if (-not $after.lastValidatedAt) { throw "Status PITR nao refletiu a validacao concluida." }
Write-Output "Recovery E2E passed. RTO: $($after.lastValidationRtoSeconds)s"
