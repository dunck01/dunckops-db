param (
    [Parameter(Mandatory = $true)]
    [string]$Owner,
    [Parameter(Mandatory = $true)]
    [string[]]$ImageReferences
)

$ErrorActionPreference = "Stop"
if ($Owner -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]*$') { throw "Invalid GHCR owner." }
$failed = @()
foreach ($reference in $ImageReferences) {
    if ($reference -notmatch '^(?<image>[a-z0-9][a-z0-9._-]*):(?<tag>[a-zA-Z0-9_][a-zA-Z0-9_.-]*)$') {
        throw "Invalid GHCR image reference or owner."
    }
    $image = $Matches.image
    $tag = $Matches.tag
    $repository = "$($Owner.ToLowerInvariant())/$image"
    try {
        # No Docker credential store, GitHub token or authenticated session:
        # validate the exact access available to a fresh public installation.
        $scope = [Uri]::EscapeDataString("repository:${repository}:pull")
        $token = Invoke-RestMethod -Uri "https://ghcr.io/token?service=ghcr.io&scope=$scope" -TimeoutSec 30
        if ([string]::IsNullOrWhiteSpace($token.token)) { throw "Missing anonymous registry token." }
        $headers = @{
            Authorization = "Bearer $($token.token)"
            Accept = "application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json"
        }
        $null = Invoke-WebRequest -UseBasicParsing -Uri "https://ghcr.io/v2/$repository/manifests/$tag" -Headers $headers -TimeoutSec 30
        Write-Host "  -> Anonymous manifest OK: ghcr.io/${repository}:$tag" -ForegroundColor Green
    }
    catch {
        # Do not print exception/request objects that can retain bearer headers.
        $failed += "ghcr.io/${repository}:$tag"
        Write-Host "  -> Anonymous manifest unavailable: ghcr.io/${repository}:$tag" -ForegroundColor Red
    }
    finally {
        $token = $null
        $headers = $null
    }
}
if ($failed.Count -gt 0) {
    throw "Public release blocked: anonymous GHCR access failed for $($failed -join ', '). Check package visibility, tag and registry availability. Authenticated push is not proof of public access."
}
