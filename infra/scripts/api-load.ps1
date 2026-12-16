param(
    [Parameter(Mandatory = $true)][string]$ApiUrl,
    [Parameter(Mandatory = $true)][string]$Token,
    [Parameter(Mandatory = $true)][string]$DatabaseId,
    [ValidateRange(1, 200)][int]$Concurrency = 20,
    [ValidateRange(10, 100000)][int]$Requests = 1000,
    [int]$P95LimitMs = 1000
)

$ErrorActionPreference = "Stop"
$uri = "$($ApiUrl.TrimEnd('/'))/api/v1/databases/$DatabaseId/pitr"
$headers = @{ Authorization = "Bearer $Token" }
$durations = [System.Collections.Concurrent.ConcurrentBag[double]]::new()
$failures = [System.Collections.Concurrent.ConcurrentBag[string]]::new()

# $Token must be an API key accepted by the API as a Bearer token (Settings > API tokens).
Invoke-WebRequest -UseBasicParsing -Uri $uri -Headers $headers | Out-Null

1..$Requests | ForEach-Object -Parallel {
    $targetUri = $using:uri
    $requestHeaders = $using:headers
    $failureBag = $using:failures
    $durationBag = $using:durations
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    try { Invoke-WebRequest -UseBasicParsing -Uri $targetUri -Headers $requestHeaders | Out-Null }
    catch { $failureBag.Add($_.Exception.Message) }
    finally { $watch.Stop(); $durationBag.Add($watch.Elapsed.TotalMilliseconds) }
} -ThrottleLimit $Concurrency

$ordered = @($durations | Sort-Object)
$p95 = $ordered[[Math]::Min($ordered.Count - 1, [Math]::Floor($ordered.Count * 0.95))]
Write-Output "Requests=$Requests Failures=$($failures.Count) P95=$([Math]::Round($p95, 2))ms"
if ($failures.Count -gt 0) { throw "A carga produziu $($failures.Count) falhas." }
if ($p95 -gt $P95LimitMs) { throw "P95 acima do limite de ${P95LimitMs}ms." }
