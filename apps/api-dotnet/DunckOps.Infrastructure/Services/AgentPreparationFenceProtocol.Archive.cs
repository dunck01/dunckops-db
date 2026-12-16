using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

internal static partial class AgentPreparationFenceProtocol
{
    internal static string ImportArchive(Guid binding, Guid agent, Guid operation, ApprovedAgentRelease release, bool observeOnly, bool canUpload = true)
    {
        _ = LaunchAgent(binding, agent, operation, release.Image, release.Version);
        if (release.ArchiveSha256 == null || !System.Text.RegularExpressions.Regex.IsMatch(release.ArchiveSha256, @"\A[0-9a-f]{64}\z") ||
            release.ArchiveBytes is not (> 0 and <= 2147483648) || release.ExpandedBytes is null || release.ExpandedBytes < release.ArchiveBytes || release.ExpandedBytes > 17179869184)
            throw new ArgumentException("Invalid approved archive.");
        return Build(binding, agent, operation, ImportArchiveBody).Replace("__IMAGE__", release.Image, StringComparison.Ordinal)
            .Replace("__VERSION__", release.Version, StringComparison.Ordinal).Replace("__SHA__", release.ArchiveSha256, StringComparison.Ordinal)
            .Replace("__BYTES__", release.ArchiveBytes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__EXPANDED__", release.ExpandedBytes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__OBSERVE_ONLY__", observeOnly ? "1" : "0", StringComparison.Ordinal)
            .Replace("__CAN_UPLOAD__", canUpload ? "1" : "0", StringComparison.Ordinal);
    }
    private const string ImportArchiveBody = """
preconditions || report unavailable
validate_workspace || report unavailable
lock_workspace || report busy
started="$workspace/image-import-started-__ATTEMPT__"
finished="$workspace/image-import-finished-__ATTEMPT__"
checked="$workspace/image-import-checked-__ATTEMPT__"
rejected="$workspace/image-import-rejected-__ATTEMPT__"
archive="$workspace/image-import-__ATTEMPT__.tar"
docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker "$@"; }
valid_image() {
    [ "$(docker_local image inspect --format '{{index .Config.Labels "org.opencontainers.image.version"}}' '__IMAGE__' 2>/dev/null)" = '__VERSION__' ] || return 1
    case "$(uname -m)" in x86_64) arch=amd64 ;; aarch64) arch=arm64 ;; *) return 1 ;; esac
    [ "$(docker_local image inspect --format '{{.Os}}|{{.Architecture}}' '__IMAGE__' 2>/dev/null)" = "linux|$arch" ]
}
if [ -e "$rejected" ] || [ -L "$rejected" ]; then
    protected_file "$rejected" && [ "$(stat -c '%s' -- "$rejected")" = 3 ] && [ "$(head -c 4 -- "$rejected")" = v1 ] || report image_unknown
    report image_rejected
fi
if [ -e "$checked" ] || [ -L "$checked" ]; then
    protected_file "$checked" && [ "$(head -c 4 -- "$checked")" = v1 ] && valid_image && report image_ready
    report image_unknown
fi
if [ -e "$started" ] || [ -L "$started" ] || [ -e "$finished" ] || [ -L "$finished" ]; then
    for p in "$started" "$finished"; do protected_file "$p" && [ "$(stat -c '%s' -- "$p")" = 3 ] && [ "$(head -c 4 -- "$p")" = v1 ] || report image_unknown; done
    protected_file "$archive" && [ "$(stat -c '%s' -- "$archive")" = '__BYTES__' ] || report image_unknown
    [ "$(sha256sum -- "$archive" | cut -d ' ' -f 1)" = '__SHA__' ] && valid_image && report image_ready
    report image_unknown
fi
[ '__OBSERVE_ONLY__' = 0 ] || report image_not_observed
if valid_image; then
    (set -C; printf 'v1\n' > "$checked") && sync -f "$workspace" || report image_unknown
    report image_ready
fi
if [ '__CAN_UPLOAD__' = 0 ]; then
    (set -C; printf 'v1\n' > "$rejected") && sync -f "$workspace" || report image_unknown
    report image_unavailable
fi
[ ! -e "$archive" ] && [ ! -L "$archive" ] || report image_unknown
root=$(docker_local info --format '{{.DockerRootDir}}' 2>/dev/null) || report image_unknown
available=$(df -PB1 -- "$root" | awk 'NR==2 {print $4}') || report image_unknown
workspace_available=$(df -PB1 -- "$workspace" | awk 'NR==2 {print $4}') || report image_unknown
if ! [[ "$available" =~ ^[0-9]+$ && "$workspace_available" =~ ^[0-9]+$ ]]; then report image_unknown; fi
if (( available <= __EXPANDED__ + __BYTES__ + 1073741824 || workspace_available <= __BYTES__ + 1073741824 )); then
    (set -C; printf 'v1\n' > "$rejected") && sync -f "$workspace" || report image_unknown
    report image_unavailable
fi
(set -C; printf 'v1\n' > "$started") && sync -f "$workspace" || report image_unknown
(set -C; head -c __BYTES__ > "$archive") || report image_unknown
protected_file "$archive" && [ "$(stat -c '%s' -- "$archive")" = '__BYTES__' ] || report image_unknown
[ "$(sha256sum -- "$archive" | cut -d ' ' -f 1)" = '__SHA__' ] || report image_unknown
sync -f "$archive" && sync -f "$workspace" || report image_unknown
docker_local load --input "$archive" >/dev/null 2>&1 || report image_unknown
valid_image || report image_unknown
(set -C; printf 'v1\n' > "$finished") && sync -f "$workspace" || report image_unknown
report image_ready
""";
}
