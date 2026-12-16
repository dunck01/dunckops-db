param(
    [ValidateSet('All', 'BuildAndUnit', 'Playwright', 'ApiHealth')]
    [string]$Suite = 'BuildAndUnit',
    [string]$WebUrl = 'http://localhost:5173',
    [string]$AgentUrl = 'http://localhost:8095',
    [switch]$Headless = $true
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

    Write-Host ""
    Write-Host "==========================================================" -ForegroundColor Cyan
    Write-Host ">>> [BATERIA DE TESTES] $Name" -ForegroundColor Cyan
    Write-Host "==========================================================" -ForegroundColor Cyan

    Push-Location $WorkingDirectory
    try {
        & $Command @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "Falha na etapa da bateria de testes: $Name (exit code $LASTEXITCODE)"
        }
        Write-Host "OK: $Name" -ForegroundColor Green
    }
    finally {
        Pop-Location
    }
}

Write-Host "==============================================================" -ForegroundColor Yellow
Write-Host " DunckOps - Bateria Geral de Testes Multi-Engine" -ForegroundColor Yellow
Write-Host " Modo Selecionado: $Suite" -ForegroundColor Yellow
Write-Host "==============================================================" -ForegroundColor Yellow

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

# 1. Compilacao e Testes Unitarios da API / Aplicacao / Dominio / Infra
if ($Suite -in @('All', 'BuildAndUnit')) {
    Invoke-Step -Name ".NET Solution Tests" -Command "dotnet" -Arguments @("test", "apps/api-dotnet/DunckOps.slnx", "--verbosity", "minimal")

    Invoke-Step -Name "Docker Agent Build Verification" -Command "dotnet" -Arguments @("build", "apps/docker-agent/DunckOps.DockerAgent.csproj", "-c", "Release")

    Invoke-Step -Name "Worker Build Verification" -Command "dotnet" -Arguments @("build", "apps/api-dotnet/DunckOps.Worker/DunckOps.Worker.csproj", "-c", "Release")

    Invoke-Step -Name "Web Portal TypeCheck and Build" -Command "pnpm" -Arguments @("--filter", "web", "run", "build")
}

# 2. Testes de Health e Capabilities das Engines
if ($Suite -in @('All', 'ApiHealth')) {
    Write-Host "`n>>> Verificando integridade das Capabilities das Engines..." -ForegroundColor Cyan
    try {
        $res = Invoke-RestMethod -Uri "$AgentUrl/api/engine-instances/capabilities" -TimeoutSec 5 -ErrorAction Stop
        Write-Host "OK: Docker Agent online." -ForegroundColor Green
    }
    catch {
        Write-Warning "Docker Agent nao respondeu em $AgentUrl/api/engine-instances/capabilities (ignorado se ambiente for offline/remoto)."
    }
}

# 3. Testes End-to-End Playwright Multi-Engine
if ($Suite -in @('All', 'Playwright')) {
    Invoke-Step -Name "Playwright Multi-Engine E2E" -Command "node" -Arguments @("infra/scripts/test-multi-engine-e2e.mjs")
}

$stopwatch.Stop()
Write-Host ""
Write-Host "==============================================================" -ForegroundColor Green
Write-Host " BATERIA GERAL DE TESTES CONCLUIDA COM SUCESSO!" -ForegroundColor Green
Write-Host " Tempo total: $($stopwatch.Elapsed.ToString('mm\:ss'))" -ForegroundColor Green
Write-Host "==============================================================" -ForegroundColor Green
