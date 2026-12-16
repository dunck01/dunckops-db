#!/bin/bash
# Script para ativar archive_mode em containers PostgreSQL de Branch no Docker (Linux/macOS/Bash)
# Uso: ./activate-archive-mode.sh [<nome_do_container>]

CONTAINER_NAME="$1"

echo "=== Ativador de archive_mode para PostgreSQL no Docker ==="

if ! docker ps > /dev/null 2>&1; then
    echo "Erro: O Docker não está rodando ou não está no PATH."
    exit 1
fi

TARGET_CONTAINERS=()

if [ -n "$CONTAINER_NAME" ]; then
    TARGET_CONTAINERS+=("$CONTAINER_NAME")
else
    echo "Buscando containers de branch gerenciados (label pitr.role=postgres-branch)..."
    while IFS= read -r line; do
        if [ -n "$line" ]; then
            TARGET_CONTAINERS+=("$line")
        fi
    done < <(docker ps --filter "label=pitr.role=postgres-branch" --format "{{.Names}}")
fi

if [ ${#TARGET_CONTAINERS[@]} -eq 0 ]; then
    echo "Nenhum container de branch gerenciado foi encontrado automaticamente."
    read -p "Por favor, digite o nome ou ID do container PostgreSQL para ativar o archive_mode (ou Enter para sair): " manual_container
    if [ -z "$manual_container" ]; then
        echo "Saindo sem alterações."
        exit 0
    fi
    TARGET_CONTAINERS+=("$manual_container")
fi

for container in "${TARGET_CONTAINERS[@]}"; do
    echo -e "\nConfigurando container: $container"
    
    echo "1. Aplicando ALTER SYSTEM SQL..."
    if ! docker exec -t "$container" psql -U postgres -c "ALTER SYSTEM SET archive_mode = 'on';"; then
        echo "Falha ao definir archive_mode no container $container. Verifique se o psql e o usuário postgres existem."
        continue
    fi
    
    if ! docker exec -t "$container" psql -U postgres -c "ALTER SYSTEM SET archive_command = '/usr/local/bin/wal-push-wrapper.sh %p';"; then
        echo "Falha ao definir archive_command no container $container."
        continue
    fi

    echo "2. Reiniciando o container para aplicar o archive_mode (exige restart)..."
    if docker restart "$container" > /dev/null; then
        echo "Sucesso! O archive_mode foi ativado e o container foi reiniciado."
    else
        echo "Falha ao reiniciar o container $container."
    fi
done

echo -e "\nProcesso concluído."
