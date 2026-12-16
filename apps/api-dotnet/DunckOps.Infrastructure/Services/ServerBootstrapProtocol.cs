using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DunckOps.Infrastructure.Services;

// Linux bootstrap protocol. All substitutions below are generated locally, not shell input.
internal static class ServerBootstrapProtocol
{
    public static bool IsValid(string publicKey, Guid operationId, Guid attemptId) =>
        operationId != Guid.Empty && attemptId != Guid.Empty && !string.IsNullOrWhiteSpace(publicKey) &&
        publicKey.Length <= 4096 && Regex.IsMatch(publicKey, @"\Assh-rsa [A-Za-z0-9+/]+={0,2}\z", RegexOptions.CultureInvariant);

    public static string Provision(string publicKey, Guid operationId, Guid attemptId) =>
        Substitute(Header + ProvisionBody, publicKey, operationId, attemptId);

    public static string Fence(string publicKey, Guid operationId, Guid attemptId) =>
        Substitute(Header + FenceBody, publicKey, operationId, attemptId);

    private static string Substitute(string template, string publicKey, Guid operationId, Guid attemptId)
    {
        if (!IsValid(publicKey, operationId, attemptId)) throw new ArgumentException("Invalid bootstrap identity.");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(publicKey))).ToLowerInvariant();
        return template.Replace("__OPERATION__", operationId.ToString("N"), StringComparison.Ordinal)
            .Replace("__ATTEMPT__", attemptId.ToString("N"), StringComparison.Ordinal)
            .Replace("__PROOF__", $"{operationId:D}:{attemptId:D}", StringComparison.Ordinal)
            .Replace("__KEY_HASH__", digest, StringComparison.Ordinal)
            .Replace("__PUBLIC_KEY__", publicKey, StringComparison.Ordinal);
    }

    private const string Header = """
#!/bin/bash
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
export LC_ALL=C
umask 077
workspace=/var/lib/dunckops-server-bootstrap-v1
owner='__OPERATION__:__KEY_HASH__'
started="$workspace/started-__ATTEMPT__"
finished="$workspace/finished-__ATTEMPT__"
fenced="$workspace/fenced-__ATTEMPT__"

# 0 = absent, 1 = existing resource, 2 = cannot establish absence.
clean_resources() {
    local code
    if getent passwd db-pitr-agent >/dev/null 2>&1; then return 1; else code=$?; fi
    [ "$code" -eq 2 ] || return 2
    if getent group db-pitr-agent >/dev/null 2>&1; then return 1; else code=$?; fi
    [ "$code" -eq 2 ] || return 2
    if [ -e /home/db-pitr-agent ] || [ -L /home/db-pitr-agent ]; then return 1; fi
    return 0
}

protected_file() {
    [ -f "$1" ] && [ ! -L "$1" ] && [ "$(stat -c '%u:%a:%h' -- "$1" 2>/dev/null)" = '0:600:1' ]
}

valid_marker() {
    protected_file "$1" && [ "$(stat -c '%s' -- "$1" 2>/dev/null)" = '3' ] && [ "$(head -c 4 -- "$1")" = 'v1' ]
}

boot_id() {
    local value
    value=$(head -c 37 /proc/sys/kernel/random/boot_id 2>/dev/null) || return 1
    [[ "$value" =~ ^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$ ]] || return 1
    printf '%s' "$value"
}

supported_filesystem() {
    # Do not rely on volatile, network, FUSE or container overlay filesystems for fences.
    case "$(stat -f -c '%T' -- "$1" 2>/dev/null)" in
        'ext2/ext3'|xfs|btrfs) return 0 ;;
        *) return 1 ;;
    esac
}

# 10 = not root, 11 = conflict, 12 = lock held, 13 = unavailable.
setup_workspace() {
    local parent mode code
    [ "$(id -u)" = 0 ] || return 10
    for tool in flock stat sync getent head; do command -v "$tool" >/dev/null 2>&1 || return 13; done
    for parent in /var /var/lib; do
        [ -d "$parent" ] && [ ! -L "$parent" ] && [ "$(stat -c '%u' -- "$parent" 2>/dev/null)" = 0 ] || return 13
        mode=$(stat -c '%a' -- "$parent" 2>/dev/null) || return 13
        [[ "$mode" =~ ^[0-7]{3,4}$ ]] && (( (8#$mode & 0022) == 0 )) || return 13
    done
    supported_filesystem /var/lib || return 13
    if [ ! -e "$workspace" ] && [ ! -L "$workspace" ]; then
        clean_resources; code=$?
        [ "$code" -eq 0 ] || { [ "$code" -eq 1 ] && return 11; return 13; }
        if mkdir -m 700 -- "$workspace" 2>/dev/null; then
            (set -C; printf '%s\n' "$owner" > "$workspace/owner") || return 13
            (set -C; : > "$workspace/lock") || return 13
            sync -f "$workspace" || return 13
        fi
    fi
    [ -d "$workspace" ] && [ ! -L "$workspace" ] && [ "$(stat -c '%u:%a' -- "$workspace" 2>/dev/null)" = '0:700' ] || return 11
    supported_filesystem "$workspace" || return 13
    protected_file "$workspace/owner" && protected_file "$workspace/lock" || return 11
    [ "$(stat -c '%s' -- "$workspace/owner" 2>/dev/null)" = 98 ] || return 11
    [ "$(head -c 99 -- "$workspace/owner")" = "$owner" ] || return 11
    exec 9< "$workspace/lock" || return 13
    flock -n 9 || return 12
    return 0
}

write_marker() {
    (set -C; printf '%s\n' "$2" > "$1") && sync -f "$workspace"
}

""";

    private const string ProvisionBody = """
# Checked before any change: a non-root user leaves nothing behind (exit 10 = definitely not started).
[ "$(id -u)" = 0 ] || exit 10
setup_workspace || exit 70
[ ! -e "$fenced" ] && [ ! -L "$fenced" ] || exit 75
[ ! -e "$started" ] && [ ! -L "$started" ] || exit 75
current_boot=$(boot_id) || exit 70
write_marker "$started" "v1:$current_boot" || exit 70

# No background work or EXIT trap: publish termination only after each command returns.
provision() {
    local record login uid gid home shell code
    clean_resources || return 1
    useradd -m -U -d /home/db-pitr-agent -s /bin/bash db-pitr-agent || return 1
    record=$(getent passwd db-pitr-agent) || return 1
    [[ "$record" != *$'\n'* ]] || return 1
    IFS=: read -r login _ uid gid _ home shell <<< "$record"
    [[ "$uid" =~ ^[0-9]+$ ]] && [ "$uid" != 0 ] && [ "$login" = db-pitr-agent ] &&
        [ "$home" = /home/db-pitr-agent ] && [ "$shell" = /bin/bash ] || return 1
    [ -d "$home" ] && [ ! -L "$home" ] && [ "$(stat -c '%u' -- "$home" 2>/dev/null)" = "$uid" ] || return 1
    usermod -L db-pitr-agent || return 1
    mkdir -p /home/db-pitr-agent/.ssh || return 1
    [ -d /home/db-pitr-agent/.ssh ] && [ ! -L /home/db-pitr-agent/.ssh ] || return 1
    chmod 700 /home/db-pitr-agent/.ssh || return 1
    [ ! -L /home/db-pitr-agent/.ssh/authorized_keys ] || return 1
    if [ -e /home/db-pitr-agent/.ssh/authorized_keys ]; then
        [ -f /home/db-pitr-agent/.ssh/authorized_keys ] || return 1
    fi
    touch /home/db-pitr-agent/.ssh/authorized_keys || return 1
    [ -f /home/db-pitr-agent/.ssh/authorized_keys ] && [ ! -L /home/db-pitr-agent/.ssh/authorized_keys ] || return 1
    if ! grep -Fxq -- '__PUBLIC_KEY__' /home/db-pitr-agent/.ssh/authorized_keys; then
        printf '%s\n' '__PUBLIC_KEY__' >> /home/db-pitr-agent/.ssh/authorized_keys || return 1
    fi
    chmod 600 /home/db-pitr-agent/.ssh/authorized_keys || return 1
    chown -R db-pitr-agent:db-pitr-agent /home/db-pitr-agent/.ssh || return 1
    if getent group postgres >/dev/null 2>&1; then
        usermod -aG postgres db-pitr-agent || return 1
    else
        code=$?; [ "$code" -eq 2 ] || return 1
    fi
    if getent group docker >/dev/null 2>&1; then
        usermod -aG docker db-pitr-agent || return 1
    else
        code=$?; [ "$code" -eq 2 ] || return 1
    fi
    mkdir -m 700 /home/db-pitr-agent/.dunckops-bootstrap || return 1
    printf '%s\n' '__PROOF__' > /home/db-pitr-agent/.dunckops-bootstrap/__OPERATION__.tmp || return 1
    chmod 600 /home/db-pitr-agent/.dunckops-bootstrap/__OPERATION__.tmp || return 1
    chown db-pitr-agent:db-pitr-agent /home/db-pitr-agent/.dunckops-bootstrap/__OPERATION__.tmp || return 1
    mv /home/db-pitr-agent/.dunckops-bootstrap/__OPERATION__.tmp /home/db-pitr-agent/.dunckops-bootstrap/__OPERATION__.done || return 1
    chown db-pitr-agent:db-pitr-agent /home/db-pitr-agent/.dunckops-bootstrap || return 1
}

if provision; then outcome=success; else outcome=failed; fi
write_marker "$finished" "$outcome" || exit 70
[ "$outcome" = success ] || exit 1
exit 0
""";

    private const string FenceBody = """
report() { printf '%s' "$1"; exit 0; }
setup_workspace; code=$?
case "$code" in
    0) ;;
    10) report not_root ;;
    11) report ownership_conflict ;;
    12) report busy ;;
    *) report unavailable ;;
esac

# A delayed copy must observe this durable fence before it may start.
if [ -e "$fenced" ] || [ -L "$fenced" ]; then
    valid_marker "$fenced" || report unavailable
    sync -f "$workspace" || report unavailable
else
    write_marker "$fenced" v1 || report unavailable
fi

status=never_started
if [ -e "$started" ] || [ -L "$started" ]; then
    protected_file "$started" && [ "$(stat -c '%s' -- "$started" 2>/dev/null)" = 40 ] || report interrupted_unknown
    started_value=$(head -c 41 -- "$started") || report interrupted_unknown
    [[ "$started_value" =~ ^v1:([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$ ]] || report interrupted_unknown
    started_boot=${BASH_REMATCH[1]}
    if [ -e "$finished" ] || [ -L "$finished" ]; then
        protected_file "$finished" || report interrupted_unknown
        case "$(stat -c '%s' -- "$finished" 2>/dev/null):$(head -c 9 -- "$finished")" in
            '8:success'|'7:failed') status=stopped ;;
            *) report interrupted_unknown ;;
        esac
    else
        current_boot=$(boot_id) || report interrupted_unknown
        [ "$current_boot" != "$started_boot" ] || report interrupted_unknown
        status=rebooted
    fi
elif [ -e "$finished" ] || [ -L "$finished" ]; then
    report interrupted_unknown
fi

clean_resources; code=$?
case "$code" in
    0) report "${status}_clean" ;;
    1) report resources_remain ;;
    *) report unavailable ;;
esac
""";
}
