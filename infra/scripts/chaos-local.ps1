param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('worker', 'postgres', 'minio')]
    [string]$Scenario,
    [ValidateRange(5, 300)][int]$DurationSeconds = 30,
    [Parameter(Mandatory = $true)][string]$ConfirmChaos
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

if ($ConfirmChaos -ne 'LOCAL-ONLY') {
    throw 'Use -ConfirmChaos LOCAL-ONLY para confirmar execucao nao produtiva.'
}

function Get-LocalComposeContainer([string]$ContainerName) {
    $raw = docker inspect $ContainerName 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $raw) {
        throw "Container local esperado nao encontrado: $ContainerName"
    }

    $inspection = @($raw | ConvertFrom-Json)[0]
    $labels = $inspection.Config.Labels
    $composeRoot = $labels.'com.docker.compose.project.working_dir'
    $composeFiles = $labels.'com.docker.compose.project.config_files'

    if (-not $composeRoot -or
        [System.IO.Path]::GetFullPath($composeRoot).TrimEnd('\', '/') -ne $repoRoot.TrimEnd('\', '/') -or
        $composeFiles -notmatch 'docker-compose\.local\.yml') {
        throw "O container $ContainerName nao pertence a stack local deste repositorio."
    }

    return $ContainerName
}

function Invoke-ContainerChaos([string]$ContainerName) {
    $container = Get-LocalComposeContainer $ContainerName
    try {
        docker pause $container | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Falha ao pausar $container" }
        Write-Output "$container pausado por $DurationSeconds segundos."
        Start-Sleep -Seconds $DurationSeconds
    }
    finally {
        docker unpause $container 2>$null | Out-Null
    }
}

function Invoke-WorkerChaos {
    if (-not $IsWindows) {
        throw 'O chaos do Worker em processo local esta implementado apenas para Windows.'
    }

    $worker = Get-CimInstance Win32_Process |
        Where-Object {
            $_.Name -eq 'DunckOps.Worker.exe' -and
            $_.CommandLine -and
            $_.CommandLine.Contains($repoRoot, [StringComparison]::OrdinalIgnoreCase)
        } |
        Select-Object -First 1

    if (-not $worker) {
        throw 'Processo local DunckOps.Worker.exe nao encontrado. Inicie o ambiente com pnpm all.'
    }

    if (-not ('NativeProcessControl' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class NativeProcessControl
{
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    public static void Suspend(System.Diagnostics.Process process)
    {
        var status = NtSuspendProcess(process.Handle);
        if (status != 0) throw new InvalidOperationException($"NtSuspendProcess falhou: {status}");
    }

    public static void Resume(System.Diagnostics.Process process)
    {
        var status = NtResumeProcess(process.Handle);
        if (status != 0) throw new InvalidOperationException($"NtResumeProcess falhou: {status}");
    }
}
'@
    }

    $process = Get-Process -Id $worker.ProcessId
    $suspended = $false
    try {
        [NativeProcessControl]::Suspend($process)
        $suspended = $true
        Write-Output "Worker PID $($worker.ProcessId) suspenso por $DurationSeconds segundos."
        Start-Sleep -Seconds $DurationSeconds
    }
    finally {
        if ($suspended -and -not $process.HasExited) {
            [NativeProcessControl]::Resume($process)
        }
        $process.Dispose()
    }
}

switch ($Scenario) {
    'worker' { Invoke-WorkerChaos }
    'postgres' { Invoke-ContainerChaos 'dunckops-postgres' }
    'minio' { Invoke-ContainerChaos 'dunckops-minio' }
}

pnpm local:check
if ($LASTEXITCODE -ne 0) { throw 'O ambiente nao se recuperou apos o cenario de chaos.' }
Write-Output "Chaos scenario '$Scenario' recovered successfully."
