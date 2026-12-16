#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
PROJECT_DIR="$(CDPATH= cd -- "$SCRIPT_DIR/../.." && pwd)"
cd "$PROJECT_DIR"

if [ "$#" -ne 1 ]; then
    echo "Usage: $0 backups/pre-update-YYYYMMDD-HHMMSS"
    exit 2
fi

BACKUP_DIR="$(realpath "$1")"
test -f "$BACKUP_DIR/control-plane.dump"
test -f "$BACKUP_DIR/SHA256SUMS"
(cd "$BACKUP_DIR" && sha256sum --check SHA256SUMS)

COMPOSE_ARGS=(-f docker-compose.prod.yml)
if [ -f docker-compose.docker-ops.prod.yml ]; then
    COMPOSE_ARGS+=(-f docker-compose.docker-ops.prod.yml)
fi

VERIFY_DB="dunckops_restore_verify_$(date +%s)"
cleanup() {
    docker compose "${COMPOSE_ARGS[@]}" exec -T postgres sh -c \
        "dropdb -U \"\$POSTGRES_USER\" --if-exists '$VERIFY_DB'" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker compose "${COMPOSE_ARGS[@]}" exec -T postgres sh -c \
    "createdb -U \"\$POSTGRES_USER\" '$VERIFY_DB'"
docker compose "${COMPOSE_ARGS[@]}" exec -T postgres sh -c \
    "pg_restore -U \"\$POSTGRES_USER\" -d '$VERIFY_DB' --no-owner --no-acl --exit-on-error" \
    < "$BACKUP_DIR/control-plane.dump"
docker compose "${COMPOSE_ARGS[@]}" exec -T postgres sh -c \
    "psql -U \"\$POSTGRES_USER\" -d '$VERIFY_DB' -v ON_ERROR_STOP=1 -c 'SELECT count(*) FROM companies'" >/dev/null

echo "Control-plane restore verification passed."
