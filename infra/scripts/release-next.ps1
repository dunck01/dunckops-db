param (
    [ValidateSet("patch", "minor", "major")]
    [string]$Bump = "patch",

    [switch]$DryRun,

    # Skip the CI gate: used by the Release workflow, whose CI job already passed on this commit.
    [switch]$SkipLocalCi,

    [string]$DistributionRepoPath = "",

    [switch]$MultiEngineOperations,

    # Shown in the panel update banner; default = feat/fix commit subjects since the previous tag.
    [string]$ReleaseNotes = ""
)

$ErrorActionPreference = "Stop"

function Get-LatestSemverTag {
    git fetch --tags --quiet

    $tags = git tag --list "v[0-9]*.[0-9]*.[0-9]*"
    $versions = foreach ($tag in $tags) {
        if ($tag -match "^v(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)$") {
            [pscustomobject]@{
                Tag = $tag
                Major = [int]$Matches.major
                Minor = [int]$Matches.minor
                Patch = [int]$Matches.patch
            }
        }
    }

    $latest = $versions | Sort-Object Major, Minor, Patch -Descending | Select-Object -First 1
    if ($null -eq $latest) {
        return [pscustomobject]@{ Tag = "v0.0.0"; Major = 0; Minor = 0; Patch = 0 }
    }

    return $latest
}

function Get-NextVersion($latest, [string]$bump) {
    $major = $latest.Major
    $minor = $latest.Minor
    $patch = $latest.Patch

    switch ($bump) {
        "major" {
            $major += 1
            $minor = 0
            $patch = 0
        }
        "minor" {
            $minor += 1
            $patch = 0
        }
        default {
            $patch += 1
        }
    }

    return "$major.$minor.$patch"
}

$latest = Get-LatestSemverTag

# The open-source repository started without the old tags: never publish a version lower than
# the one already live on the distribution site (installations only move forward).
$distributionRoot = if ([string]::IsNullOrWhiteSpace($DistributionRepoPath)) { Join-Path (Split-Path (Get-Location).Path -Parent) "dunck01.github.io" } else { $DistributionRepoPath }
$publishedVersionFile = Join-Path $distributionRoot "version.json"
if (Test-Path -LiteralPath $publishedVersionFile -PathType Leaf) {
    $published = (Get-Content -Raw -LiteralPath $publishedVersionFile | ConvertFrom-Json).version
    if ($published -match "^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)$") {
        $publishedTuple = [pscustomobject]@{ Tag = "v$published"; Major = [int]$Matches.major; Minor = [int]$Matches.minor; Patch = [int]$Matches.patch }
        if ([version]"$($publishedTuple.Major).$($publishedTuple.Minor).$($publishedTuple.Patch)" -gt [version]"$($latest.Major).$($latest.Minor).$($latest.Patch)") {
            $latest = $publishedTuple
        }
    }
}
$nextVersion = Get-NextVersion $latest $Bump

Write-Host "Ultima tag: $($latest.Tag)" -ForegroundColor Cyan
Write-Host "Proxima versao: v$nextVersion ($Bump)" -ForegroundColor Cyan

$publishArgs = @{
    Version = $nextVersion
}

if (-not [string]::IsNullOrWhiteSpace($DistributionRepoPath)) {
    $publishArgs["DistributionRepoPath"] = $DistributionRepoPath
}

if ($MultiEngineOperations) {
    $publishArgs["MultiEngineOperations"] = $true
}

if ($DryRun) {
    $publishArgs["DryRun"] = $true
}

if ($ReleaseNotes) {
    $publishArgs["ReleaseNotes"] = $ReleaseNotes
}

# Local CI gate (replaces GitHub CI): lint, tests, builds and secrets check.
# Docker images are skipped here because publish-local builds them anyway.
if ($SkipLocalCi) {
    Write-Warning "CI local ignorado (-SkipLocalCi)."
} else {
    Write-Host "Executando CI local antes do release..." -ForegroundColor Cyan
    & "$PSScriptRoot/validate-local.ps1" -SkipDockerBuild
    Write-Host "CI local aprovado." -ForegroundColor Green
}

& "$PSScriptRoot/publish-local.ps1" @publishArgs

