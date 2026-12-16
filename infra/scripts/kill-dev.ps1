$ports = @(3000, 3333, 5173, 9000, 8095)
$repoRoot = Get-Location

if (Test-Path -LiteralPath (Join-Path $repoRoot 'docker-compose.yml')) {
    docker compose -f docker-compose.yml -f docker-compose.local.yml stop api worker web docker-agent 2>$null | Out-Null
}

$protectedNames = @(
    'com.docker.backend',
    'com.docker.build',
    'com.docker.service',
    'Docker Desktop',
    'docker',
    'docker-agent',
    'docker-desktop',
    'docker-proxy',
    'dockerd',
    'containerd',
    'wsl',
    'wslhost',
    'wslservice',
    'vmmem',
    'vmmemWSL'
)
$killed = @()

function Get-ListeningProcessIds([int]$Port) {
    if ($env:OS -eq 'Windows_NT') {
        return @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | ForEach-Object { $_.OwningProcess })
    }
    # Linux/macOS: ss shows the owning pid for the current user's processes.
    $output = (& ss -H -ltnp "sport = :$Port" 2>$null) -join "`n"
    return @([regex]::Matches($output, 'pid=(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique)
}

foreach ($port in $ports) {
    foreach ($processId in (Get-ListeningProcessIds $port)) {
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if (-not $process) {
            continue
        }

        if ($protectedNames -contains $process.ProcessName) {
            Write-Host "Ignorando processo protegido $($process.ProcessName) (pid $($process.Id)) na porta $port"
            continue
        }

        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        $killed += $port
    }
}

if ($killed.Count -gt 0) {
    $uniquePorts = $killed | Sort-Object -Unique
    Write-Host "Processos finalizados para portas: $($uniquePorts -join ', ')"
} else {
    Write-Host "Nenhum processo encontrado nas portas especificadas"
}
