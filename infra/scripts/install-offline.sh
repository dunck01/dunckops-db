#!/usr/bin/env bash
set +x
set -euo pipefail
umask 077

BUNDLE_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
INSTALL_DIR="${DUNCKOPS_INSTALL_DIR:-/opt/dunckops}"
BUNDLE_VERSION="$(tr -d '\r\n' < "$BUNDLE_DIR/version.txt")"

# Messages in pt-BR or English: DUNCKOPS_LANG, else the language the installer saved in .env, else the system locale.
DK_LANG="${DUNCKOPS_LANG:-}"
[ -n "$DK_LANG" ] || DK_LANG="$(sed -n 's/^DUNCKOPS_LANG=//p' "$INSTALL_DIR/.env" 2> /dev/null | tail -n 1 || true)"
case "${DK_LANG:-${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}}" in pt*|PT*) DK_LANG=pt-BR ;; *) DK_LANG=en ;; esac
L() { if [ "$DK_LANG" = pt-BR ]; then printf '%s' "$1"; else printf '%s' "$2"; fi; }
msg() { L "$1" "$2"; printf '\n'; }

random_secret() {
    if command -v openssl >/dev/null 2>&1; then
        openssl rand -hex 32
    else
        od -An -N32 -tx1 /dev/urandom | tr -d ' \n'
    fi
}
LEGACY_DB_PASSWORD="pitr-local"

# Fresh installs get a random DB password. A pre-existing Postgres volume was
# initialized with the legacy default, so keep it to avoid locking the API out.
new_db_password() {
    if [ -n "${DUNCKOPS_DEFAULT_DB_PASSWORD:-}" ]; then
        printf '%s' "$DUNCKOPS_DEFAULT_DB_PASSWORD"
    elif docker volume ls -q 2>/dev/null | grep -q 'dunckops-db-data$'; then
        printf '%s' "$LEGACY_DB_PASSWORD"
    else
        random_secret
    fi
}

set_env_value() {
    local key="$1"
    local value="$2"
    if [[ "$key" == DUNCKOPS_SETUP_TOKEN ]]; then
        value="${value//\\/\\\\}"
        value="${value//\"/\\\"}"
        value="${value//\$/\$\$}"
        value="\"$value\""
    fi
    sed -i "/^${key}=/d" .env
    printf '%s=%s\n' "$key" "$value" >> .env
}

# Read only data, never source an operator-provided .env as shell code.
read_env_value() {
    local value
    value="$(sed -n "s/^${1}=//p" .env | tail -n 1)"
    value="${value%$'\r'}"
    if [[ "$value" == \'*\' ]]; then
        value="${value:1:${#value}-2}"
        value="${value//\\\'/\'}"
    elif [[ "$value" == \"*\" ]]; then
        value="${value:1:${#value}-2}"
        value="${value//\$\$/\$}"
        value="${value//\\\"/\"}"
        value="${value//\\\\/\\}"
    fi
    printf '%s' "$value"
}

if ! command -v docker >/dev/null 2>&1 || ! docker compose version >/dev/null 2>&1; then
    msg "ERRO: Docker Engine e Docker Compose v2 devem estar instalados antes da instalação offline." "ERROR: Docker Engine and Docker Compose v2 must be installed before the offline installation."
    msg "Consulte a documentação da sua distribuição para instalar os pacotes Docker a partir da sua mídia interna." "See your distribution's documentation to install the Docker packages from your internal media."
    exit 1
fi

if [ ! -f "$BUNDLE_DIR/images.tar" ] || [ ! -f "$BUNDLE_DIR/SHA256SUMS" ]; then
    msg "ERRO: pacote offline incompleto." "ERROR: incomplete offline bundle."
    exit 1
fi

if command -v sha256sum >/dev/null 2>&1; then
    (cd "$BUNDLE_DIR" && sha256sum --check SHA256SUMS)
fi

msg "Carregando imagens DunckOps $BUNDLE_VERSION..." "Loading DunckOps $BUNDLE_VERSION images..."
docker load --input "$BUNDLE_DIR/images.tar"

# images.tar integrity was verified via SHA256SUMS; ensure every expected reference
# (including digest-pinned images shipped under local offline tags) was loaded.
if [ -f "$BUNDLE_DIR/offline-images.list" ]; then
    while IFS= read -r image_ref; do
        [ -n "$image_ref" ] || continue
        if ! docker image inspect "$image_ref" >/dev/null 2>&1; then
            msg "ERRO: imagem $image_ref ausente depois de carregar o pacote offline." "ERROR: image $image_ref missing after loading the offline bundle."
            exit 1
        fi
    done < "$BUNDLE_DIR/offline-images.list"
fi

mkdir -p "$INSTALL_DIR"
cp "$BUNDLE_DIR/docker-compose.prod.yml" "$INSTALL_DIR/"
cp "$BUNDLE_DIR/docker-compose.docker-ops.prod.yml" "$INSTALL_DIR/"
mkdir -p "$INSTALL_DIR/infra/docker/postgres"
cp "$BUNDLE_DIR/infra/docker/postgres/Dockerfile" "$INSTALL_DIR/infra/docker/postgres/"
cp "$BUNDLE_DIR/infra/docker/postgres/wal-push-wrapper.sh" "$INSTALL_DIR/infra/docker/postgres/"
chmod +x "$INSTALL_DIR/infra/docker/postgres/wal-push-wrapper.sh"

cd "$INSTALL_DIR"
if [ -f .env ]; then
    chmod 600 .env
fi
INSTALL_FRESH=false
if [ ! -f .env ]; then
    INSTALL_FRESH=true
    cp "$BUNDLE_DIR/env.production.example" .env
    # Template ports are implicit until preflight succeeds, including after retries.
    sed -i '/^WEB_PORT=/d; /^API_PORT=/d; /^LOCAL_MINIO_API_PORT=/d; /^LOCAL_MINIO_CONSOLE_PORT=/d' .env
    set_env_value "DUNCKOPS_INSTALL_PORTS_PENDING" "true"
    set_env_value "DUNCKOPS_DB_PASSWORD" "$(new_db_password)"
    set_env_value "Encryption__MasterKey" "$(random_secret)"
    set_env_value "Jwt__Key" "$(random_secret)"
    set_env_value "DOCKER_AGENT_KEY" "$(random_secret)"
fi

chmod 600 .env
# Optional first-owner token: kept only when the operator set one (DUNCKOPS_SETUP_TOKEN). Without it, whoever opens
# /setup first creates the administrator, so the installer tells the operator to do it right away.
setup_token="$(read_env_value Setup__Token)"
setup_token="${setup_token:-$(read_env_value DUNCKOPS_SETUP_TOKEN)}"
setup_token="${setup_token:-${Setup__Token:-${DUNCKOPS_SETUP_TOKEN:-}}}"
if [[ -n "${setup_token//[[:space:]]/}" ]]; then
    if [[ ${#setup_token} -lt 32 || "$setup_token" == *[$'\r\n']* ]]; then
        msg "ERRO: DUNCKOPS_SETUP_TOKEN deve ter pelo menos 32 caracteres e ser seguro para o .env (ou ficar vazio)." "ERROR: DUNCKOPS_SETUP_TOKEN must have at least 32 characters and be safe for .env (or be empty)."
        exit 1
    fi
    set_env_value "DUNCKOPS_SETUP_TOKEN" "$setup_token"
    export DUNCKOPS_SETUP_TOKEN="$setup_token" Setup__Token="$setup_token"
else
    unset DUNCKOPS_SETUP_TOKEN Setup__Token
fi

set_env_value "REGISTRY_OWNER" "dunck01"
set_env_value "DUNCKOPS_LANG" "$DK_LANG"
set_env_value "DUNCKOPS_VERSION" "$BUNDLE_VERSION"
# MySQL, MariaDB and MongoDB are public engines: always enabled (migrates older installs).
set_env_value "MULTI_ENGINE_OPERATIONS_ENABLED" "true"
set_env_value "PHYSICAL_SNAPSHOTS_ENABLED" "true"
# Digest-pinned images ship under local offline tags; point Compose at them.
if [ -f "$BUNDLE_DIR/offline-images.env" ]; then
    while IFS= read -r line; do
        [ -n "$line" ] || continue
        if [[ ! "$line" =~ ^(DUNCKOPS_[A-Z0-9_]+_IMAGE)=(localhost/dunckops-offline/[a-z0-9._-]+:[0-9a-f]{12})$ ]]; then
            msg "ERRO: entrada inválida em offline-images.env." "ERROR: invalid entry in offline-images.env."
            exit 1
        fi
        set_env_value "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}"
        export "${BASH_REMATCH[1]}=${BASH_REMATCH[2]}"
    done < "$BUNDLE_DIR/offline-images.env"
fi
source "$BUNDLE_DIR/install-ports.sh"
configure_bundled_minio_profile
detect_install_access_host offline
configure_install_ports
set_env_value "ENGINE_PROVISIONING_ALLOW_IMAGE_PULL" "false"
# Override inherited online policy as well as persistent configuration.
export ENGINE_PROVISIONING_ALLOW_IMAGE_PULL=false

# Offline must never fetch the optional artifact helper implicitly.
COMPOSE_ARGS="-f docker-compose.prod.yml -f docker-compose.docker-ops.prod.yml"
multi="$(docker compose $COMPOSE_ARGS config --format json | sed -n 's/.*"MULTI_ENGINE_OPERATIONS_ENABLED": "\([^"]*\)".*/\1/p' | sort -u)"
if [[ "${multi:-false}" != true && "${multi:-false}" != false ]]; then
    msg "ERRO: MULTI_ENGINE_OPERATIONS_ENABLED deve ser true ou false." "ERROR: MULTI_ENGINE_OPERATIONS_ENABLED must be true or false."
    exit 1
fi
COMPOSE_PROFILES="$(install_profiles)" docker compose $COMPOSE_ARGS up --pull never -d
wait_install_ready

msg "Instalação offline concluída." "Offline installation complete."
msg "Para atualizar, baixe e execute um novo pacote offline." "To update, download and run a new offline bundle."
echo ""
report_install_access setup
