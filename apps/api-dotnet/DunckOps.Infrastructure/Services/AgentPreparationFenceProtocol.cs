using System.Text.RegularExpressions;

namespace DunckOps.Infrastructure.Services;

// Root-owned preparation and maintenance protocols. All dispatchers share the lock and durable evidence.
// A fence or a timeout alone never proves that a remote process or Docker operation stopped.
internal static partial class AgentPreparationFenceProtocol
{
    public static string Initialize(Guid bindingId, Guid agentInstanceId) => Build(bindingId, agentInstanceId, Guid.Empty, InitializeBody);
    public static string Fence(Guid bindingId, Guid agentInstanceId, Guid attemptId) => Build(bindingId, agentInstanceId, attemptId, FenceBody);
    public static string Recover(Guid bindingId, Guid agentInstanceId, Guid attemptId, Guid nextExecutionId)
    {
        if (nextExecutionId == Guid.Empty || nextExecutionId == attemptId) throw new ArgumentException("Invalid recovery identity.");
        return Build(bindingId, agentInstanceId, attemptId, RecoverBody)
            .Replace("__NEXT__", nextExecutionId.ToString("N"), StringComparison.Ordinal);
    }
    public static string StageCredential(Guid bindingId, Guid agentInstanceId, Guid attemptId) =>
        Build(bindingId, agentInstanceId, attemptId, StageCredentialBody);

    public static string InstallRuntime(Guid bindingId, Guid agentId, Guid attemptId) =>
        Build(bindingId, agentId, attemptId, InitializeBody.Replace("report ready", "", StringComparison.Ordinal) + RuntimeInstallBody);

    private const string RuntimeInstallBody = """
started="$workspace/runtime-started-__ATTEMPT__"
finished="$workspace/runtime-finished-__ATTEMPT__"
[ ! -e "$fence" ] && [ ! -L "$fence" ] || report unknown
[ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$finished" ] && [ ! -L "$finished" ] || report unknown
# Do not repair an existing Docker installation or overwrite administrator configuration.
command -v docker >/dev/null 2>&1 && report unsupported
for runtime in containerd runc podman; do command -v "$runtime" >/dev/null 2>&1 && report unsupported; done
command -v apt-get >/dev/null 2>&1 && command -v systemctl >/dev/null 2>&1 && command -v usermod >/dev/null 2>&1 || report unsupported
grep -Fxq 'ID=ubuntu' /etc/os-release && grep -Fxq 'VERSION_ID="24.04"' /etc/os-release || report unsupported
[ ! -e /etc/docker ] && [ ! -L /etc/docker ] || report unsupported
getent passwd db-pitr-agent >/dev/null 2>&1 || report unsupported
(set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || report unknown
mkdir -m 755 /etc/docker || report unknown
# Explicit initial Docker configuration: do not alter host firewall/forwarding or create a default bridge.
(set -C; printf '%s\n' '{"iptables":false,"ip6tables":false,"bridge":"none","ip-forward":false,"ip-masq":false}' > /etc/docker/daemon.json) || report unknown
sync -f /etc/docker/daemon.json && sync -f /etc/docker || report unknown
export DEBIAN_FRONTEND=noninteractive
export NEEDRESTART_MODE=l
apt-get update >/dev/null 2>&1 || report unknown
simulation=$(apt-get -s --no-install-recommends install docker.io 2>/dev/null) || report unknown
if printf '%s\n' "$simulation" | grep -Eq '^(Remv |Inst [^ ]+ \[)'; then report unknown; fi
apt-get install -y --no-install-recommends --no-upgrade --no-remove docker.io >/dev/null 2>&1 || report unknown
usermod -aG docker db-pitr-agent >/dev/null 2>&1 || report unknown
systemctl enable --now docker >/dev/null 2>&1 || report unknown
env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker info >/dev/null 2>&1 || report unknown
(set -C; printf 'v1\n' > "$finished") && sync -f "$workspace" || report unknown
report installed
""";

    public static string PrepareImage(Guid bindingId, Guid agentId, Guid operationId, string image, string version, bool allowDownload, bool observeOnly = false)
    {
        // Reuse the immutable-image and strict-version validation; no arbitrary image or shell input.
        _ = LaunchAgent(bindingId, agentId, operationId, image, version);
        return Build(bindingId, agentId, operationId, PrepareImageBody)
            .Replace("__IMAGE__", image, StringComparison.Ordinal).Replace("__VERSION__", version, StringComparison.Ordinal)
            .Replace("__OBSERVE_ONLY__", observeOnly ? "1" : "0", StringComparison.Ordinal)
            .Replace("__ALLOW_PULL__", allowDownload && image.StartsWith("ghcr.io/", StringComparison.Ordinal) ? "1" : "0", StringComparison.Ordinal);
    }

    public static string ObservePreparation(Guid bindingId, Guid agentId, Guid attemptId, string? image, string? version)
    {
        if (image != null || version != null) _ = LaunchAgent(bindingId, agentId, attemptId, image!, version!);
        return Build(bindingId, agentId, attemptId, ObservePreparationBody)
            .Replace("__IMAGE__", image ?? "", StringComparison.Ordinal).Replace("__VERSION__", version ?? "", StringComparison.Ordinal)
            .Replace("__AGENT_D__", agentId.ToString("D"), StringComparison.Ordinal);
    }

    public static string ReconcileLedger(Guid bindingId, Guid agentId, Guid attemptId, DateTime completedAtUtc,
        DateTime observedAtUtc, bool observeOnly)
    {
        if (completedAtUtc.Kind != DateTimeKind.Utc || observedAtUtc.Kind != DateTimeKind.Utc || completedAtUtc > observedAtUtc)
            throw new ArgumentException("Invalid preparation review evidence.");
        return Build(bindingId, agentId, attemptId, ReconcileLedgerBody)
            .Replace("__COMPLETED__", new DateTimeOffset(completedAtUtc).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__OBSERVED__", new DateTimeOffset(observedAtUtc).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__OBSERVE_ONLY__", observeOnly ? "1" : "0", StringComparison.Ordinal);
    }

    // A digest pins bytes but does not establish provenance. Callers verify explicit approval separately.
    public static string LaunchAgent(Guid bindingId, Guid agentInstanceId, Guid attemptId, string image, string version)
    {
        if (image is null || !Regex.IsMatch(image,
                @"\A(?:ghcr\.io/[a-z0-9][a-z0-9-]{0,38}/dunckops-docker-agent@)?sha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant) ||
            version is null || version.Length > 32 || !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant) ||
            !Version.TryParse(version, out _))
            throw new ArgumentException("Invalid agent release identity.");
        return Build(bindingId, agentInstanceId, attemptId, LaunchAgentBody)
            .Replace("__IMAGE__", image, StringComparison.Ordinal)
            .Replace("__VERSION__", version, StringComparison.Ordinal)
            .Replace("__AGENT_D__", agentInstanceId.ToString("D"), StringComparison.Ordinal);
    }

    private static string Build(Guid bindingId, Guid agentInstanceId, Guid attemptId, string body)
    {
        if (bindingId == Guid.Empty || agentInstanceId == Guid.Empty || (body != InitializeBody && attemptId == Guid.Empty))
            throw new ArgumentException("Invalid agent preparation identity.");
        return (Header + body).Replace("__BINDING__", bindingId.ToString("N"), StringComparison.Ordinal)
            .Replace("__AGENT__", agentInstanceId.ToString("N"), StringComparison.Ordinal)
            .Replace("__ATTEMPT__", attemptId.ToString("N"), StringComparison.Ordinal);
    }

    private const string Header = """
#!/bin/bash
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
export LC_ALL=C
umask 077
workspace=/var/lib/dunckops-agent-preparation-v1
owner='__BINDING__:__AGENT__'
fence="$workspace/fenced-__ATTEMPT__"

report() { printf '%s' "$1"; exit 0; }
protected_file() {
    [ -f "$1" ] && [ ! -L "$1" ] && [ "$(stat -c '%u:%a:%h' -- "$1" 2>/dev/null)" = '0:600:1' ]
}
supported_filesystem() {
    case "$(stat -f -c '%T' -- "$1" 2>/dev/null)" in
        'ext2/ext3'|xfs|btrfs) return 0 ;;
        *) return 1 ;;
    esac
}
preconditions() {
    local parent mode
    [ "$(id -u)" = 0 ] || return 1
    for tool in flock stat sync head; do command -v "$tool" >/dev/null 2>&1 || return 1; done
    for parent in /var /var/lib; do
        [ -d "$parent" ] && [ ! -L "$parent" ] && [ "$(stat -c '%u' -- "$parent" 2>/dev/null)" = 0 ] || return 1
        mode=$(stat -c '%a' -- "$parent" 2>/dev/null) || return 1
        [[ "$mode" =~ ^[0-7]{3,4}$ ]] && (( (8#$mode & 0022) == 0 )) || return 1
    done
    supported_filesystem /var/lib
}
validate_workspace() {
    [ -d "$workspace" ] && [ ! -L "$workspace" ] && [ "$(stat -c '%u:%a' -- "$workspace" 2>/dev/null)" = '0:700' ] || return 1
    supported_filesystem "$workspace" || return 1
    protected_file "$workspace/owner" && protected_file "$workspace/lock" || return 1
    [ "$(stat -c '%s' -- "$workspace/owner" 2>/dev/null)" = 66 ] || return 1
    [ "$(head -c 67 -- "$workspace/owner")" = "$owner" ]
}
lock_workspace() {
    exec 9< "$workspace/lock" || return 1
    flock -n 9
}

""";

    private const string InitializeBody = """
preconditions || report unavailable
if [ ! -e "$workspace" ] && [ ! -L "$workspace" ]; then
    if mkdir -m 700 -- "$workspace" 2>/dev/null; then
        (set -C; printf '%s\n' "$owner" > "$workspace/owner") || report unavailable
        (set -C; : > "$workspace/lock") || report unavailable
        sync -f "$workspace" && sync -f /var/lib || report unavailable
    fi
fi
validate_workspace || report ownership_conflict
lock_workspace || report busy
report ready
""";

    private const string PrepareImageBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
image='__IMAGE__'
image_valid() {
    local arch
    case "$(uname -m)" in x86_64) arch=amd64 ;; aarch64) arch=arm64 ;; *) return 1 ;; esac
    [ "$(docker_local image inspect --format '{{.Os}}|{{.Architecture}}' "$image" 2>/dev/null)" = "linux|$arch" ] || return 1
    [ "$(docker_local image inspect --format '{{index .Config.Labels "org.opencontainers.image.version"}}' "$image" 2>/dev/null)" = '__VERSION__' ]
}
started="$workspace/image-started-__ATTEMPT__"
finished="$workspace/image-finished-__ATTEMPT__"
checked="$workspace/image-checked-__ATTEMPT__"
rejected="$workspace/image-rejected-__ATTEMPT__"
if [ -e "$rejected" ] || [ -L "$rejected" ]; then
    protected_file "$rejected" && [ "$(stat -c '%s' -- "$rejected")" = 3 ] && [ "$(head -c 4 -- "$rejected")" = v1 ] || report image_unknown
    report image_rejected
fi
if [ -e "$checked" ] || [ -L "$checked" ]; then
    protected_file "$checked" && [ "$(stat -c '%s' -- "$checked")" = 3 ] && [ "$(head -c 4 -- "$checked")" = v1 ] || report image_unknown
    image_valid && report image_ready
    report image_unknown
fi
if [ -e "$started" ] || [ -L "$started" ] || [ -e "$finished" ] || [ -L "$finished" ]; then
    for p in "$started" "$finished"; do
        protected_file "$p" && [ "$(stat -c '%s' -- "$p")" = 3 ] && [ "$(head -c 4 -- "$p")" = v1 ] || report image_unknown
    done
    image_valid && report image_ready
    report image_unknown
fi
[ '__OBSERVE_ONLY__' = 0 ] || report image_not_observed
if image_valid; then
    (set -C; printf 'v1\n' > "$checked") && sync -f "$workspace" || report image_unknown
    report image_ready
fi
if [ '__ALLOW_PULL__' != 1 ]; then
    (set -C; printf 'v1\n' > "$rejected") && sync -f "$workspace" || report image_unknown
    report image_unavailable
fi
[ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$finished" ] && [ ! -L "$finished" ] || report image_unknown
(set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || report image_unknown
# This may continue after SSH disconnects; never repeat an unconfirmed pull operation.
docker_local pull "$image" >/dev/null 2>&1 || report image_unknown
image_valid || report image_unknown
(set -C; printf 'v1\n' > "$finished") && sync -f "$workspace" || report image_unknown
report image_ready
""";

    // Observation only: no markers, fences, file writes, Docker start or cleanup.
    private const string ObservePreparationBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
[ ! -e "$fence" ] && [ ! -L "$fence" ] || report fenced
credential="$workspace/agent-key"
if [ ! -e "$credential" ] && [ ! -L "$credential" ]; then
    if [ -e "$workspace/runtime-started-__ATTEMPT__" ] || [ -L "$workspace/runtime-started-__ATTEMPT__" ]; then
        for p in "$workspace/runtime-started-__ATTEMPT__" "$workspace/runtime-finished-__ATTEMPT__"; do
            protected_file "$p" && [ "$(stat -c '%s' -- "$p")" = 3 ] && [ "$(head -c 4 -- "$p")" = v1 ] || report unavailable
        done
        env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker info >/dev/null 2>&1 || report unavailable
        report runtime_observed
    fi
    for resource in credential-started credential-staged agent-started agent-launched; do
        [ ! -e "$workspace/$resource-__ATTEMPT__" ] && [ ! -L "$workspace/$resource-__ATTEMPT__" ] || report unavailable
    done
    report ledger_observed
fi
protected_file "$credential" && [ "$(stat -c '%s' -- "$credential")" = 44 ] || report unavailable
IFS= read -r expected || report unavailable
[[ "$expected" =~ ^[A-Za-z0-9+/]{43}=$ ]] || { unset expected; report unavailable; }
[ "$(head -c 45 -- "$credential")" = "$expected" ] || { unset expected; report unavailable; }
unset expected
for resource in credential-started credential-staged; do
    p="$workspace/$resource-__ATTEMPT__"
    protected_file "$p" && [ "$(stat -c '%s' -- "$p")" = 3 ] && [ "$(head -c 4 -- "$p")" = v1 ] || report unavailable
done
started="$workspace/agent-started-__ATTEMPT__"
launched="$workspace/agent-launched-__ATTEMPT__"
if [ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$launched" ] && [ ! -L "$launched" ]; then report credential_observed; fi
protected_file "$started" && [ "$(stat -c '%s' -- "$started")" = 3 ] && [ "$(head -c 4 -- "$started")" = v1 ] || report unavailable
if [ -e "$launched" ] || [ -L "$launched" ]; then
    protected_file "$launched" && [ "$(stat -c '%s' -- "$launched")" = 3 ] && [ "$(head -c 4 -- "$launched")" = v1 ] || report unavailable
fi
[ -n '__IMAGE__' ] && [ -n '__VERSION__' ] || report unavailable
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
container=dunckops-remote-agent-__BINDING__
expected_image=$(docker_local image inspect --format '{{.Id}}' '__IMAGE__' 2>/dev/null) || report unavailable
observed=$(docker_local inspect --format '{{.Image}}|{{.State.Running}}|{{.HostConfig.NetworkMode}}|{{.HostConfig.RestartPolicy.Name}}|{{index .Config.Labels "dunckops.remote-agent-binding"}}|{{index .Config.Labels "dunckops.remote-agent-attempt"}}' "$container" 2>/dev/null) || report unavailable
[ "$observed" = "$expected_image|true|host|unless-stopped|__BINDING__|__ATTEMPT__" ] || report unavailable
environment=$(docker_local inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$container" 2>/dev/null) || report unavailable
for value in 'AGENT_INSTANCE_ID=__AGENT_D__' 'AGENT_KEY_FILE=/run/dunckops-agent/agent-key' 'DOCKER_AGENT_BIND_ADDRESS=127.0.0.1' 'AGENT_IDENTITY_CHALLENGE_ENABLED=true' 'DUNCKOPS_VERSION=__VERSION__' 'PORT=8080'; do
    [ "$(printf '%s\n' "$environment" | grep -Fxc -- "$value")" = 1 ] || report unavailable
done
if printf '%s\n' "$environment" | grep -q '^AGENT_KEY='; then report unavailable; fi
mounts=$(docker_local inspect --format '{{range .Mounts}}{{.Source}}|{{.Destination}}|{{.RW}}{{println}}{{end}}' "$container" 2>/dev/null) || report unavailable
case "$(printf '%s\n' "$mounts" | grep -c .)" in
    2) ;;
    3) [ "$(docker_local inspect --format '{{range .Mounts}}{{if eq .Destination "/backups"}}{{.Type}}|{{.Name}}|{{.RW}}{{end}}{{end}}' "$container" 2>/dev/null)" = 'volume|dunckops-local-backups|false' ] || report unavailable ;;
    *) report unavailable ;;
esac
printf '%s\n' "$mounts" | grep -Fxq '/var/run/docker.sock|/var/run/docker.sock|false' || report unavailable
printf '%s\n' "$mounts" | grep -Fxq "$workspace/agent-key|/run/dunckops-agent/agent-key|false" || report unavailable
report launch_observed
""";

    private const string FenceBody = """
preconditions || report unavailable
# Missing or incomplete ledger is never evidence that a delayed command cannot start.
validate_workspace || report unavailable
lock_workspace || report busy
if [ -e "$fence" ] || [ -L "$fence" ]; then
    protected_file "$fence" && [ "$(stat -c '%s' -- "$fence" 2>/dev/null)" = 3 ] &&
        [ "$(head -c 4 -- "$fence")" = v1 ] || report unavailable
    sync -f "$workspace" || report unavailable
else
    (set -C; printf 'v1\n' > "$fence") && sync -f "$workspace" || report unavailable
fi
# A fence alone never proves that a remote process or Docker operation has terminated.
report fenced_unverified
""";

    // Complete the same ledger only after a terminal controller receipt AND a
    // later target reboot exclude an old SSH command. Existing resources are
    // never overwritten. Observation mode never creates a file or a fence.
    private const string ReconcileLedgerBody = """
preconditions || report unavailable
if [ ! -e "$workspace" ] && [ ! -L "$workspace" ]; then
    [ '__OBSERVE_ONLY__' = 0 ] || report unavailable
    boot=''
    while read -r field value rest; do
        if [ "$field" = btime ]; then boot="$value"; break; fi
    done < /proc/stat
    [[ "$boot" =~ ^[0-9]{1,12}$ ]] || report unavailable
    now=$(date -u +%s) || report unavailable
    [[ "$now" =~ ^[0-9]{1,12}$ ]] || report unavailable
    # Bound clock skew and require a clear boot-after-terminal margin.
    (( boot > __COMPLETED__ + 120 && boot <= now && now >= __OBSERVED__ - 120 && now <= __OBSERVED__ + 120 )) || report unavailable
    if mkdir -m 700 -- "$workspace" 2>/dev/null; then
        (set -C; printf '%s\n' "$owner" > "$workspace/owner") || report unavailable
        (set -C; : > "$workspace/lock") || report unavailable
        sync -f "$workspace" && sync -f /var/lib || report unavailable
    fi
fi
validate_workspace || report unavailable
lock_workspace || report busy
# A later stage or an old fence requires its own proof; never reinterpret it.
for resource in "$fence" "$workspace/agent-key" "$workspace/credential-started-__ATTEMPT__" "$workspace/credential-staged-__ATTEMPT__" "$workspace/agent-started-__ATTEMPT__" "$workspace/agent-launched-__ATTEMPT__"; do
    [ ! -e "$resource" ] && [ ! -L "$resource" ] || report unavailable
done
report ready
""";

    // A launch writes and syncs started before contacting Docker, while holding this lock.
    // Thus an absent started marker PLUS a durable fence under that same lock excludes
    // both an already-dispatched Docker request and any delayed launch of this execution.
    private const string RecoverBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
started="$workspace/agent-started-__ATTEMPT__"
launched="$workspace/agent-launched-__ATTEMPT__"
staged="$workspace/credential-staged-__ATTEMPT__"
credential="$workspace/agent-key"
protected_file "$staged" && [ "$(stat -c '%s' -- "$staged")" = 3 ] && [ "$(head -c 4 -- "$staged")" = v1 ] || report unavailable
protected_file "$credential" && [ "$(stat -c '%s' -- "$credential")" = 44 ] || report unavailable
# Never recover a possibly dispatched operation, even if Docker reports no container.
[ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$launched" ] && [ ! -L "$launched" ] || report unavailable
command -v docker >/dev/null 2>&1 && command -v ss >/dev/null 2>&1 || report unavailable
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
existing=$(docker_local ps --all --filter 'name=^/dunckops-remote-agent-__BINDING__$' --format '{{.Names}}' 2>/dev/null) || report unavailable
[ -z "$existing" ] || report unavailable
listeners=$(ss -H -ltn 'sport = :8080' 2>/dev/null) || report unavailable
[ -z "$listeners" ] || report unavailable
if [ -e "$fence" ] || [ -L "$fence" ]; then
  protected_file "$fence" && [ "$(stat -c '%s' -- "$fence")" = 3 ] && [ "$(head -c 4 -- "$fence")" = v1 ] || report unavailable
else
  (set -C; printf 'v1\n' > "$fence") || report unavailable
fi
sync -f "$fence" && sync -f "$workspace" || report unavailable
next="$workspace/credential-staged-__NEXT__"
[ ! -e "$workspace/fenced-__NEXT__" ] && [ ! -L "$workspace/fenced-__NEXT__" ] || report unavailable
[ ! -e "$workspace/agent-started-__NEXT__" ] && [ ! -L "$workspace/agent-started-__NEXT__" ] || report unavailable
[ ! -e "$workspace/agent-launched-__NEXT__" ] && [ ! -L "$workspace/agent-launched-__NEXT__" ] || report unavailable
if [ -e "$next" ] || [ -L "$next" ]; then
  protected_file "$next" && [ "$(stat -c '%s' -- "$next")" = 3 ] && [ "$(head -c 4 -- "$next")" = v1 ] || report unavailable
else
  (set -C; printf 'v1\n' > "$next") || report unavailable
fi
sync -f "$next" && sync -f "$workspace" || report unavailable
report recovered_unstarted
""";

    // The credential is supplied over SSH stdin, not interpolated into the command or script.
    // Never remove preexisting files, including after partial failure.
    private const string StageCredentialBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
[ ! -e "$fence" ] && [ ! -L "$fence" ] || report fenced
started="$workspace/credential-started-__ATTEMPT__"
finished="$workspace/credential-staged-__ATTEMPT__"
credential="$workspace/agent-key"
[ ! -e "$started" ] && [ ! -L "$started" ] || report already_started
[ ! -e "$finished" ] && [ ! -L "$finished" ] || report already_started
[ ! -e "$credential" ] && [ ! -L "$credential" ] || report resource_conflict
IFS= read -r key || report invalid_input
[[ "$key" =~ ^[A-Za-z0-9+/]{43}=$ ]] || { unset key; report invalid_input; }
(set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || { unset key; report stage_unknown; }
(set -C; printf '%s' "$key" > "$credential") || { unset key; report stage_unknown; }
unset key
protected_file "$credential" && [ "$(stat -c '%s' -- "$credential" 2>/dev/null)" = 44 ] || report stage_unknown
sync -f "$credential" && sync -f "$workspace" || report stage_unknown
(set -C; printf 'v1\n' > "$finished") && sync -f "$workspace" || report stage_unknown
report staged
""";

    // No pull, replacement, cleanup or claim of health. Docker may continue after the SSH call fails.
    private const string LaunchAgentBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
[ ! -e "$fence" ] && [ ! -L "$fence" ] || report fenced
credential="$workspace/agent-key"
staged="$workspace/credential-staged-__ATTEMPT__"
started="$workspace/agent-started-__ATTEMPT__"
launched="$workspace/agent-launched-__ATTEMPT__"
container='dunckops-remote-agent-__BINDING__'
image='__IMAGE__'
version='__VERSION__'
protected_file "$credential" && [ "$(stat -c '%s' -- "$credential" 2>/dev/null)" = 44 ] || report unavailable
protected_file "$staged" && [ "$(stat -c '%s' -- "$staged" 2>/dev/null)" = 3 ] && [ "$(head -c 4 -- "$staged")" = v1 ] || report unavailable
[ ! -e "$started" ] && [ ! -L "$started" ] && [ ! -e "$launched" ] && [ ! -L "$launched" ] || report already_started
command -v docker >/dev/null 2>&1 && [ -S /var/run/docker.sock ] || report unavailable
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
docker_local info >/dev/null 2>&1 || report unavailable
image_version=$(docker_local image inspect --format '{{index .Config.Labels "org.opencontainers.image.version"}}' "$image" 2>/dev/null) || report image_unavailable
[ "$image_version" = "$version" ] || report image_unavailable
case "$(uname -m)" in x86_64) arch=amd64 ;; aarch64) arch=arm64 ;; *) report image_unavailable ;; esac
[ "$(docker_local image inspect --format '{{.Os}}|{{.Architecture}}' "$image" 2>/dev/null)" = "linux|$arch" ] || report image_unavailable
existing=$(docker_local ps --all --filter "name=^/${container}$" --format '{{.Names}}' 2>/dev/null) || report unavailable
[ -z "$existing" ] || report resource_conflict
if command -v ss >/dev/null 2>&1 && ss -H -ltn 'sport = :8080' 2>/dev/null | grep -q .; then report resource_conflict; fi
(set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || report launch_unknown
docker_local run --detach --pull=never --network=host --restart=unless-stopped \
    --name "$container" \
    --label 'dunckops.remote-agent-binding=__BINDING__' \
    --label 'dunckops.remote-agent-attempt=__ATTEMPT__' \
    --mount "type=bind,source=$workspace/agent-key,target=/run/dunckops-agent/agent-key,readonly" \
    --mount 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock,readonly' \
    --mount 'type=volume,source=dunckops-local-backups,target=/backups,readonly' \
    --env AGENT_KEY_FILE=/run/dunckops-agent/agent-key \
    --env AGENT_IDENTITY_CHALLENGE_ENABLED=true \
    --env AGENT_INSTANCE_ID=__AGENT_D__ \
    --env AGENT_BINDING_ID=__BINDING__ \
    --env ASPNETCORE_ENVIRONMENT=Production \
    --env DUNCKOPS_VERSION="$version" \
    --env PORT=8080 \
    --env DOCKER_AGENT_BIND_ADDRESS=127.0.0.1 \
    "$image" >/dev/null 2>&1 || report launch_unknown
(set -C; printf 'v1\n' > "$launched") && sync -f "$workspace" || report launch_unknown
report launched_unverified
""";
}
