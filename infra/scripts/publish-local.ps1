# infra/scripts/publish-local.ps1
# Compila e publica uma versão: imagens no GHCR, assets em dunck01.github.io, tag e GitHub Release.
# Normalmente roda no GitHub Actions (.github/workflows/release.yml); localmente via `pnpm release:next`.

param (
    [string]$Version = "",

    [string]$DistributionRepoPath = "",

    [switch]$CredentialCheckOnly,

    [switch]$MultiEngineOperations,

    [string]$ReleaseNotes = "",

    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

function Import-EnvFile {
    param([string]$Path)
    if (Test-Path $Path) {
        Get-Content $Path | ForEach-Object {
            $line = $_.Trim()
            if (-not [string]::IsNullOrWhiteSpace($line) -and -not $line.StartsWith("#")) {
                $idx = $line.IndexOf("=")
                if ($idx -gt 0) {
                    $key = $line.Substring(0, $idx).Trim()
                    $val = $line.Substring($idx + 1).Trim().Trim('"').Trim("'")
                    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($key))) {
                        [Environment]::SetEnvironmentVariable($key, $val, "Process")
                    }
                }
            }
        }
    }
}

Import-EnvFile (Join-Path $PSScriptRoot "../../.env")

function Get-SpkiSha256FromPemFile([string]$Path) {
    if (-not (Test-Path $Path)) { return $null }
    $pemLines = Get-Content $Path | Where-Object { $_ -notmatch '^\s*-----(BEGIN|END)' -and -not [string]::IsNullOrWhiteSpace($_) }
    $base64 = ($pemLines -join "").Trim()
    $bytes = [System.Convert]::FromBase64String($base64)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-GitHubToken {
    $token = $env:GH_TOKEN
    if ([string]::IsNullOrWhiteSpace($token)) {
        $token = $env:GITHUB_TOKEN
    }

    if ([string]::IsNullOrWhiteSpace($token)) {
        $token = [Environment]::GetEnvironmentVariable("GH_TOKEN", "User")
    }

    if ([string]::IsNullOrWhiteSpace($token)) {
        $token = Get-GitHubTokenFromGitCredential
    }

    if ([string]::IsNullOrWhiteSpace($token)) {
        try { $token = (gh auth token 2>$null).Trim() } catch { }
    }

    if ([string]::IsNullOrWhiteSpace($token)) {
        Write-Error "Nao foi possivel obter o token do ambiente nem do credential helper do Git. Defina GH_TOKEN ou GITHUB_TOKEN no terminal antes de rodar o release. Exemplo: `$env:GH_TOKEN='seu_token'"
    }

    return $token.Trim()
}

function Get-GitHubTokenFromGitCredential {
    $origin = (git remote get-url origin).Trim()

    if (-not ($origin -match '^https://github\.com/[^/]+/[^/]+(?:\.git)?$')) {
        return $null
    }

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = 'git'
    $startInfo.Arguments = 'credential fill'
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) { return $null }
        $process.StandardInput.WriteLine('protocol=https')
        $process.StandardInput.WriteLine('host=github.com')
        $process.StandardInput.WriteLine('')
        $process.StandardInput.Close()
        $response = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { return $null }
    }
    finally {
        $process.Dispose()
    }

    if ([string]::IsNullOrWhiteSpace($response)) {
        return $null
    }

    $passwordLine = ($response -split '[\r\n]+' | Where-Object { $_ -like 'password=*' } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($passwordLine)) {
        return $null
    }

    return $passwordLine.Substring('password='.Length)
}

function Get-GitHubRepoSlug($Path) {
    $origin = (git -C $Path remote get-url origin).Trim()

    if ($origin -match "github\.com[:/](?<slug>[^\s]+?)(?:\.git)?$") {
        return $Matches.slug
    }

    Write-Error "Nao foi possivel identificar owner/repo do remote origin: $origin"
}

function New-GitHubRelease {
    param(
        [string]$Repository,
        [string]$Tag,
        [string]$Version,
        [string]$Token,
        [string]$Registry,
        [string]$Owner
    )

    $bodyTemplate = @'
## DunckOps Platform {0}

### Quick Install (One-Liner)

```bash
curl -fsSL https://get.dunckops.com/install.sh | sudo env DUNCKOPS_VERSION={3} bash
```

The installer generates a first-owner setup token in `/opt/dunckops/.env`; open `/setup` to create the company and the Owner.

Runtime updates download immutable public assets from `https://get.dunckops.com/releases/v{3}/`, preserving repository-relative paths. GitHub credentials are not required on installations.

### Offline Installation

Download `dunckops-offline-v{3}.tar.xz` and its `.sha256` from the assets below, check the hash (`sha256sum -c dunckops-offline-v{3}.tar.xz.sha256`), copy both to removable media and follow `infra/offline/README.md`.

### Manual Installation

Copy `.env.production.example`, set `DUNCKOPS_VERSION={3}` to this published release (never `latest`), adjust values, and start with:

```bash
docker compose -f docker-compose.prod.yml -f docker-compose.docker-ops.prod.yml up -d
```

### Docker Images

- {1}/{2}/dunckops-api:{3}
- {1}/{2}/dunckops-worker:{3}
- {1}/{2}/dunckops-web:{3}
- {1}/{2}/dunckops-docker-agent:{3}
- {1}/{2}/dunckops-backup-runtime:{3}
- {1}/{2}/dunckops-engine-artifacts-runtime:{3} (MULTI opt-in)
- {1}/{2}/dunckops-engine-copy-runtime:mysql-8.0-{3} (MULTI opt-in)
- {1}/{2}/dunckops-engine-copy-runtime:mysql-8.4-{3} (MULTI opt-in)
- {1}/{2}/dunckops-engine-copy-runtime:mariadb-10.11-{3} (MULTI opt-in)
- {1}/{2}/dunckops-engine-copy-runtime:mariadb-11.4-{3} (MULTI opt-in)
'@
    $body = $bodyTemplate -f $Tag, $Registry, $Owner, $Version

    $payload = @{
        tag_name = $Tag
        name = "DunckOps Platform $Tag"
        body = $body
        draft = $false
        prerelease = $false
        generate_release_notes = $false
    } | ConvertTo-Json -Depth 5

    $headers = @{
        Authorization = "Bearer $Token"
        Accept = "application/vnd.github+json"
        "X-GitHub-Api-Version" = "2022-11-28"
    }

    return Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$Repository/releases" -Headers $headers -ContentType "application/json" -Body $payload
}

function Add-GitHubReleaseAsset {
    param([string]$Repository, $Release, [string]$Token, [string]$File)

    $item = Get-Item -LiteralPath $File
    if ($item.Length -ge 2GB) { throw "$($item.Name) excede o limite de 2 GiB por asset de GitHub Release." }
    $headers = @{
        Authorization = "Bearer $Token"
        Accept = "application/vnd.github+json"
        "X-GitHub-Api-Version" = "2022-11-28"
    }
    $uri = "https://uploads.github.com/repos/$Repository/releases/$($Release.id)/assets?name=$([uri]::EscapeDataString($item.Name))"
    Invoke-RestMethod -Method Post -Uri $uri -Headers $headers -ContentType "application/octet-stream" -InFile $item.FullName -TimeoutSec 3600 | Out-Null
}

function Assert-GitRepo($Path, $Name) {
    if (-not (Test-Path (Join-Path $Path ".git"))) {
        Write-Error "$Name nao parece ser um repositorio Git: $Path"
    }
}

function Assert-CleanGitWorktree($Path, $Name) {
    $status = git -C $Path status --porcelain
    if (-not [string]::IsNullOrWhiteSpace($status)) {
        Write-Error "$Name possui alteracoes pendentes. Commit/stash antes de publicar a release."
    }
}

function Publish-VersionedUpdateAssets($SourceRoot, $Destination) {
    if ((Test-Path -LiteralPath $Destination) -and @(Get-ChildItem -LiteralPath $Destination -Force).Count -gt 0) {
        throw "Versioned update assets already exist: $Destination. Publish a new version instead."
    }
    $assets = @(
        "docker-compose.prod.yml",
        "docker-compose.docker-ops.prod.yml",
        "infra/scripts/update.sh",
        "infra/scripts/rollback.sh",
        "infra/scripts/backup-before-update.sh",
        "infra/scripts/install-ports.sh"
    )
    foreach ($asset in $assets) {
        if (-not (Test-Path -LiteralPath (Join-Path $SourceRoot $asset) -PathType Leaf)) {
            throw "Required update asset missing: $asset"
        }
    }
    foreach ($asset in $assets) {
        $output = Join-Path $Destination $asset
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $output) | Out-Null
        Copy-Item -LiteralPath (Join-Path $SourceRoot $asset) -Destination $output
    }
}

function Commit-And-Push($Path, $Branch, $Message, $Paths) {
    git -C $Path add -- $Paths

    $staged = git -C $Path diff --cached --name-only
    if ([string]::IsNullOrWhiteSpace($staged)) {
        Write-Host "  -> Sem alteracoes para commitar em $Path" -ForegroundColor Yellow
        return
    }

    git -C $Path commit -m $Message
    git -C $Path push origin $Branch
}

if ($CredentialCheckOnly) {
    $credential = Get-GitHubToken
    if ([string]::IsNullOrWhiteSpace($credential)) { throw 'Credential check failed.' }
    Write-Host 'GitHub credential available.' -ForegroundColor Green
    return
}

# 1. Obter e validar a versão
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Read-Host "Digite a nova versão (ex: 0.1.11)"
}

if (-not ($Version -match "^\d+\.\d+\.\d+$")) {
    Write-Error "A versão deve estar no formato X.Y.Z (ex: 0.1.11)"
}

if (-not [string]::IsNullOrWhiteSpace((git tag --list "v$Version"))) {
    Write-Error "A tag v$Version ja existe. Gere uma nova versao."
}

# Guard: remote Docker Agent releases are signed with a key kept outside the repo. The matching public
# key (infra/offline/agent-release-public.pem) is the trust anchor built into AgentReleaseApproval.cs.
# Source: AGENT_RELEASE_SIGNING_KEY_B64 in the gitignored .env, else the key file.
$AgentReleaseSigningKeyFile = if ($env:AGENT_RELEASE_SIGNING_KEY_FILE) { $env:AGENT_RELEASE_SIGNING_KEY_FILE } else { Join-Path $HOME ".config/dunckops/agent-release-signing-key.pem" }
# Key id of the built-in trust anchor (set by rotate-agent-release-key.sh).
$approvalSource = Get-Content -Raw (Join-Path $PSScriptRoot "../../apps/api-dotnet/DunckOps.Infrastructure/Services/AgentReleaseApproval.cs")
if ($approvalSource -notmatch '\["(?<id>[A-Za-z0-9_-]{1,64})"\] = "-----BEGIN PUBLIC KEY-----') { throw "Trust anchor do agente nao encontrado em AgentReleaseApproval.cs." }
$AgentReleaseKeyId = $Matches.id
if (-not [string]::IsNullOrWhiteSpace($env:AGENT_RELEASE_SIGNING_KEY_B64)) {
    $AgentReleaseSigningKeyPem = [Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($env:AGENT_RELEASE_SIGNING_KEY_B64.Trim()))
}
elseif (Test-Path -LiteralPath $AgentReleaseSigningKeyFile -PathType Leaf) {
    $AgentReleaseSigningKeyPem = [IO.File]::ReadAllText($AgentReleaseSigningKeyFile)
}
else {
    throw "Chave de assinatura do agente remoto ausente: defina AGENT_RELEASE_SIGNING_KEY_B64 no .env ou crie $AgentReleaseSigningKeyFile (nunca no Git)."
}
$signingRsa = [System.Security.Cryptography.RSA]::Create()
try {
    $signingRsa.ImportFromPem($AgentReleaseSigningKeyPem)
    $signingSpki = [System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::HashData($signingRsa.ExportSubjectPublicKeyInfo())).Replace("-", "").ToLowerInvariant()
}
finally {
    $signingRsa.Dispose()
}
if ($signingSpki -ne (Get-SpkiSha256FromPemFile (Join-Path $PSScriptRoot "../offline/agent-release-public.pem"))) {
    throw "A chave de assinatura do agente remoto nao corresponde a infra/offline/agent-release-public.pem."
}

if ($DryRun) {
    Write-Host "Dry-run ativo. Nenhuma imagem, commit, tag ou release sera criada." -ForegroundColor Yellow
    exit 0
}

$Registry = "ghcr.io"
# Forks publish under their own GHCR owner: set REGISTRY_OWNER (and their own agent signing key).
$Owner = if ($env:REGISTRY_OWNER) { $env:REGISTRY_OWNER.Trim().ToLowerInvariant() } else { "dunck01" }
if ($Owner -notmatch '^[a-z0-9][a-z0-9-]{0,38}$') { throw "REGISTRY_OWNER invalido: $Owner" }
$Images = @("api", "worker", "web", "docker-agent", "control-db", "backup-runtime", "engine-artifacts-runtime", "mysql-snapshot-runtime", "mariadb-snapshot-runtime", "mysql-operations-runtime", "mariadb-operations-runtime", "mongo-operations-runtime", "cassandra-operations-runtime")
$CopyVariants = @(
    @{ variant = "mysql-8.0"; engineImage = "docker.io/library/mysql:8.0.46" },
    @{ variant = "mysql-8.4"; engineImage = "docker.io/library/mysql:8.4.11" },
    @{ variant = "mariadb-10.11"; engineImage = "docker.io/library/mariadb:10.11.19" },
    @{ variant = "mariadb-11.4"; engineImage = "docker.io/library/mariadb:11.4.13" }
)
$RootPath = (Get-Location).Path
$GitHubToken = Get-GitHubToken
$Repository = Get-GitHubRepoSlug $RootPath

if ([string]::IsNullOrWhiteSpace($DistributionRepoPath)) {
    $DistributionRepoPath = Join-Path (Get-Item $RootPath).Parent.FullName "dunck01.github.io"
}

Assert-GitRepo $RootPath "dunckops-db"
Assert-GitRepo $DistributionRepoPath "dunck01.github.io"
Assert-CleanGitWorktree $DistributionRepoPath "dunck01.github.io"
$VersionedAssetsPath = "releases/v$Version"
$VersionedAssetsDestination = Join-Path $DistributionRepoPath $VersionedAssetsPath
if ((Test-Path -LiteralPath $VersionedAssetsDestination) -and @(Get-ChildItem -LiteralPath $VersionedAssetsDestination -Force).Count -gt 0) {
    throw "Versioned update assets already exist: $VersionedAssetsPath. Publish a new version instead."
}

Write-Host "`n==============================================" -ForegroundColor Cyan
Write-Host " Iniciando Publicação Local da Versão v$Version" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan

# 2. Verificar autenticação prévia
Write-Host "`n[1/5] Assumindo que o login no ghcr.io já foi feito manualmente com o PAT Classic..." -ForegroundColor Yellow


# 3. Compilar as imagens Docker localmente
Write-Host "`n[2/5] Compilando imagens Docker localmente..." -ForegroundColor Yellow
$Matrix = @(
    @{ name = "api"; dockerfile = "Dockerfile.dotnet-api"; context = "." },
    @{ name = "worker"; dockerfile = "Dockerfile.dotnet-worker"; context = "." },
    @{ name = "web"; dockerfile = "Dockerfile.web"; context = "." },
    @{ name = "docker-agent"; dockerfile = "apps/docker-agent/Dockerfile"; context = "apps/docker-agent" },
    @{ name = "control-db"; dockerfile = "infra/docker/control-db/Dockerfile"; context = "infra/docker/control-db" },
    @{ name = "backup-runtime"; dockerfile = "Dockerfile.backup-runtime"; context = "." },
    @{ name = "engine-artifacts-runtime"; dockerfile = "Dockerfile.engine-artifacts-runtime"; context = "." },
    @{ name = "mysql-snapshot-runtime"; dockerfile = "Dockerfile.mysql-snapshot-runtime"; context = "." },
    @{ name = "mariadb-snapshot-runtime"; dockerfile = "Dockerfile.mariadb-snapshot-runtime"; context = "." },
    @{ name = "mysql-operations-runtime"; dockerfile = "Dockerfile.mysql-operations-runtime"; context = "." },
    @{ name = "mariadb-operations-runtime"; dockerfile = "Dockerfile.mariadb-operations-runtime"; context = "." },
    @{ name = "mongo-operations-runtime"; dockerfile = "Dockerfile.mongo-operations-runtime"; context = "." },
    @{ name = "cassandra-operations-runtime"; dockerfile = "Dockerfile.cassandra-operations-runtime"; context = "." }
)

foreach ($item in $Matrix) {
    $imageName = "$Registry/$Owner/dunckops-$($item.name)"
    Write-Host "`n  -> Construindo dunckops-$($item.name)..." -ForegroundColor Cyan
    $buildArgs = @()
    if ($item.name -in @("api", "worker", "web", "docker-agent")) {
        $buildArgs = @("--build-arg", "APP_VERSION=$Version")
    }
    if ($item.name -in @("web", "docker-agent")) {
        $buildArgs += "--no-cache"
    }
    if ($item.name -eq "control-db") {
        # Always start from the current postgres:17-alpine so security fixes reach new installations.
        $buildArgs += @("--pull", "--label", "org.opencontainers.image.version=$Version")
    }
    if ($item.name -eq "docker-agent") {
        $buildArgs += @("--build-arg", "REGISTRY_OWNER=$Owner")
    }
    docker build @buildArgs -f $($item.dockerfile) -t "$imageName`:latest" -t "$imageName`:$Version" $($item.context)
    if ($LASTEXITCODE -ne 0) { throw "Falha ao construir a imagem $imageName" }
}

# Empacota as imagens locais antes do push para disponibilizar instalacao sem rede.
foreach ($item in $CopyVariants) {
    $image = "$Registry/$Owner/dunckops-engine-copy-runtime`:$($item.variant)-$Version"
    $latest = "$Registry/$Owner/dunckops-engine-copy-runtime`:$($item.variant)-latest"
    docker build --build-arg "ENGINE_IMAGE=$($item.engineImage)" --label "org.opencontainers.image.version=$Version" --label "io.dunckops.engine-image=$($item.engineImage)" -f Dockerfile.engine-copy-runtime -t $image -t $latest .
    if ($LASTEXITCODE -ne 0) { throw "Falha ao construir runtime de copia $image" }
}
& "$PSScriptRoot/build-offline-bundle.ps1" -Version $Version -MultiEngineOperations:$MultiEngineOperations
if ($LASTEXITCODE -ne 0) { throw "Falha ao criar o bundle offline." }
$OfflineBundle = Join-Path $RootPath "release-artifacts/dunckops-offline-v$Version.tar.xz"
$sha = [System.Security.Cryptography.SHA256]::Create()
$stream = [System.IO.File]::OpenRead($OfflineBundle)
try {
    $OfflineBundleHash = [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant()
}
finally {
    $stream.Dispose()
    $sha.Dispose()
}

# 4. Enviar as imagens Docker ao GHCR
Write-Host "`n[3/5] Enviando imagens Docker ao Container Registry..." -ForegroundColor Yellow
foreach ($image in $Images) {
    $imageName = "$Registry/$Owner/dunckops-$image"
    Write-Host "  -> Enviando $imageName..." -ForegroundColor Cyan
    docker push "$imageName`:latest"
    if ($LASTEXITCODE -ne 0) { throw "Falha ao enviar $imageName`:latest ao GHCR. Publicacao interrompida." }
    docker push "$imageName`:$Version"
    if ($LASTEXITCODE -ne 0) { throw "Falha ao enviar $imageName`:$Version ao GHCR. Publicacao interrompida." }
}

# 5. Atualizar o repositório dunck01.github.io localmente
foreach ($item in $CopyVariants) {
    $image = "$Registry/$Owner/dunckops-engine-copy-runtime`:$($item.variant)-$Version"
    $latest = "$Registry/$Owner/dunckops-engine-copy-runtime`:$($item.variant)-latest"
    docker push $image
    if ($LASTEXITCODE -ne 0) { throw "Falha ao enviar runtime de copia $image. Publicacao interrompida." }
    docker push $latest
    if ($LASTEXITCODE -ne 0) { throw "Falha ao enviar runtime de copia $latest. Publicacao interrompida." }
}
Write-Host "`nValidando acesso publico anonimo as imagens versionadas..." -ForegroundColor Yellow
$PublicImageReferences = @($Images | ForEach-Object { "dunckops-$($_):$Version" })
$PublicImageReferences += @($CopyVariants | ForEach-Object { "dunckops-engine-copy-runtime:$($_.variant)-$Version" })
& "$PSScriptRoot/check-public-images.ps1" -Owner $Owner -ImageReferences $PublicImageReferences

Write-Host "`n[4/5] Sincronizando arquivos no repositório dunck01.github.io..." -ForegroundColor Yellow
$DistRepoPath = $DistributionRepoPath

if (-not (Test-Path $DistRepoPath)) {
    Write-Error "Não foi encontrar a pasta do repositório de distribuição em: $DistRepoPath"
}

# Atualizar version.json
Publish-VersionedUpdateAssets $RootPath $VersionedAssetsDestination
# shortcut: updaters <= 0.1.181 still download these SQL Server files from the target release; drop once no install runs them.
[IO.File]::WriteAllText((Join-Path $VersionedAssetsDestination "docker-compose.sqlserver-tls.yml"), "services: {}`n")
[IO.File]::WriteAllText((Join-Path $VersionedAssetsDestination "infra/scripts/sqlserver-profile.sh"), "#!/usr/bin/env bash`nconfigure_sqlserver_profile() { return 0; }`n")

# Signed approval of this release's Docker Agent image for remote servers over SSH. The digest is read
# anonymously from GHCR, exactly as a remote server will pull it (offline re-saved images differ).
$agentRepository = "$Owner/dunckops-docker-agent"
$agentScope = [Uri]::EscapeDataString("repository:${agentRepository}:pull")
$agentToken = (Invoke-RestMethod -Uri "https://ghcr.io/token?service=ghcr.io&scope=$agentScope" -TimeoutSec 30).token
try {
    $agentHeaders = @{ Authorization = "Bearer $agentToken"; Accept = "application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json" }
    $agentManifest = Invoke-WebRequest -UseBasicParsing -Method Head -Uri "https://ghcr.io/v2/$agentRepository/manifests/$Version" -Headers $agentHeaders -TimeoutSec 30
    $agentDigest = @($agentManifest.Headers["Docker-Content-Digest"])[0]
}
finally {
    $agentToken = $null
    $agentHeaders = $null
}
if ($agentDigest -notmatch '^sha256:[0-9a-f]{64}$') { throw "Digest publico invalido para ghcr.io/${agentRepository}:$Version." }
$issuedAt = [DateTime]::UtcNow
$agentReleaseManifest = [ordered]@{
    schema = 1
    image = "ghcr.io/$agentRepository@$agentDigest"
    version = $Version
    architecture = "amd64"
    protocolVersion = 1
    issuedAtUtc = $issuedAt.ToString("yyyy-MM-ddTHH:mm:ssZ")
    expiresAtUtc = $issuedAt.AddDays(90).ToString("yyyy-MM-ddTHH:mm:ssZ")
} | ConvertTo-Json -Compress
$agentManifestPath = Join-Path ([IO.Path]::GetTempPath()) "dunckops-agent-release-$Version.json"
[IO.File]::WriteAllText($agentManifestPath, $agentReleaseManifest)
$agentEnvelopePath = Join-Path $VersionedAssetsDestination "agent-release-envelope.json"
$agentKeyTempPath = Join-Path ([IO.Path]::GetTempPath()) "dunckops-agent-signing-$([Guid]::NewGuid().ToString('N')).pem"
try {
    [IO.File]::WriteAllText($agentKeyTempPath, $AgentReleaseSigningKeyPem)
    if ($env:OS -ne 'Windows_NT') { chmod 600 $agentKeyTempPath }
    $env:AGENT_RELEASE_SIGNING_KEY_FILE = $agentKeyTempPath
    node (Join-Path $PSScriptRoot "sign-agent-release.mjs") $agentManifestPath $agentEnvelopePath $AgentReleaseKeyId
    if ($LASTEXITCODE -ne 0) { throw "Falha ao assinar a aprovacao do agente remoto." }
}
finally {
    Remove-Item -Force -ErrorAction SilentlyContinue $agentManifestPath, $agentKeyTempPath
    $env:AGENT_RELEASE_SIGNING_KEY_FILE = $null
    $AgentReleaseSigningKeyPem = $null
}
Write-Host "  -> Aprovacao assinada do agente remoto: ghcr.io/$agentRepository@$agentDigest" -ForegroundColor Green
$VersionJsonPath = Join-Path $DistRepoPath "version.json"
if (-not $ReleaseNotes) {
    # Default: feat/fix commit subjects since the previous release tag.
    $previousTag = git tag --list 'v*' --sort=-v:refname | Where-Object { $_ -ne "v$Version" } | Select-Object -First 1
    $range = if ($previousTag) { "$previousTag..HEAD" } else { "HEAD" }
    $ReleaseNotes = (git log --format=%s $range | Where-Object { $_ -match '^(feat|fix)(\([^)]*\))?!?: ' } |
        ForEach-Object { $_ -replace '^[a-z]+(\([^)]*\))?!?: ', '' }) -join '; '
}
if (-not $ReleaseNotes) { $ReleaseNotes = "Maintenance release." }
if ($ReleaseNotes.Length -gt 500) { $ReleaseNotes = $ReleaseNotes.Substring(0, 497) + "..." }
$VersionJsonContent = @{
    version = $Version
    releaseNotes = $ReleaseNotes
} | ConvertTo-Json
$VersionJsonContent | Out-File -FilePath $VersionJsonPath -Encoding utf8 -NoNewline

# Copiar arquivos de compose e env
Copy-Item "docker-compose.prod.yml" (Join-Path $DistRepoPath "docker-compose.prod.yml") -Force
Copy-Item "docker-compose.docker-ops.prod.yml" (Join-Path $DistRepoPath "docker-compose.docker-ops.prod.yml") -Force
Copy-Item ".env.production.example" (Join-Path $DistRepoPath "env.production.example") -Force
Copy-Item ".env.production.example" (Join-Path $DistRepoPath ".env.production.example") -Force
Copy-Item "infra/scripts/install.sh" (Join-Path $DistRepoPath "install.sh") -Force
foreach ($script in @("update.sh", "rollback.sh", "backup-before-update.sh", "install-ports.sh")) {
    Copy-Item "infra/scripts/$script" (Join-Path $DistRepoPath "scripts/$script") -Force
}
# A landing do get.dunckops.com (apps/site) e publicada a parte com `pnpm site:publish`.

Write-Host "  -> version.json, install.sh, compose e env copiados para dunck01.github.io" -ForegroundColor Green

# 6. Git commit e push em ambos os repositórios
Write-Host "`n[5/5] Publicando alterações no GitHub..." -ForegroundColor Yellow

# Sincronizar o dunck01.github.io
Write-Host "  -> Atualizando dunck01.github.io no GitHub..." -ForegroundColor Cyan
# SQL Server/Oracle removal: drop their root copies once (the versioned stubs above serve older updaters).
$removedRootFiles = @(@("docker-compose.sqlserver-tls.yml", "scripts/sqlserver-profile.sh") | Where-Object { Test-Path -LiteralPath (Join-Path $DistRepoPath $_) })
foreach ($file in $removedRootFiles) { Remove-Item -LiteralPath (Join-Path $DistRepoPath $file) -Force }
Commit-And-Push $DistRepoPath "main" "chore: bump version to v$Version" @($VersionedAssetsPath, "version.json", "install.sh", "docker-compose.prod.yml", "docker-compose.docker-ops.prod.yml", "env.production.example", ".env.production.example", "scripts/update.sh", "scripts/rollback.sh", "scripts/backup-before-update.sh", "scripts/install-ports.sh" + $removedRootFiles)

# Sincronizar o repositório principal
Write-Host "  -> Atualizando dunckops-db no GitHub..." -ForegroundColor Cyan
$CurrentBranch = (git branch --show-current).Trim()
# Stage tracked release changes only; local audit helpers and untracked artifacts
# must never be swept into a release commit implicitly.
git add --update -- . ':!release-artifacts' ':!release-artifacts/**'
$MainStaged = git diff --cached --name-only
if ([string]::IsNullOrWhiteSpace($MainStaged)) {
    Write-Host "  -> Sem alteracoes para commitar em dunckops-db" -ForegroundColor Yellow
} else {
    git commit -m "chore: release version v$Version"
    git push origin "$CurrentBranch"
}
git tag "v$Version"
git push origin "v$Version"

Write-Host "  -> Criando GitHub Release v$Version..." -ForegroundColor Cyan
$GitHubRelease = New-GitHubRelease -Repository $Repository -Tag "v$Version" -Version $Version -Token $GitHubToken -Registry $Registry -Owner $Owner

# Bundle offline publico: anexado a GitHub Release junto com o SHA-256.
Write-Host "  -> Anexando bundle offline a GitHub Release..." -ForegroundColor Cyan
Add-GitHubReleaseAsset -Repository $Repository -Release $GitHubRelease -Token $GitHubToken -File $OfflineBundle
Add-GitHubReleaseAsset -Repository $Repository -Release $GitHubRelease -Token $GitHubToken -File "$OfflineBundle.sha256"

Write-Host "`n==============================================" -ForegroundColor Green
Write-Host " Publicação Concluída com Sucesso! (v$Version)" -ForegroundColor Green
Write-Host "==============================================" -ForegroundColor Green
