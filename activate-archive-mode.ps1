# Script para ativar archive_mode em containers PostgreSQL de Branch no Docker (Windows)
# Uso: .\activate-archive-mode.ps1 [<nome_do_container>]

param (
    [string]$ContainerName
)

Write-Host "=== Ativador de archive_mode para PostgreSQL no Docker ===" -ForegroundColor Cyan

# Verifica se o docker está rodando
docker ps > $null 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Error "O Docker Desktop não parece estar rodando ou não está no PATH."
    exit 1
}

$targetContainers = @()

if (-not [string]::IsNullOrEmpty($ContainerName)) {
    $targetContainers += $ContainerName
} else {
    Write-Host "Buscando containers de branch gerenciados (label pitr.role=postgres-branch)..."
    $found = docker ps --filter "label=pitr.role=postgres-branch" --format "{{.Names}}"
    if (-not [string]::IsNullOrEmpty($found)) {
        $targetContainers = $found -split "`n" | Where-Object { $_.Trim() -ne "" }
    }
}

if ($targetContainers.Count -eq 0) {
    Write-Host "Nenhum container de branch gerenciado foi encontrado automaticamente." -ForegroundColor Yellow
    $ContainerName = Read-Host "Por favor, digite o nome ou ID do container PostgreSQL para ativar o archive_mode (ou pressione Enter para sair)"
    if ([string]::IsNullOrEmpty($ContainerName)) {
        Write-Host "Saindo sem alterações."
        exit 0
    }
    $targetContainers += $ContainerName.Trim()
}

foreach ($container in $targetContainers) {
    Write-Host "`nConfigurando container: $container" -ForegroundColor Cyan
    
    # Executa comandos SQL no container
    Write-Host "1. Aplicando ALTER SYSTEM SQL..."
    docker exec -t $container psql -U postgres -c "ALTER SYSTEM SET archive_mode = 'on';"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Falha ao definir archive_mode no container $container. Verifique se o psql e o usuário postgres existem." -ForegroundColor Red
        continue
    }
    
    docker exec -t $container psql -U postgres -c "ALTER SYSTEM SET archive_command = '/usr/local/bin/wal-push-wrapper.sh %p';"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Falha ao definir archive_command no container $container." -ForegroundColor Red
        continue
    }

    # Reinicia o container
    Write-Host "2. Reiniciando o container para aplicar o archive_mode (exige restart)..."
    docker restart $container | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Write-Host "Sucesso! O archive_mode foi ativado e o container foi reiniciado." -ForegroundColor Green
    } else {
        Write-Host "Falha ao reiniciar o container $container." -ForegroundColor Red
    }
}

Write-Host "`nProcesso concluído." -ForegroundColor Cyan
