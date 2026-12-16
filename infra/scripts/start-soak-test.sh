#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [ -f "$SCRIPT_DIR/docker-compose.soak-engines.yml" ]; then
    SOAK_COMPOSE="$SCRIPT_DIR/docker-compose.soak-engines.yml"
else
    REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
    SOAK_COMPOSE="$REPO_ROOT/infra/docker/soak-test/docker-compose.soak-engines.yml"
fi

echo "=================================================================="
echo ">>> INICIALIZANDO AMBIENTE DE TESTE DE CARGA 24H (SOAK TEST)  <<<"
echo ">>> ENGINES: PostgreSQL, MySQL, MariaDB, Mongo <<<"
echo "=================================================================="

if ! command -v docker >/dev/null 2>&1; then
    echo "ERRO: Docker não está instalado nesta máquina!"
    exit 1
fi

echo -e "\n[1/4] Subindo containers das 6 engines e compilando o Populador..."
docker compose -f "$SOAK_COMPOSE" up -d --build

echo -e "\n[2/4] Aguardando inicialização e healthcheck dos bancos..."
ENGINES=("soak-postgres" "soak-mysql" "soak-mariadb" "soak-mongo")

for engine in "${ENGINES[@]}"; do
    printf "  Aguardando %s ficar saudável... " "$engine"
    until [ "$(docker inspect --format='{{.State.Health.Status}}' "$engine" 2>/dev/null)" = "healthy" ] || [ "$(docker inspect --format='{{.State.Status}}' "$engine" 2>/dev/null)" = "running" ]; do
        sleep 3
    done
    echo "ONLINE!"
done

echo -e "\n[3/4] Verificando logs iniciais do Populador (Ciclo de 45 segundos)..."
sleep 5
docker logs --tail 30 soak-populator

echo -e "\n=================================================================="
echo ">>> AMBIENTE DE TESTE 24H ATIVO COM SUCESSO!                    <<<"
echo "=================================================================="
echo "Portas de Conexão na VPS:"
echo "  - PostgreSQL: localhost:15432 (User: soak_user / DB: soak_postgres)"
echo "  - MySQL:      localhost:13306 (User: soak_user / DB: soak_mysql)"
echo "  - MariaDB:    localhost:13307 (User: soak_user / DB: soak_mariadb)"
echo "  - MongoDB:    localhost:27017 (URI: mongodb://localhost:27017/?replicaSet=rs0)"
echo ""
echo "Acompanhamento em tempo real:"
echo "  docker logs -f soak-populator"
echo ""
echo "Para verificar o status a qualquer momento:"
echo "  ./infra/scripts/check-soak-status.sh"
echo "=================================================================="
