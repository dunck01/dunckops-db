"""Manual, experimental full-instance restore. Never mounts a live source."""

import datetime
import json
import os
from pathlib import Path
import re
import resource
import signal
import stat
import sys
import tempfile
import time
import uuid

import physical_snapshot as native

TEMP = Path('/run/physical-snapshot')
LIMIT = native.LIMIT


def exact(value, keys):
    native.require(isinstance(value, dict) and set(value) == set(keys), 'invalid_schema')


def unique(pairs):
    result = {}
    for key, value in pairs:
        native.require(key not in result, 'duplicate_field')
        result[key] = value
    return result


def load(path):
    return json.loads(native.metadata(path), object_pairs_hook=unique)


def mounts(mode):
    values = {}
    for line in Path('/proc/self/mountinfo').read_text().splitlines():
        left, right = line.split(' - ', 1)
        parts = left.split()
        values[parts[4]] = (parts[5].split(','), right.split()[0])
    native.require(values.get(str(TEMP), (None, None))[1] == 'tmpfs', 'credential_tmpfs_missing')
    native.require('/backups' in values and ('rw' if mode == 'validate' else 'ro') in values['/backups'][0], 'backup_mount_invalid')
    native.require('/var/lib/mysql' not in values or values['/var/lib/mysql'][1] == 'tmpfs', 'source_mount_forbidden')
    if mode == 'copy':
        native.require('/restore' in values and 'rw' in values['/restore'][0], 'target_mount_invalid')
        native.require(not any(p.startswith('/restore/') for p in values), 'nested_target_mount')
        native.require(not any(Path('/restore').iterdir()), 'target_not_empty')


def snapshot(request, engine):
    # Pin all snapshot ancestors. Backup storage still requires trusted writers/root.
    descriptors = []
    fd = os.open('/backups', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    descriptors.append(fd)
    try:
        for name in ('physical-snapshots', uuid.UUID(request['companyId']).hex, uuid.UUID(request['snapshotId']).hex):
            child = os.open(name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
            descriptors.append(child)
            fd = child
        root = Path(f'/proc/self/fd/{fd}')
        manifest = load(root / 'manifest.json')
        exact(manifest, ('schemaVersion', 'snapshotId', 'companyId', 'engine', 'scope', 'state',
                         'sourceContainerId', 'serverVersion', 'toolVersion', 'runtimeImageId', 'startedAt',
                         'completedAt', 'checkpoint', 'binlog', 'artifacts', 'restoreValidated', 'encrypted'))
        native.require(manifest['schemaVersion'] == 1 and manifest['companyId'] == request['companyId']
                       and manifest['snapshotId'] == request['snapshotId'] and manifest['engine'] == engine
                       and manifest['scope'] == 'instance' and manifest['state'] == 'prepared'
                       and manifest['restoreValidated'] is False and manifest['encrypted'] is False, 'snapshot_identity_invalid')
        native.require(re.fullmatch(r'[a-f0-9]{64}', manifest['sourceContainerId']) is not None
                       and re.fullmatch(r'sha256:[a-f0-9]{64}', manifest['runtimeImageId']) is not None, 'provenance_invalid')
        pattern = r'8\.4\.11' if engine == 'mysql' else r'11\.4\.13-MariaDB(?:-ubu2404)?(?:-log)?'
        native.require(re.fullmatch(pattern, manifest['serverVersion']) is not None, 'server_version_mismatch')
        artifacts = manifest['artifacts']
        native.require(isinstance(artifacts, list) and 0 < len(artifacts) <= 10000, 'artifact_limit')
        expected = {}
        for item in artifacts:
            exact(item, ('path', 'sizeBytes', 'sha256'))
            path = item['path']
            native.require(isinstance(path, str) and 0 < len(path) <= 1024 and '\\' not in path
                           and not any(ord(c) < 32 or ord(c) == 127 for c in path)
                           and all(p not in ('', '.', '..') for p in path.split('/'))
                           and ':' not in path and path != 'manifest.json' and path not in expected, 'artifact_path_invalid')
            native.require(type(item['sizeBytes']) is int and item['sizeBytes'] >= 0
                           and re.fullmatch(r'[a-f0-9]{64}', item['sha256']) is not None, 'artifact_invalid')
            expected[path] = item
        found = set()
        for base, dirs, files, directory in os.fwalk('.', dir_fd=fd, follow_symlinks=False):
            for name in dirs + files:
                info = os.stat(name, dir_fd=directory, follow_symlinks=False)
                native.require(stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode), 'unsafe_artifact')
                path = (Path(base) / name).as_posix()
                if stat.S_ISREG(info.st_mode) and path != 'manifest.json':
                    native.require(path in expected, 'unexpected_artifact')
                    item = expected[path]
                    native.require(info.st_size == item['sizeBytes'] and native.digest(name, dir_fd=directory, expected=info) == item['sha256'], 'artifact_hash_mismatch')
                    found.add(path)
        native.require(found == set(expected), 'missing_artifact')
        prefix = 'xtrabackup' if engine == 'mysql' else 'mariadb_backup'
        checkpoint = native.checkpoint(native.metadata(root / (prefix + '_checkpoints')), prepared=True)
        coordinates = native.coordinates(native.metadata(root / (prefix + '_binlog_info')), engine)
        native.require(checkpoint == manifest['checkpoint'] and coordinates == manifest['binlog'], 'native_metadata_mismatch')
        for phase in ('before-prepare', 'after-prepare'):
            evidence = root / '.snapshot-metadata' / phase
            native.require(native.checkpoint(native.metadata(evidence / (prefix + '_checkpoints')), prepared=phase == 'after-prepare') == checkpoint, 'checkpoint_evidence_mismatch')
            native.require(native.coordinates(native.metadata(evidence / (prefix + '_binlog_info')), engine) == coordinates, 'binlog_evidence_mismatch')
        provenance = load(root / '.snapshot-metadata' / 'provenance.json')
        native.require(provenance['serverVersion'] == manifest['serverVersion']
                       and provenance['toolVersion'] == manifest['toolVersion']
                       and provenance['runtimeImageId'] == manifest['runtimeImageId']
                       and provenance['beforePrepare'] == checkpoint and provenance['afterPrepare'] == checkpoint, 'provenance_mismatch')
        return manifest, native.digest('manifest.json', dir_fd=fd), root, descriptors
    except BaseException:
        for descriptor in reversed(descriptors):
            os.close(descriptor)
        raise


def report(request, value, name='validation', base='/backups'):
    fd = os.open(base, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    descriptors = [fd]
    try:
        for part in ('mysql-operations', uuid.UUID(request['companyId']).hex, uuid.UUID(request['operationId']).hex):
            try:
                os.mkdir(part, mode=0o700, dir_fd=fd)
            except FileExistsError:
                pass
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
            os.fsync(fd)
            descriptors.append(child)
            fd = child
        root = Path(f'/proc/self/fd/{fd}')
        native.write_json(root / (name + '.staging'), value)
        # Atomic no-overwrite publication by hard link on the same local filesystem.
        os.link(name + '.staging', name + '.json', src_dir_fd=fd, dst_dir_fd=fd, follow_symlinks=False)
        os.unlink(name + '.staging', dir_fd=fd)
        os.fsync(fd)
    finally:
        for descriptor in reversed(descriptors):
            os.close(descriptor)


def main():
    os.umask(0o077)
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    for sig in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
        signal.signal(sig, native.cancelled)
    descriptors = []
    credentials = None
    try:
        engine = sys.argv[1]
        native.require(engine in ('mysql', 'mariadb'), 'invalid_engine')
        line = sys.stdin.buffer.readline(32769)
        native.require(len(line) <= 32768 and line.endswith(b'\n'), 'invalid_request')
        request = json.loads(line, object_pairs_hook=unique)
        if request.get('mode') in ('collect', 'collection-status', 'pitr-plan', 'replay', 'source-probe', 'standby-configure', 'promote', 'coverage', 'export', 'import', 'abandon'):
            import logs
            return logs.execute(request, engine)
        common = ('companyId', 'operationId', 'snapshotId', 'mode')
        mode = request.get('mode')
        exact(request, common if mode == 'inspect' else common + ('manifestSha256',) if mode == 'copy' else common + ('username', 'password', 'manifestSha256', 'targetContainerId', 'targetVolume', 'runtimeImageId', 'serverImageId'))
        native.require(mode in ('inspect', 'copy', 'validate'), 'unsupported_operation')
        for key in ('companyId', 'operationId', 'snapshotId'):
            native.require(str(uuid.UUID(request[key])) == request[key] and uuid.UUID(request[key]).int != 0, 'invalid_uuid')
        mounts(mode)
        manifest, manifest_hash, root, descriptors = snapshot(request, engine)
        if mode == 'inspect':
            print(json.dumps({'manifestSha256': manifest_hash, 'serverVersion': manifest['serverVersion'], 'sourceContainerId': manifest['sourceContainerId']}), flush=True)
            return 0
        native.require(request['manifestSha256'] == manifest_hash, 'manifest_changed')
        if mode == 'copy':
            tool = 'xtrabackup' if engine == 'mysql' else 'mariadb-backup'
            native.run([tool, '--no-defaults', '--copy-back', f'--target-dir={root}', '--datadir=/restore', f'--tmpdir={TEMP}'], 'copy_back_failed', pass_fds=(descriptors[-1],))
            for base, dirs, files in os.walk('/restore', followlinks=False):
                for name in dirs + files:
                    path = Path(base) / name
                    native.require(not path.is_symlink(), 'unsafe_restored_artifact')
                    os.chown(path, 999, 999, follow_symlinks=False)
            os.chown('/restore', 999, 999)
            print(json.dumps({'manifestSha256': manifest_hash, 'serverVersion': manifest['serverVersion']}), flush=True)
            return 0
        native.require(request['manifestSha256'] == manifest_hash, 'manifest_changed')
        for key in ('runtimeImageId', 'serverImageId'):
            native.require(re.fullmatch(r'sha256:[a-f0-9]{64}', request[key]) is not None, 'invalid_image_id')
        native.require(re.fullmatch(r'[a-f0-9]{64}', request['targetContainerId']) is not None, 'invalid_target')
        native.require(re.fullmatch(r'pitr-mysql-target-[a-f0-9]{32}', request['targetVolume']) is not None, 'invalid_target')
        user, password = native.option(request['username']), native.option(request['password'])
        native.require(request['username'] and request['password'], 'invalid_credentials')
        fd, filename = tempfile.mkstemp(dir=TEMP, suffix='.cnf')
        credentials = Path(filename)
        tls = 'ssl-mode=REQUIRED\n' if engine == 'mysql' else 'ssl=1\nssl-verify-server-cert=1\n'
        with os.fdopen(fd, 'w') as stream:
            stream.write(f'[client]\nuser={user}\npassword={password}\nhost=127.0.0.1\nport=3306\nprotocol=tcp\n{tls}')
        del user, password
        request.pop('username')
        request.pop('password')
        client = 'mysql' if engine == 'mysql' else 'mariadb'

        def sql(query):
            return native.run([client, f'--defaults-file={credentials}', '--batch', '--raw', '--skip-column-names', '--connect-timeout=2', '--execute=' + query], 'restored_sql_failed', capture=True, timeout=15).rstrip('\n')

        deadline = time.monotonic() + 90
        while True:
            try:
                native.require(sql('SELECT 1;') == '1', 'restored_sql_failed')
                break
            except native.Failure:
                native.require(time.monotonic() < deadline, 'restored_sql_unavailable')
                time.sleep(2)
        version = sql('SELECT VERSION();')
        # MariaDB appends '-log' when binary logging is enabled; restore deliberately disables it.
        native.require(version.removesuffix('-log') == manifest['serverVersion'].removesuffix('-log'), 'restored_version_mismatch')
        native.require(sql("SHOW SESSION STATUS LIKE 'Ssl_cipher';").split('\t')[-1] != '', 'tls_required')
        native.require(sql('SELECT @@global.read_only, @@global.event_scheduler;') in ('1\tOFF', '1\tDISABLED'), 'isolation_invalid')
        status = sql('SHOW REPLICA STATUS;' if engine == 'mysql' else 'SHOW SLAVE STATUS;')
        # Restored replication metadata may exist, but no replication thread may run.
        if status:
            fields = status.split('\t')
            native.require(len(fields) > 12 and fields[10] == 'No' and fields[11] == 'No', 'replication_running')
        count = sql("SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA NOT IN ('information_schema','performance_schema','sys','mysql');")
        native.require(count.isdecimal(), 'inventory_invalid')
        certified = False
        try:
            if int(count) > 0:
                tables_raw = sql("SELECT TABLE_SCHEMA, TABLE_NAME FROM information_schema.TABLES WHERE TABLE_TYPE='BASE TABLE' AND TABLE_SCHEMA NOT IN ('information_schema','performance_schema','sys','mysql');")
                all_ok = bool(tables_raw.strip())
                for line in tables_raw.splitlines():
                    parts = line.strip().split('\t')
                    if len(parts) == 2:
                        schema, tbl = parts[0], parts[1]
                        schema = schema.replace('`', '``')
                        tbl = tbl.replace('`', '``')
                        chk = sql(f"CHECK TABLE `{schema}`.`{tbl}` MEDIUM;")
                        if '\tOK' not in chk and 'Table is already up to date' not in chk:
                            all_ok = False
                            break
                    else:
                        all_ok = False
                        break
                certified = all_ok
        except Exception:
            certified = False
        value = {'schemaVersion': 1, 'companyId': request['companyId'], 'operationId': request['operationId'],
                 'snapshotId': request['snapshotId'], 'engine': engine, 'scope': 'instance',
                 'manifestSha256': manifest_hash, 'checkpoint': manifest['checkpoint'], 'binlog': manifest['binlog'],
                 'validatedAtUtc': native.utc(), 'targetContainerId': request['targetContainerId'],
                 'targetVolume': request['targetVolume'], 'runtimeImageId': request['runtimeImageId'],
                 'serverImageId': request['serverImageId'], 'serverVersion': version,
                 'authenticatedConnectivity': True, 'tlsEncrypted': True, 'readOnly': True,
                 'applicationTableCount': int(count), 'dataIntegrityCertified': certified}
        report(request, value)
        print(json.dumps(value, separators=(',', ':')), flush=True)
        return 0
    except native.Failure as error:
        print(json.dumps({'code': str(error)}), file=sys.stderr)
        return 1
    except Exception as error:
        code = 'operations_runtime_' + type(error).__name__ if type(error) in (KeyError, ValueError, TypeError, OSError, FileNotFoundError, FileExistsError) else 'operations_runtime_failed'
        print(json.dumps({'code': code}), file=sys.stderr)
        return 1
    finally:
        if credentials is not None:
            credentials.unlink(missing_ok=True)
        for descriptor in reversed(descriptors):
            os.close(descriptor)


if __name__ == '__main__':
    sys.exit(main())
