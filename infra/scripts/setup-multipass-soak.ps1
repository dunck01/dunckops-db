param(
    [string]$VmName = "dunckops-soak-vps",
    [int]$Cpus = 2,
    [string]$Memory = "3G",
    [string]$Disk = "15G",
    [switch]$Recreate
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "../..")

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host ">>> PROVISIONAMENTO DE VPS MULTIPASS PARA TESTE DE SOAK 24H    <<<" -ForegroundColor Cyan
Write-Host ">>> VM: $VmName | CPUs: $Cpus | RAM: $Memory (+3G Swap) | Disco: $Disk <<<" -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan

# 1. Verificar se Multipass está instalado
if (-not (Get-Command multipass -ErrorAction SilentlyContinue)) {
    Write-Error "Multipass não encontrado no PATH do Windows. Instale ou configure o Multipass antes de prosseguir."
}

# 2. Verificar se a VM já existe
$vms = multipass list --format csv | ConvertFrom-Csv
$existingVm = $vms | Where-Object { $_.Name -eq $VmName }

if ($existingVm -and $Recreate) {
    Write-Host "`n[1/6] Deletando VM existente ($VmName)..." -ForegroundColor Yellow
    multipass delete $VmName
    multipass purge
    $existingVm = $null
}

if (-not $existingVm) {
    Write-Host "`n[1/6] Criando nova VM Multipass ($VmName) [2 vCPUs, 3GB RAM, 15GB Disco]..." -ForegroundColor Yellow
    multipass launch 24.04 --name $VmName --cpus $Cpus --memory $Memory --disk $Disk
} else {
    Write-Host "`n[1/6] VM $VmName já existe (Status: $($existingVm.State)). Garantindo que está rodando..." -ForegroundColor Green
    if ($existingVm.State -ne "Running") {
        multipass start $VmName
    }
}

# 3. Configurar Swap de 3GB na VPS
Write-Host "`n[2/6] Configurando Swap de 3GB na VPS..." -ForegroundColor Yellow
multipass exec $VmName -- bash -c "
    if [ ! -f /swapfile ]; then
        echo 'Alocando 3GB de Swap...'
        sudo fallocate -l 3G /swapfile || sudo dd if=/dev/zero of=/swapfile bs=1M count=3072
        sudo chmod 600 /swapfile
        sudo mkswap /swapfile
        sudo swapon /swapfile
        echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
        sudo sysctl vm.swappiness=25
        echo 'Swap de 3GB ativado com sucesso!'
    else
        echo 'Swapfile já ativo.'
    fi
    free -h
"

# 4. Instalar Docker se não estiver instalado
Write-Host "`n[3/6] Verificando Docker e dependências dentro da VM..." -ForegroundColor Yellow
multipass exec $VmName -- bash -c "
    if ! command -v docker >/dev/null 2>&1; then
        echo 'Instalando Docker na VPS...'
        curl -fsSL https://get.docker.com | sudo sh
        sudo usermod -aG docker ubuntu
    else
        echo 'Docker já instalado na VPS.'
    fi
"

# 5. Criar diretório e transferir arquivos
Write-Host "`n[4/6] Transferindo arquivos de teste para /opt/dunckops-soak na VPS..." -ForegroundColor Yellow
multipass exec $VmName -- sudo mkdir -p /opt/dunckops-soak
multipass exec $VmName -- sudo chown -R ubuntu:ubuntu /opt/dunckops-soak

$soakSourceDir = Join-Path $RepoRoot "infra/docker/soak-test"
$soakScriptDir = Join-Path $RepoRoot "infra/scripts"

multipass transfer (Join-Path $soakSourceDir "docker-compose.soak-engines.yml") "${VmName}:/opt/dunckops-soak/docker-compose.soak-engines.yml"
multipass transfer (Join-Path $soakSourceDir "Dockerfile.populator") "${VmName}:/opt/dunckops-soak/Dockerfile.populator"
multipass transfer (Join-Path $soakSourceDir "package.json") "${VmName}:/opt/dunckops-soak/package.json"
multipass transfer (Join-Path $soakSourceDir "populator.mjs") "${VmName}:/opt/dunckops-soak/populator.mjs"
multipass transfer (Join-Path $soakScriptDir "start-soak-test.sh") "${VmName}:/opt/dunckops-soak/start-soak-test.sh"
multipass transfer (Join-Path $soakScriptDir "check-soak-status.sh") "${VmName}:/opt/dunckops-soak/check-soak-status.sh"
multipass transfer (Join-Path $soakScriptDir "verify-soak-restore.mjs") "${VmName}:/opt/dunckops-soak/verify-soak-restore.mjs"

multipass exec $VmName -- chmod +x /opt/dunckops-soak/start-soak-test.sh /opt/dunckops-soak/check-soak-status.sh

# 6. Iniciar os containers e o populador
Write-Host "`n[5/6] Executando inicialização das 6 engines e do populador contínuo..." -ForegroundColor Yellow
multipass exec $VmName -- bash -c "cd /opt/dunckops-soak && ./start-soak-test.sh"

$vmInfo = multipass info $VmName --format csv | ConvertFrom-Csv | Select-Object -First 1
$vmIp = $vmInfo.IPv4

Write-Host "`n==================================================================" -ForegroundColor Green
Write-Host ">>> VPS MULTIPASS PRONTA E TESTE DE 24H INICIADO COM SUCESSO!  <<<" -ForegroundColor Green
Write-Host "==================================================================" -ForegroundColor Green
Write-Host "IP da VPS: $vmIp (2 vCPUs, 3GB RAM, 3GB Swap, 15GB Disco)"
Write-Host ""
Write-Host "Comandos úteis:"
Write-Host "  Ver logs em tempo real: multipass exec $VmName -- docker logs -f soak-populator"
Write-Host "  Ver relatório de status: multipass exec $VmName -- /opt/dunckops-soak/check-soak-status.sh"
Write-Host "  Acessar a shell da VPS:  multipass shell $VmName"
Write-Host "==================================================================" -ForegroundColor Green
