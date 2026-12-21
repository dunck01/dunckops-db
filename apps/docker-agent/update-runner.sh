#!/usr/bin/env bash
set +x
set -euo pipefail
umask 077
target="$1"
operation="$2"
mode="${3:-update}"
[[ "$target" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
[[ "$operation" =~ ^[a-f0-9]{32}$ ]]
[[ "$mode" =~ ^(update|rollback|rollback-restore-control-db)$ ]]
export UPDATE_STATUS_FILE=/update-status.json UPDATE_OPERATION_ID="$operation" DUNCKOPS_UPDATE_INSTALL_ROOT=/opt/dunckops
write_status() {
    printf '{"operationId":"%s","targetVersion":"%s","state":"%s","code":"%s"}\n' \
        "$operation" "$target" "$1" "$2" > /update-status.json.new
    mv /update-status.json.new /update-status.json
}
trap 'write_status failed update_failed_manual_recovery; exit 1' ERR
write_status queued accepted
mkdir -p /private

if [ "$mode" != update ]; then
    # Rollback runs the installation's own rollback.sh (installed by the last update, root-owned in /opt/dunckops):
    # the older release's published script may predate the safe rollback.
    trap - ERR
    write_status restarting restarting_platform
    args=("$target" --yes)
    [ "$mode" != rollback-restore-control-db ] || args+=(--restore-control-db)
    result=0
    bash /opt/dunckops/scripts/rollback.sh "${args[@]}" > /private/update.log 2>&1 || result=$?
    case "$result" in
        0) write_status completed release_verified ;;
        2) write_status blocked rollback_needs_control_db_restore ;;
        3) write_status aborted rollback_not_changed ;;
        *) write_status failed update_failed_manual_recovery ;;
    esac
    exit 0
fi

# Versioned public distribution, never private source or mutable latest scripts.
base="https://get.dunckops.com/releases/v${target}/infra/scripts"
for script in update.sh backup-before-update.sh; do
    curl --proto '=https' --tlsv1.2 --fail --silent --show-error --max-time 60 \
        "$base/$script" -o "/private/$script" 2>/private/download-error
done
chmod 700 /private/*.sh
cd /opt/dunckops
bash /private/update.sh --version "$target" > /private/update.log 2>&1
