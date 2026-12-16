param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [string]$OutputDirectory = "release-artifacts",
    [string]$Registry = "ghcr.io",
    [string]$Owner = "dunck01",
    [switch]$MultiEngineOperations,
    [switch]$DryRun,
    # Quantos bundles offline manter em $OutputDirectory (o recem-criado conta). 0 desativa a limpeza.
    [ValidateRange(0, 1000)]
    [int]$KeepLatest = 3
)

$ErrorActionPreference = "Stop"

function Get-Sha256File([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        return [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

$root = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$output = Join-Path $root $OutputDirectory
$bundleName = "dunckops-offline-v$Version"
$staging = Join-Path $output $bundleName
$archive = Join-Path $output "$bundleName.tar.xz"

$images = @(
    "$Registry/$Owner/dunckops-api`:$Version",
    "$Registry/$Owner/dunckops-worker`:$Version",
    "$Registry/$Owner/dunckops-web`:$Version",
    "$Registry/$Owner/dunckops-docker-agent`:$Version",
    "$Registry/$Owner/dunckops-backup-runtime`:$Version",
    "postgres:17-alpine",
    "cgr.dev/chainguard/minio@sha256:4692462f35d97d7e82c30371d82f057703c5d9489bcae726010594c812f2d285",
    "cgr.dev/chainguard/minio-client@sha256:a552f9a01603b3db647712ae056e8bb4c04800365707f5bd4abffa05c9e4198e"
)

if ($MultiEngineOperations) {
    $images += @(
        "$Registry/$Owner/dunckops-engine-artifacts-runtime`:$Version",
        "$Registry/$Owner/dunckops-mysql-operations-runtime`:$Version",
        "$Registry/$Owner/dunckops-mariadb-operations-runtime`:$Version",
        "$Registry/$Owner/dunckops-mongo-operations-runtime`:$Version",
        "$Registry/$Owner/dunckops-cassandra-operations-runtime`:$Version",
        "$Registry/$Owner/dunckops-mysql-snapshot-runtime`:$Version",
        "$Registry/$Owner/dunckops-mariadb-snapshot-runtime`:$Version",
        "$Registry/$Owner/dunckops-engine-copy-runtime:mysql-8.0-$Version",
        "$Registry/$Owner/dunckops-engine-copy-runtime:mysql-8.4-$Version",
        "$Registry/$Owner/dunckops-engine-copy-runtime:mariadb-10.11-$Version",
        "$Registry/$Owner/dunckops-engine-copy-runtime:mariadb-11.4-$Version",
        "mysql:8.0", "mysql:8.4", "mariadb:10.11", "mariadb:11.4",
        "mongo:7.0", "mongo:8.0", "mongo:8.2", "mysql:8.4.11", "mariadb:11.4.13"
    )
}
if ($DryRun) {
    $images
    return
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $staging
Remove-Item -Force -ErrorAction SilentlyContinue $archive
New-Item -ItemType Directory -Path $staging | Out-Null

$availableImages = [System.Collections.Generic.List[string]]::new()
$offlineEnv = [System.Collections.Generic.List[string]]::new()

# Podman rejects short names (e.g. postgres:17-alpine) without a TTY. Fully qualified
# docker.io names work on Docker and Podman, and Docker load normalizes them back.
function Get-QualifiedImageName([string]$Name) {
    $first = $Name.Split('/')[0]
    if ($Name.Contains('/') -and ($first.Contains('.') -or $first.Contains(':') -or $first -eq 'localhost')) { return $Name }
    if ($Name.Contains('/')) { return "docker.io/$Name" }
    return "docker.io/library/$Name"
}

foreach ($rawImage in $images) {
    $image = Get-QualifiedImageName $rawImage
    $hasImage = $false
    try {
        $existing = (docker images -q $image 2>$null)
        if (-not [string]::IsNullOrWhiteSpace($existing)) {
            $hasImage = $true
        }
    } catch {
        $hasImage = $false
    }

    if (-not $hasImage) {
        Write-Host "Baixando imagem necessaria: $image..." -ForegroundColor Cyan
        try {
            docker pull $image 2>$null
            if ($LASTEXITCODE -eq 0) {
                $hasImage = $true
            }
        } catch {
            $hasImage = $false
        }
    }

    if (-not $hasImage) {
        throw "Imagem necessaria para o bundle offline nao encontrada: $image"
    }
    # Digest-pinned refs (repo@sha256:...) lose their name in docker-archive on Podman and
    # cannot be recreated by `docker load` on classic Docker. Ship them under a stable local
    # tag; the offline installer points Compose at it (DUNCKOPS_<NAME>_IMAGE).
    if ($image -match '^(?<repo>[^@]+)@sha256:(?<digest>[0-9a-f]{64})$') {
        $name = ($Matches.repo -split '/')[-1]
        $offlineTag = "localhost/dunckops-offline/$name`:$($Matches.digest.Substring(0, 12))"
        docker tag $image $offlineTag
        if ($LASTEXITCODE -ne 0) { throw "Falha ao criar tag offline para $image" }
        $envName = "DUNCKOPS_$($name.ToUpperInvariant().Replace('-', '_'))_IMAGE"
        $offlineEnv.Add("$envName=$offlineTag")
        $image = $offlineTag
    }

    $availableImages.Add($image)
}

Copy-Item (Join-Path $root "docker-compose.prod.yml") $staging
Copy-Item (Join-Path $root "docker-compose.docker-ops.prod.yml") $staging
Copy-Item (Join-Path $root ".env.production.example") (Join-Path $staging "env.production.example")
Copy-Item (Join-Path $root "infra/scripts/install-offline.sh") $staging
Copy-Item (Join-Path $root "infra/scripts/install-ports.sh") $staging
Copy-Item (Join-Path $root "infra/offline/README.md") $staging
New-Item -ItemType Directory -Force -Path (Join-Path $staging "docs") | Out-Null
Copy-Item (Join-Path $root "Docs/physical-snapshots.md") (Join-Path $staging "docs/physical-snapshots.md")
foreach ($doc in @("engine-operations.md", "mysql-operations.md", "mongo-operations.md", "runtime-distribution.md", "deployment-coordination.md")) {
    Copy-Item (Join-Path $root "Docs/$doc") (Join-Path $staging "docs/$doc")
}
New-Item -ItemType Directory -Force -Path (Join-Path $staging "infra/docker/postgres") | Out-Null
Copy-Item (Join-Path $root "infra/docker/postgres/Dockerfile") (Join-Path $staging "infra/docker/postgres/Dockerfile")
Copy-Item (Join-Path $root "infra/docker/postgres/wal-push-wrapper.sh") (Join-Path $staging "infra/docker/postgres/wal-push-wrapper.sh")
Set-Content -NoNewline -Encoding ascii (Join-Path $staging "version.txt") $Version

# Podman needs -m to store several images in one docker-archive; Docker does it by default.
$isPodman = ((docker version 2>$null) -join "`n") -match 'Podman'
$saveArgs = @('save', '--output', (Join-Path $staging "images.tar"))
if ($isPodman) { $saveArgs += @('--format', 'docker-archive', '-m') }
docker @saveArgs @availableImages
if ($LASTEXITCODE -ne 0) { throw "Falha ao exportar imagens Docker." }

Set-Content -Encoding ascii (Join-Path $staging "offline-images.env") ($offlineEnv -join "`n")
# Image IDs differ between Docker/Podman/containerd stores; images.tar integrity is covered
# by SHA256SUMS, so the installer only checks that every expected reference was loaded.
Set-Content -Encoding ascii (Join-Path $staging "offline-images.list") ($availableImages -join "`n")
$hashLines = foreach ($file in @("images.tar", "offline-images.env", "offline-images.list")) {
    "$(Get-Sha256File (Join-Path $staging $file))  $file"
}
Set-Content -Encoding ascii (Join-Path $staging "SHA256SUMS") ($hashLines -join "`n")

Push-Location $output
try {
    # xz (multithreaded) keeps the bundle small; `tar -xf` auto-detects it on the target.
    $env:XZ_OPT = '-6 -T0'
    tar -cJf "$bundleName.tar.xz" $bundleName
    if ($LASTEXITCODE -ne 0) { throw "Falha ao compactar o bundle offline." }
}
finally {
    Pop-Location
    Remove-Item -Recurse -Force $staging
}

$archiveHash = Get-Sha256File $archive
Set-Content -NoNewline -Encoding ascii "$archive.sha256" "$archiveHash  $bundleName.tar.xz"
Write-Host "Bundle offline criado: $archive"

# Cada bundle tem alguns GB e todos podem ser recriados a partir da tag da versao;
# mantem so os $KeepLatest mais recentes (por numero de versao, .tar.xz e .tar.gz legados) para nao encher o disco.
if ($KeepLatest -gt 0) {
    $old = Get-ChildItem -Path $output -File -Filter "dunckops-offline-v*.tar.*" |
        Where-Object { $_.Name -match '^dunckops-offline-v(\d+\.\d+\.\d+)\.tar\.(gz|xz)$' } |
        Sort-Object { [version]($_.Name -replace '^dunckops-offline-v(\d+\.\d+\.\d+)\.tar\.(gz|xz)$', '$1') } -Descending |
        Where-Object { $_.FullName -ne $archive } |
        Select-Object -Skip ([Math]::Max($KeepLatest - 1, 0))
    foreach ($file in $old) {
        Remove-Item -Force -LiteralPath $file.FullName, "$($file.FullName).sha256" -ErrorAction SilentlyContinue
        Write-Host "Bundle antigo removido: $($file.Name)"
    }
}
