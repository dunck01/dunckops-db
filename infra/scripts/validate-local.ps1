param(
    [switch]$SkipInstall,
    [switch]$SkipFrontend,
    [switch]$SkipBackend,
    [switch]$SkipSecrets,
    [switch]$SkipDockerBuild,
    [switch]$WithCoverage
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '../..')

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [Parameter(Mandatory = $true)]
        [string]$Command,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = $repoRoot
    )

    Write-Host ''
    Write-Host ">>> $Name"

    Push-Location $WorkingDirectory
    try {
        & $Command @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "Falha na etapa: $Name"
        }
    }
    finally {
        Pop-Location
    }
}

function Resolve-DotNetCommand {
    $candidates = @()

    $dotnetOnPath = Get-Command 'dotnet' -ErrorAction SilentlyContinue
    if ($dotnetOnPath) {
        $candidates += $dotnetOnPath.Source
    }

    if ($env:DOTNET_ROOT) {
        $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe')
    }

    if ($env:LOCALAPPDATA) {
        $candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    }

    if ($env:USERPROFILE) {
        $candidates += (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $candidate)) {
            continue
        }

        $sdkList = @(& $candidate --list-sdks 2>$null)
        if ($LASTEXITCODE -eq 0 -and $sdkList.Count -gt 0) {
            return $candidate
        }
    }

    throw 'Nenhum .NET SDK foi encontrado. Instale o SDK 10.0 ou configure DOTNET_ROOT/PATH antes de executar a validacao local.'
}

function Get-DockerDesktopExecutable {
    # Docker Desktop auto-start is Windows-only; on Linux the daemon is a system service.
    if ($env:OS -ne 'Windows_NT') {
        return $null
    }

    $candidates = @(
        'C:\Program Files\Docker\Docker\Docker Desktop.exe',
        'C:\Program Files (x86)\Docker\Docker\Docker Desktop.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\DockerDesktop\Docker Desktop.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    return $null
}

function Resolve-DockerCommand {
    $candidates = @()

    $dockerOnPath = Get-Command 'docker' -ErrorAction SilentlyContinue
    if ($dockerOnPath) {
        $candidates += $dockerOnPath.Source
    }

    if ($env:LOCALAPPDATA) {
        $candidates += (Join-Path $env:LOCALAPPDATA 'Programs\DockerDesktop\resources\bin\docker.exe')
    }

    $candidates += 'C:\Program Files\Docker\Docker\resources\bin\docker.exe'
    $candidates += 'C:\Program Files (x86)\Docker\Docker\resources\bin\docker.exe'

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw 'Docker CLI nao foi encontrado. Instale o Docker Desktop ou configure o PATH antes de executar a validacao local.'
}

function Wait-ForDockerDaemon {
    param(
        [Parameter(Mandatory = $true)]
        [string]$DockerCommand,
        [int]$TimeoutSeconds = 90
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            & $DockerCommand info | Out-Null
            if ($LASTEXITCODE -eq 0) {
                return $true
            }
        }
        catch {
        }

        Start-Sleep -Seconds 3
    }

    return $false
}

function Assert-DockerAvailable {
    param(
        [Parameter(Mandatory = $true)]
        [string]$DockerCommand
    )

    try {
        & $DockerCommand info | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw 'docker info retornou erro'
        }
    }
    catch {
        $dockerDesktopExecutable = Get-DockerDesktopExecutable
        if ($dockerDesktopExecutable) {
            Write-Host ''
            Write-Host '>>> Iniciando Docker Desktop'
            Start-Process -FilePath $dockerDesktopExecutable | Out-Null

            if (Wait-ForDockerDaemon -DockerCommand $DockerCommand) {
                return
            }

            throw 'O Docker Desktop foi iniciado, mas o daemon Linux nao ficou pronto a tempo. Aguarde abrir completamente e rode novamente, ou use pnpm ci:local -- -SkipDockerBuild.'
        }

        throw 'Docker Desktop nao esta em execucao ou o daemon Linux nao esta disponivel. Inicie o Docker Desktop e rode novamente, ou use pnpm ci:local -- -SkipDockerBuild para validar sem imagens.'
    }
}

if (-not $SkipInstall) {
    Invoke-Step -Name 'Instalar dependencias' -Command 'pnpm' -Arguments @('install', '--frozen-lockfile')
}

if (-not $SkipFrontend) {
    Invoke-Step -Name 'Lint do web' -Command 'pnpm' -Arguments @('--filter', 'web', 'run', 'lint')
    Invoke-Step -Name 'Testes do web' -Command 'pnpm' -Arguments @('--filter', 'web', 'test')
    Invoke-Step -Name 'Build do web' -Command 'pnpm' -Arguments @('build:web')
}

if (-not $SkipBackend) {
    $dotnetCommand = Resolve-DotNetCommand
    Invoke-Step -Name 'Restore do backend' -Command $dotnetCommand -Arguments @('restore', 'apps/api-dotnet/DunckOps.slnx')
    Invoke-Step -Name 'Build do backend' -Command $dotnetCommand -Arguments @('build', 'apps/api-dotnet/DunckOps.slnx', '--no-restore', '--configuration', 'Release')

    $testArguments = @('test', 'apps/api-dotnet/DunckOps.slnx', '--no-build', '--configuration', 'Release')
    if ($WithCoverage) {
        $testArguments += '--collect'
        $testArguments += 'XPlat Code Coverage'
        $testArguments += '--results-directory'
        $testArguments += './coverage'
    }

    Invoke-Step -Name 'Testes do backend' -Command $dotnetCommand -Arguments $testArguments
}

if (-not $SkipSecrets) {
    Invoke-Step -Name 'Secrets check' -Command 'node' -Arguments @('infra/scripts/check-no-secrets.js')
}

if (-not $SkipDockerBuild) {
    $dockerCommand = Resolve-DockerCommand
    Assert-DockerAvailable -DockerCommand $dockerCommand

    $dockerBuilds = @(
        @{ Name = 'Docker API'; Dockerfile = 'Dockerfile.dotnet-api'; Context = '.'; Tag = 'dunckops-api:local' },
        @{ Name = 'Docker Worker'; Dockerfile = 'Dockerfile.dotnet-worker'; Context = '.'; Tag = 'dunckops-worker:local' },
        @{ Name = 'Docker Web'; Dockerfile = 'Dockerfile.web'; Context = '.'; Tag = 'dunckops-web:local' },
        @{ Name = 'Docker Agent'; Dockerfile = 'apps/docker-agent/Dockerfile'; Context = 'apps/docker-agent'; Tag = 'dunckops-docker-agent:local' },
        @{ Name = 'Docker Backup Runtime'; Dockerfile = 'Dockerfile.backup-runtime'; Context = '.'; Tag = 'dunckops-backup-runtime:local' }
    )

    foreach ($dockerBuild in $dockerBuilds) {
        Invoke-Step -Name $dockerBuild.Name -Command $dockerCommand -Arguments @('build', '--file', $dockerBuild.Dockerfile, '--tag', $dockerBuild.Tag, $dockerBuild.Context)
    }
}

Write-Host ''
Write-Host 'Validacao local concluida com sucesso.'
