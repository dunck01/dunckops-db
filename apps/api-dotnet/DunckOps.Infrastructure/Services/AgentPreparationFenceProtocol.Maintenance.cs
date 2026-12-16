namespace DunckOps.Infrastructure.Services;

internal static partial class AgentPreparationFenceProtocol
{
    public static string Maintain(Guid binding, Guid agent, Guid attempt, Guid operation, string action,
        string? image, string? version, bool observeOnly, bool requireGate = false, Guid? previousUpdateId = null)
    {
        if (operation == Guid.Empty || action is not ("ssh_add" or "ssh_retire" or "ssh_restore" or "rotate_agent" or "update" or "rollback" or "uninstall"))
            throw new ArgumentException("Invalid agent maintenance operation.");
        if (action is "update" or "rollback") _ = LaunchAgent(binding, agent, attempt, image!, version!);
        if (action == "rollback" && (previousUpdateId == null || previousUpdateId == Guid.Empty)) throw new ArgumentException("Rollback origin is required.");
        return Build(binding, agent, attempt, MaintenanceBody)
            .Replace("__OP__", operation.ToString("N"), StringComparison.Ordinal)
            .Replace("__ACTION__", action, StringComparison.Ordinal)
            .Replace("__OBSERVE__", observeOnly ? "1" : "0", StringComparison.Ordinal)
            .Replace("__REQUIRE_GATE__", requireGate ? "1" : "0", StringComparison.Ordinal)
            .Replace("__IMAGE__", image ?? "", StringComparison.Ordinal)
            .Replace("__VERSION__", version ?? "", StringComparison.Ordinal)
            .Replace("__AGENT_D__", agent.ToString("D"), StringComparison.Ordinal)
            .Replace("__PREVIOUS__", previousUpdateId?.ToString("N") ?? "", StringComparison.Ordinal);
    }

    private const string MaintenanceBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
[ ! -e "$fence" ] && [ ! -L "$fence" ] || report fenced
action='__ACTION__'
started="$workspace/maintenance-$action-started-__OP__"
finished="$workspace/maintenance-$action-finished-__OP__"
rejected="$workspace/maintenance-$action-rejected-__OP__"
reject() {
    [ '__OBSERVE__' = 0 ] || report not_observed
    [ ! -e "$started" ] && [ ! -L "$started" ] || report maintenance_unknown
    (set -C; printf 'v1\n' > "$rejected") && sync -f "$workspace" || report maintenance_unknown
    report incompatible_version
}
if [ -e "$rejected" ] || [ -L "$rejected" ]; then
    protected_file "$rejected" && [ "$(stat -c '%s' -- "$rejected")" = 3 ] && [ "$(head -c 4 -- "$rejected")" = v1 ] || report maintenance_unknown
    report incompatible_version
fi
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
if [ '__REQUIRE_GATE__' = 1 ] && [ '__OBSERVE__' = 0 ]; then
    gate=dunckops-maintenance-__BINDING__-__OP__
    [ "$(docker_local inspect --format '{{.State.Running}}|{{index .Config.Labels "dunckops.maintenance.kind"}}|{{index .Config.Labels "dunckops.maintenance.instance"}}|{{index .Config.Labels "dunckops.maintenance.operation"}}' "$gate" 2>/dev/null)" = 'false|gate|__AGENT_D__|__OP__' ] || report unavailable
    if docker_local inspect "$gate-released" >/dev/null 2>&1; then report unavailable; fi
fi
container=dunckops-remote-agent-__BINDING__
begin() {
    [ '__OBSERVE__' = 0 ] || report not_observed
    [ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$finished" ] && [ ! -L "$finished" ] || report maintenance_unknown
    (set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || report maintenance_unknown
}
complete() {
    (set -C; printf 'v1\n' > "$finished") && sync -f "$workspace" || report maintenance_unknown
}
terminal() {
    for p in "$started" "$finished"; do
        protected_file "$p" && [ "$(stat -c '%s' -- "$p")" = 3 ] && [ "$(head -c 4 -- "$p")" = v1 ] || return 1
    done
}
observing_started() {
    [ '__OBSERVE__' = 1 ] && protected_file "$started" && [ "$(stat -c '%s' -- "$started")" = 3 ] &&
        [ "$(head -c 4 -- "$started")" = v1 ] && [ ! -e "$finished" ] && [ ! -L "$finished" ]
}
container_owned() {
    [ "$(docker_local inspect --format '{{.HostConfig.NetworkMode}}|{{.HostConfig.RestartPolicy.Name}}|{{index .Config.Labels "dunckops.remote-agent-binding"}}|{{index .Config.Labels "dunckops.remote-agent-attempt"}}' "$container" 2>/dev/null)" = 'host|unless-stopped|__BINDING__|__ATTEMPT__' ] || return 1
    local environment mounts value
    environment=$(docker_local inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$container" 2>/dev/null) || return 1
    for value in 'AGENT_INSTANCE_ID=__AGENT_D__' 'AGENT_KEY_FILE=/run/dunckops-agent/agent-key' 'DOCKER_AGENT_BIND_ADDRESS=127.0.0.1' 'AGENT_IDENTITY_CHALLENGE_ENABLED=true' 'PORT=8080'; do
        [ "$(printf '%s\n' "$environment" | grep -Fxc -- "$value")" = 1 ] || return 1
    done
    if printf '%s\n' "$environment" | grep -q '^AGENT_KEY='; then return 1; fi
    mounts=$(docker_local inspect --format '{{range .Mounts}}{{.Source}}|{{.Destination}}|{{.RW}}{{println}}{{end}}' "$container" 2>/dev/null) || return 1
    case "$(printf '%s\n' "$mounts" | grep -c .)" in
        2) ;;
        3) [ "$(docker_local inspect --format '{{range .Mounts}}{{if eq .Destination "/backups"}}{{.Type}}|{{.Name}}|{{.RW}}{{end}}{{end}}' "$container" 2>/dev/null)" = 'volume|dunckops-local-backups|false' ] || return 1 ;;
        *) return 1 ;;
    esac
    printf '%s\n' "$mounts" | grep -Fxq '/var/run/docker.sock|/var/run/docker.sock|false' || return 1
    printf '%s\n' "$mounts" | grep -Fxq "$workspace/agent-key|/run/dunckops-agent/agent-key|false"
}
if [ "$action" = ssh_add ] || [ "$action" = ssh_retire ] || [ "$action" = ssh_restore ]; then
    command -v python3 >/dev/null 2>&1 || report unavailable
    IFS= read -r old_public && IFS= read -r new_public || report unavailable
    [[ "$old_public" =~ ^ssh-rsa\ [A-Za-z0-9+/=]{100,8192}$ ]] && [[ "$new_public" =~ ^ssh-rsa\ [A-Za-z0-9+/=]{100,8192}$ ]] || report unavailable
    [ "$old_public" != "$new_public" ] || [ "$action" = ssh_restore ] || report unavailable
    # The helper anchors all paths with O_NOFOLLOW and only changes exact product key lines.
    keyfile() {
        printf '%s\n%s\n' "$old_public" "$new_public" | python3 -c '
import os,sys,stat,pwd,fcntl
old,new=sys.stdin.buffer.read().splitlines(); mode=sys.argv[1]
u=pwd.getpwnam("db-pitr-agent")
fd=os.open("/home",os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW)
for part in ("db-pitr-agent",".ssh"):
 n=os.open(part,os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW,dir_fd=fd);os.close(fd);fd=n
 s=os.fstat(fd);assert s.st_uid==u.pw_uid and stat.S_IMODE(s.st_mode)&0o022==0
f=os.open("authorized_keys",os.O_RDONLY|os.O_NOFOLLOW,dir_fd=fd)
s=os.fstat(f);assert stat.S_ISREG(s.st_mode) and s.st_nlink==1 and s.st_uid==u.pw_uid and stat.S_IMODE(s.st_mode)==0o600
with os.fdopen(f,"rb") as stream: data=stream.read(1048577)
assert len(data)<=1048576
rows=data.splitlines(keepends=True); exact=lambda v: sum(r.rstrip(b"\r\n")==v for r in rows)
if mode=="check_restore": assert exact(new)==1
elif mode=="check_add": assert exact(old)==1 and exact(new)==1
elif mode=="check_retire": assert exact(old)==0 and exact(new)==1
else:
 if mode=="restore":
  assert exact(new) in (0,1)
  if exact(new)==1:sys.exit(0)
  result=data+(b"" if not data or data.endswith(b"\n") else b"\n")+new+b"\n"
 elif mode=="add":
  assert exact(old)==1
  assert exact(new)==0;result=data+(b"" if not data or data.endswith(b"\n") else b"\n")+new+b"\n"
 else:
   assert mode=="retire" and exact(new)==1 and exact(old)==1;result=b"".join(r for r in rows if r.rstrip(b"\r\n")!=old)
 name=".dunckops-__OP__-"+mode
 tmp=os.open(name,os.O_WRONLY|os.O_CREAT|os.O_EXCL|os.O_NOFOLLOW,0o600,dir_fd=fd)
 with os.fdopen(tmp,"wb") as out:
  out.write(result);out.flush();os.fchown(out.fileno(),u.pw_uid,u.pw_gid);os.fsync(out.fileno())
 os.replace(name,"authorized_keys",src_dir_fd=fd,dst_dir_fd=fd);os.fsync(fd)
os.close(fd)
' "$1" >/dev/null 2>&1
    }
    phase=add; [ "$action" = ssh_retire ] && phase=retire
    [ "$action" = ssh_restore ] && phase=restore
    if terminal; then keyfile "check_$phase" && report maintenance_verified; report maintenance_unknown; fi
    if observing_started; then keyfile "check_$phase" && report maintenance_verified; report maintenance_unknown; fi
    begin
    keyfile "$phase" || report maintenance_unknown
    complete
    keyfile "check_$phase" && report maintenance_verified
    report maintenance_unknown
fi
if [ "$action" = uninstall ]; then
    if terminal; then
        if docker_local inspect "$container" >/dev/null 2>&1; then report maintenance_unknown; fi
        docker_local info >/dev/null 2>&1 || report unavailable
        report maintenance_verified
    fi
    container_owned || report unavailable
    begin
    docker_local stop --time 30 "$container" >/dev/null 2>&1 || report maintenance_unknown
    docker_local rm "$container" >/dev/null 2>&1 || report maintenance_unknown
    complete
    report maintenance_verified
fi
if [ "$action" = rotate_agent ]; then
    IFS= read -r key || report unavailable
    [[ "$key" =~ ^[A-Za-z0-9+/]{43}=$ ]] || { unset key; report unavailable; }
    credential="$workspace/agent-key"
    protected_file "$credential" && [ "$(stat -c '%s' -- "$credential")" = 44 ] || { unset key; report unavailable; }
    container_owned || { unset key; report unavailable; }
    if terminal || observing_started; then
        [ "$(head -c 45 -- "$credential")" = "$key" ] && [ "$(docker_local inspect --format '{{.State.Running}}' "$container" 2>/dev/null)" = true ] || { unset key; report maintenance_unknown; }
        unset key; report maintenance_verified
    fi
    begin
    docker_local stop --time 30 "$container" >/dev/null 2>&1 || { unset key; report maintenance_unknown; }
    # Preserve the inode because this file is bind-mounted. The old encrypted value is retained in the catalog.
    printf '%s' "$key" > "$credential" && sync -f "$credential" || { unset key; report maintenance_unknown; }
    unset key
    docker_local start "$container" >/dev/null 2>&1 || report maintenance_unknown
    complete
    report maintenance_verified
fi
# Agent-only update. Preserve the previous container (stopped/renamed), image and all control records.
image='__IMAGE__'
expected_image=$(docker_local image inspect --format '{{.Id}}' "$image" 2>/dev/null) || report unavailable
[ "$(docker_local image inspect --format '{{index .Config.Labels "org.opencontainers.image.version"}}' "$image" 2>/dev/null)" = '__VERSION__' ] || report unavailable
case "$(uname -m)" in x86_64) arch=amd64 ;; aarch64) arch=arm64 ;; *) report unavailable ;; esac
[ "$(docker_local image inspect --format '{{.Os}}|{{.Architecture}}' "$image" 2>/dev/null)" = "linux|$arch" ] || report unavailable
if terminal; then
    container_owned && [ "$(docker_local inspect --format '{{.Image}}|{{.State.Running}}' "$container" 2>/dev/null)" = "$expected_image|true" ] && report maintenance_verified
    report maintenance_unknown
fi
if observing_started; then
    container_owned && [ "$(docker_local inspect --format '{{.Image}}|{{.State.Running}}' "$container" 2>/dev/null)" = "$expected_image|true" ] || report maintenance_unknown
    current_container="$container"
    container="$container-previous-__OP__"
    [ "$action" != rollback ] || container="$current_container-rollback-from-__OP__"
    container_owned && [ "$(docker_local inspect --format '{{.State.Running}}' "$container" 2>/dev/null)" = false ] || report maintenance_unknown
    report maintenance_verified
fi
[ "$(docker_local image inspect --format '{{index .Config.Labels "io.dunckops.agent-maintenance-protocol"}}' "$image" 2>/dev/null)" = 1 ] || reject
if [ "$action" = rollback ]; then
    current_container="$container"
    container="$container-previous-__PREVIOUS__"
    container_owned || reject
    # Compatibility is not approval: require the immutable image pinned in this rollback plan.
    [ "$(docker_local inspect --format '{{.Image}}|{{.State.Running}}' "$container" 2>/dev/null)" = "$expected_image|false" ] || reject
    prior_env=$(docker_local inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$container" 2>/dev/null) || reject
    [ "$(printf '%s\n' "$prior_env" | grep -Fxc 'AGENT_BINDING_ID=__BINDING__')" = 1 ] || reject
    [ "$(printf '%s\n' "$prior_env" | grep -c '^DUNCKOPS_VERSION=')" = 1 ] || reject
    printf '%s\n' "$prior_env" | grep -Fxq 'DUNCKOPS_VERSION=__VERSION__' || reject
    prior="$container"; container="$current_container"
    container_owned || report unavailable
    retired="$container-rollback-from-__OP__"
    if docker_local inspect "$retired" >/dev/null 2>&1; then report unavailable; fi
    begin
    docker_local stop --time 30 "$container" >/dev/null 2>&1 || report maintenance_unknown
    docker_local rename "$container" "$retired" >/dev/null 2>&1 || report maintenance_unknown
    docker_local rename "$prior" "$container" >/dev/null 2>&1 || report maintenance_unknown
    docker_local start "$container" >/dev/null 2>&1 || report maintenance_unknown
    complete
    report maintenance_verified
fi
container_owned || report unavailable
current=$(docker_local inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$container" 2>/dev/null | sed -n 's/^DUNCKOPS_VERSION=//p')
[[ "$current" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] && [ "$current" != '__VERSION__' ] || reject
[ "$(printf '%s\n%s\n' "$current" '__VERSION__' | sort -V | head -n 1)" = "$current" ] || reject
previous="$container-previous-__OP__"
if docker_local inspect "$previous" >/dev/null 2>&1; then report unavailable; fi
begin
docker_local stop --time 30 "$container" >/dev/null 2>&1 || report maintenance_unknown
docker_local rename "$container" "$previous" >/dev/null 2>&1 || report maintenance_unknown
docker_local run --detach --pull=never --network=host --restart=unless-stopped \
    --name "$container" \
    --label 'dunckops.remote-agent-binding=__BINDING__' \
    --label 'dunckops.remote-agent-attempt=__ATTEMPT__' \
    --mount "type=bind,source=$workspace/agent-key,target=/run/dunckops-agent/agent-key,readonly" \
    --mount 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock,readonly' \
    --mount 'type=volume,source=dunckops-local-backups,target=/backups,readonly' \
    --env AGENT_KEY_FILE=/run/dunckops-agent/agent-key \
    --env AGENT_IDENTITY_CHALLENGE_ENABLED=true --env AGENT_INSTANCE_ID=__AGENT_D__ \
    --env AGENT_BINDING_ID=__BINDING__ \
    --env ASPNETCORE_ENVIRONMENT=Production --env DUNCKOPS_VERSION='__VERSION__' \
    --env PORT=8080 --env DOCKER_AGENT_BIND_ADDRESS=127.0.0.1 "$image" >/dev/null 2>&1 || report maintenance_unknown
complete
report maintenance_verified
""";
}
