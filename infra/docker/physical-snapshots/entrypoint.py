"""Experimental local instance backup. No restore or Docker access."""

import ctypes
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import resource
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import uuid


DATA = Path('/var/lib/mysql')
BACKUPS = Path('/backups')
TEMP = Path('/run/physical-snapshot')
LIMIT = 8 * 1024 * 1024
UUID_PATTERN = r'[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}'


class Failure(Exception):
    pass


def require(condition, code):
    if not condition:
        raise Failure(code)


def utc():
    return datetime.datetime.now(datetime.timezone.utc).isoformat().replace('+00:00', 'Z')


def cancelled(signum, frame):
    raise Failure('cancelled')


def run(args, code, capture=False, timeout=3600, merge_stderr=False, pass_fds=()):
    # Native diagnostics can contain SQL, usernames and paths. Never forward them.
    with tempfile.TemporaryFile(dir=TEMP) as output:
        process = subprocess.Popen(args, stdin=subprocess.DEVNULL,
                                   stdout=output if capture else subprocess.DEVNULL,
                                   stderr=output if merge_stderr else subprocess.DEVNULL, start_new_session=True,
                                   preexec_fn=(lambda: resource.setrlimit(resource.RLIMIT_FSIZE, (LIMIT, LIMIT))) if capture else None,
                                   pass_fds=pass_fds,
                                   env={'PATH': '/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin',
                                        'HOME': str(TEMP), 'TMPDIR': str(TEMP), 'LC_ALL': 'C'})
        try:
            require(process.wait(timeout=timeout) == 0, code)
            if capture:
                require(output.tell() <= LIMIT, 'metadata_too_large')
                output.seek(0)
                return output.read(LIMIT + 1).decode('utf-8', errors='strict')
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait()


def option(value):
    require(isinstance(value, str) and len(value) <= 4096, 'invalid_credentials')
    require(not any(ord(c) < 32 or ord(c) == 127 for c in value), 'invalid_credentials')
    return '"' + value.replace('\\', '\\\\').replace('"', '\\"') + '"'


def mount_contract():
    mounts = {}
    for line in Path('/proc/self/mountinfo').read_text().splitlines():
        left, right = line.split(' - ', 1)
        fields = left.split()
        mounts[fields[4]] = (fields[5].split(','), right.split()[0])
    require('/var/lib/mysql' in mounts and 'ro' in mounts['/var/lib/mysql'][0], 'source_mount_not_readonly')
    require('/backups' in mounts and 'rw' in mounts['/backups'][0], 'backup_mount_missing')
    require(str(TEMP) in mounts and mounts[str(TEMP)][1] == 'tmpfs', 'credential_tmpfs_missing')
    require(os.geteuid() == 0, 'root_required')
    for path in (DATA, BACKUPS, TEMP):
        require(path.resolve() == path and path.is_dir(), 'invalid_mount_path')
    require(not any(p.startswith('/var/lib/mysql/') for p in mounts), 'nested_source_mount')


def local_path(value, empty=False):
    if empty and not value:
        return
    require(bool(value) and '\\' not in value and not any(c in value for c in '\t\n\r'), 'unsupported_layout')
    path = Path(value)
    require('..' not in path.parts, 'unsupported_layout')
    path = path if path.is_absolute() else DATA / path
    require(path.resolve().is_relative_to(DATA), 'unsupported_layout')


def metadata(path):
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), 'rb') as stream:
        info = os.fstat(stream.fileno())
        require(stat.S_ISREG(info.st_mode) and info.st_size <= LIMIT, 'invalid_native_metadata')
        data = stream.read(LIMIT + 1)
        require(len(data) <= LIMIT, 'invalid_native_metadata')
        return data.decode('utf-8')


def checkpoint(text, prepared=False):
    values = {}
    for line in text.splitlines():
        key, sep, value = line.partition('=')
        if sep:
            require(key.strip() not in values, 'invalid_checkpoint')
            values[key.strip()] = value.strip()
    require(values.get('backup_type') in (('full-prepared', 'log-applied') if prepared else ('full-backuped',)), 'invalid_checkpoint_state')
    result = {}
    for native, name in (('from_lsn', 'fromLsn'), ('to_lsn', 'toLsn'), ('last_lsn', 'lastLsn')):
        value = values.get(native, '')
        require(re.fullmatch(r'[0-9]{1,20}', value), 'invalid_checkpoint')
        result[name] = int(value)
    require(result['fromLsn'] == 0 and 0 < result['toLsn'] <= result['lastLsn'] < 2**64, 'invalid_checkpoint')
    return result


def coordinates(text, engine):
    parts = text.strip().split(None, 2)
    require(len(parts) in (2, 3), 'invalid_binlog_metadata')
    filename, position = parts[:2]
    require(re.fullmatch(r'[A-Za-z0-9_][A-Za-z0-9_.-]*\.[0-9]{6,}', filename) and '..' not in filename, 'invalid_binlog_metadata')
    require(re.fullmatch(r'[0-9]{1,20}', position) and 4 <= int(position) < 2**64, 'invalid_binlog_metadata')
    gtid = re.sub(r'\s+', '', parts[2]) if len(parts) == 3 else None
    gtid_format = None
    if gtid:
        if engine == 'mysql':
            interval = r'[1-9][0-9]*(?:-[1-9][0-9]*)?'
            group_pattern = UUID_PATTERN + r'(?::[A-Za-z_][A-Za-z0-9_]{0,31})?(?::' + interval + r')+'
            require(re.fullmatch(group_pattern + r'(?:,' + group_pattern + r')*', gtid), 'invalid_gtid')
            for group in gtid.split(','):
                spans = group.split(':')[1:]
                if not spans[0][0].isdigit():
                    spans = spans[1:]
                for span in spans:
                    ends = [int(n) for n in span.split('-')]
                    require(ends[0] <= ends[-1] < 2**63, 'invalid_gtid')
            gtid_format = 'mysql-gtid-set'
        else:
            require(re.fullmatch(r'[0-9]+-[0-9]+-[0-9]+(?:,[0-9]+-[0-9]+-[0-9]+)*', gtid), 'invalid_gtid')
            for group in gtid.split(','):
                domain, server, sequence = map(int, group.split('-'))
                require(domain < 2**32 and server < 2**32 and sequence < 2**64, 'invalid_gtid')
            gtid_format = 'mariadb-gtid-position'
    return {'file': filename, 'position': int(position), 'gtid': gtid or None, 'gtidFormat': gtid_format}


def digest(path, dir_fd=None, expected=None, sync=False):
    result = hashlib.sha256()
    expected = expected or os.stat(path, dir_fd=dir_fd, follow_symlinks=False)
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=dir_fd), 'rb') as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode), 'unsafe_artifact')
        # Compare identity and mutation markers, not a second path's size.
        signature = lambda info: (info.st_dev, info.st_ino, info.st_mode, info.st_size,
                                  info.st_mtime_ns, info.st_ctime_ns)
        require(signature(before) == signature(expected), 'artifact_changed')
        size = 0
        for chunk in iter(lambda: stream.read(1024 * 1024), b''):
            size += len(chunk)
            result.update(chunk)
        require(size == before.st_size and signature(os.fstat(stream.fileno())) == signature(before), 'artifact_changed')
        require(signature(os.stat(path, dir_fd=dir_fd, follow_symlinks=False)) == signature(before), 'artifact_changed')
        if sync:
            os.fsync(stream.fileno())
    return result.hexdigest()


def write_json(path, value):
    data = (json.dumps(value, ensure_ascii=True, separators=(',', ':'), allow_nan=False) + '\n').encode('ascii')
    require(len(data) <= LIMIT, 'json_too_large')
    with path.open('xb') as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())


def main():
    os.umask(0o077)
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    for sig in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
        signal.signal(sig, cancelled)
    stage = None
    published = None
    succeeded = False
    credentials = None
    directory_fds = []
    parent_fd = None
    stage_identity = None
    try:
        engine = sys.argv[1]
        require(engine in ('mysql', 'mariadb'), 'invalid_engine')
        line = sys.stdin.buffer.readline(32769)
        require(len(line) <= 32768 and line.endswith(b'\n'), 'invalid_request')
        request = json.loads(line)
        require(isinstance(request, dict) and set(request) == {
            'companyId', 'snapshotId', 'engine', 'sourceContainerId', 'runtimeImageId',
            'username', 'password', 'allowBriefLocks'}, 'invalid_request')
        require(request['engine'] == engine, 'engine_mismatch')
        require(request['allowBriefLocks'] is True, 'locks_not_allowed')
        ids = {}
        for name in ('companyId', 'snapshotId'):
            require(isinstance(request[name], str) and re.fullmatch(UUID_PATTERN, request[name]), 'invalid_uuid')
            value = uuid.UUID(request[name])
            require(value.int != 0, 'invalid_uuid')
            ids[name] = value
        require(isinstance(request['sourceContainerId'], str) and re.fullmatch(r'[0-9a-f]{64}', request['sourceContainerId']), 'invalid_container_id')
        require(isinstance(request['runtimeImageId'], str) and re.fullmatch(r'sha256:[0-9a-f]{64}', request['runtimeImageId']), 'invalid_image_id')
        user, password = option(request['username']), option(request['password'])
        require(bool(request['username']) and bool(request['password']), 'invalid_credentials')
        mount_contract()
        os.chmod(TEMP, 0o700)
        tool = 'xtrabackup' if engine == 'mysql' else 'mariadb-backup'
        client = 'mysql' if engine == 'mysql' else 'mariadb'
        prefix = 'xtrabackup' if engine == 'mysql' else 'mariadb_backup'
        tool_version = run([tool, '--no-defaults', '--version'], 'invalid_tool_version',
                           capture=True, timeout=15, merge_stderr=True).strip()
        require(len(tool_version) <= 4096, 'invalid_tool_version')
        if engine == 'mysql':
            require(re.fullmatch(r'xtrabackup version 8\.4\.0-7 based on MySQL server 8\.4\.0 Linux \([^\n]+\) \(revision id: [0-9a-f]+\)', tool_version), 'unsupported_tool_version')
            tls = 'ssl-mode=REQUIRED\n'
            group = 'xtrabackup'
        else:
            require(re.fullmatch(r'mariadb-backup based on MariaDB server 11\.4\.13-MariaDB [^\n]+', tool_version), 'unsupported_tool_version')
            # MariaDB 11.4: verification ON enforces TLS; local self-signed certs
            # are accepted without hostname identity checks. OFF allows plaintext.
            tls = 'ssl=1\nssl-verify-server-cert=1\n'
            group = 'mariadb-backup'
        fd, filename = tempfile.mkstemp(prefix='credentials-', suffix='.cnf', dir=TEMP)
        credentials = Path(filename)
        with os.fdopen(fd, 'w', encoding='utf-8') as stream:
            connection = f'user={user}\npassword={password}\nhost=127.0.0.1\nport=3306\nprotocol=tcp\n{tls}'
            tool_connection = connection.replace('protocol=tcp\n', '') if engine == 'mysql' else connection
            stream.write(f'[client]\n{connection}[{group}]\n{tool_connection}')
        del password, user, connection, tool_connection
        request.pop('password')
        request.pop('username')

        def sql(query):
            return run([client, f'--defaults-file={credentials}', '--batch', '--raw',
                        '--skip-column-names', '--connect-timeout=10', '--execute=' + query],
                       'sql_diagnostic_failed', capture=True, timeout=60).rstrip('\n')

        version = sql('SELECT VERSION(), @@version_comment;').split('\t')
        require(len(version) == 2, 'unsupported_server_version')
        server_version, comment = version
        if engine == 'mysql':
            require(re.fullmatch(r'8\.4\.[0-9]+', server_version) and comment == 'MySQL Community Server - GPL', 'unsupported_server_version')
        else:
            require(re.fullmatch(r'11\.4\.13-MariaDB(?:-ubu2404)?(?:-log)?', server_version) and comment == 'mariadb.org binary distribution', 'unsupported_server_version')
        cipher = sql("SHOW SESSION STATUS LIKE 'Ssl_cipher';").split('\t')
        require(len(cipher) == 2 and bool(cipher[1]), 'tls_required')
        variables = dict(row.split('\t', 1) for row in sql(
            "SHOW GLOBAL VARIABLES WHERE Variable_name IN ('datadir','log_bin','log_bin_basename',"
            "'log_bin_index','relay_log_basename','relay_log_index','innodb_data_home_dir',"
            "'innodb_data_file_path','innodb_log_group_home_dir','innodb_undo_directory',"
            "'innodb_directories','innodb_temp_data_file_path','aria_log_dir_path','wsrep_on',"
            "'innodb_doublewrite_dir','innodb_redo_log_archive_dirs','general_log_file','slow_query_log_file',"
            "'innodb_redo_log_encrypt','innodb_undo_log_encrypt','innodb_encrypt_tables');").splitlines())
        require(variables.get('datadir') == '/var/lib/mysql/', 'unsupported_layout')
        require(variables.get('log_bin') == 'ON', 'binlog_required')
        require(variables.get('wsrep_on', 'OFF') == 'OFF', 'unsupported_cluster')
        require(not variables.get('innodb_redo_log_archive_dirs'), 'unsupported_layout')
        require(variables.get('log_bin_basename') and variables.get('log_bin_index'), 'unsupported_layout')
        for name in ('innodb_redo_log_encrypt', 'innodb_undo_log_encrypt', 'innodb_encrypt_tables'):
            require(variables.get(name, 'OFF') in ('OFF', '0'), 'unsupported_encryption')
        for name in ('log_bin_basename', 'log_bin_index', 'relay_log_basename', 'relay_log_index',
                     'innodb_data_home_dir', 'innodb_log_group_home_dir', 'innodb_undo_directory', 'aria_log_dir_path',
                     'innodb_doublewrite_dir', 'general_log_file', 'slow_query_log_file'):
            local_path(variables.get(name, ''), empty=True)
        for value in variables.get('innodb_directories', '').split(';'):
            local_path(value, empty=True)
        for name in ('innodb_data_file_path', 'innodb_temp_data_file_path'):
            for value in variables.get(name, '').split(';'):
                local_path(value.split(':', 1)[0], empty=True)
        table = 'INNODB_TABLESPACES' if engine == 'mysql' else 'INNODB_SYS_TABLESPACES'
        if engine == 'mysql':
            require(sql("SELECT COUNT(*) FROM information_schema.INNODB_TABLESPACES WHERE ENCRYPTION='Y';") == '0', 'unsupported_encryption')
            files = sql('SELECT PATH FROM information_schema.INNODB_DATAFILES;')
        else:
            require(sql("SELECT COUNT(*) FROM information_schema.INNODB_TABLESPACES_ENCRYPTION WHERE ENCRYPTION_SCHEME <> 0;") == '0', 'unsupported_encryption')
            files = sql('SELECT FILENAME FROM information_schema.' + table + ';')
        for value in files.splitlines():
            local_path(value)
        require(sql("SELECT COUNT(*) FROM information_schema.TABLES WHERE ENGINE IS NOT NULL AND ENGINE NOT IN ('InnoDB','MyISAM','CSV','MEMORY','Aria','SEQUENCE','PERFORMANCE_SCHEMA');") == '0', 'unsupported_storage_engine')
        for root, dirs, files in os.walk(DATA, followlinks=False):
            for name in dirs + files:
                path = Path(root) / name
                require(not path.is_symlink() or (path == DATA / 'mysql.sock'), 'unsupported_layout')
                require(path.suffix != '.isl', 'unsupported_layout')

        # Pin each parent: ordinary prefix swaps cannot redirect publication or
        # cleanup. The local backup volume still requires trusted writers/root.
        require(shutil.rmtree.avoids_symlink_attacks, 'unsafe_cleanup_platform')
        directory_flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
        parent_fd = os.open(BACKUPS, directory_flags)
        directory_fds.append(parent_fd)
        for name in ('physical-snapshots', ids['companyId'].hex):
            try:
                os.mkdir(name, mode=0o700, dir_fd=parent_fd)
            except FileExistsError:
                pass
            expected = os.stat(name, dir_fd=parent_fd, follow_symlinks=False)
            child_fd = os.open(name, directory_flags, dir_fd=parent_fd)
            directory_fds.append(child_fd)
            require(os.path.samestat(expected, os.fstat(child_fd)), 'output_directory_changed')
            # Persist child contents/inode, then its directory entry in its parent.
            os.fsync(child_fd)
            os.fsync(parent_fd)
            parent_fd = child_fd
        final_name = ids['snapshotId'].hex
        parent = Path(f'/proc/self/fd/{parent_fd}')
        final = parent / final_name
        require(not os.path.lexists(final), 'output_exists')
        # XtraBackup prepare does not discover undo tablespaces under dot paths.
        stage_name = final_name + '.staging'
        os.mkdir(stage_name, mode=0o700, dir_fd=parent_fd)
        stage = parent / stage_name
        stage_identity = os.stat(stage_name, dir_fd=parent_fd, follow_symlinks=False)
        stage_fd = os.open(stage_name, directory_flags, dir_fd=parent_fd)
        directory_fds.append(stage_fd)
        require(os.path.samestat(stage_identity, os.fstat(stage_fd)), 'output_directory_changed')
        os.fsync(parent_fd)
        target_path = Path(f'/proc/self/fd/{stage_fd}')
        started = utc()
        backup_args = [tool, f'--defaults-file={credentials}', '--backup', '--datadir=/var/lib/mysql',
                       f'--target-dir={target_path}', f'--tmpdir={TEMP}']
        backup_args += (['--lock-ddl=ON', '--lock-ddl-timeout=60', '--backup-lock-timeout=60',
                         '--ftwrl-wait-timeout=60', '--check-privileges'] if engine == 'mysql'
                        else ['--binlog-info=ON', '--startup-wait-timeout=60'])
        run(backup_args, 'backup_failed', pass_fds=(stage_fd,))
        backed_up_at = utc()
        before = checkpoint(metadata(target_path / (prefix + '_checkpoints')))
        binlog = coordinates(metadata(target_path / (prefix + '_binlog_info')), engine)
        evidence = target_path / '.snapshot-metadata'
        evidence.mkdir(mode=0o700)
        for phase in ('before-prepare', 'after-prepare'):
            if phase == 'after-prepare':
                run([tool, '--no-defaults', '--prepare', f'--target-dir={target_path}',
                     f'--tmpdir={TEMP}'], 'prepare_failed', pass_fds=(stage_fd,))
            target = evidence / phase
            target.mkdir(mode=0o700)
            for suffix in ('checkpoints', 'binlog_info', 'info'):
                text = metadata(target_path / (prefix + '_' + suffix))
                (target / (prefix + '_' + suffix)).write_text(text, encoding='utf-8')
        after = checkpoint(metadata(target_path / (prefix + '_checkpoints')), prepared=True)
        prepared_at = utc()
        require(not (target_path / 'innodb_corrupted_pages').exists(), 'corrupted_backup')
        require(before == after, 'checkpoint_changed')
        require(binlog == coordinates(metadata(target_path / (prefix + '_binlog_info')), engine), 'binlog_metadata_changed')
        write_json(evidence / 'provenance.json', {
            'serverVersion': server_version, 'versionComment': comment, 'toolVersion': tool_version,
            'toolSha256': digest(Path(shutil.which(tool)).resolve()), 'runtimeImageId': request['runtimeImageId'],
            'startedAt': started, 'backedUpAt': backed_up_at, 'preparedAt': prepared_at,
            'beforePrepare': before, 'afterPrepare': after})
        artifacts = []
        for root, dirs, files, root_fd in os.fwalk('.', dir_fd=stage_fd, follow_symlinks=False):
            for name in dirs + files:
                info = os.stat(name, dir_fd=root_fd, follow_symlinks=False)
                mode = info.st_mode
                require(stat.S_ISDIR(mode) or stat.S_ISREG(mode), 'unsafe_artifact')
                relative = (Path(root) / name).as_posix()
                require('..' not in Path(relative).parts and '\\' not in relative, 'unsafe_artifact')
                if stat.S_ISREG(mode):
                    require(len(artifacts) < 10000, 'artifact_limit_exceeded')
                    artifacts.append({'path': relative, 'sizeBytes': info.st_size,
                                      'sha256': digest(name, dir_fd=root_fd, expected=info, sync=True)})
            os.fsync(root_fd)
        artifacts.sort(key=lambda item: item['path'])
        manifest = {'schemaVersion': 1, 'snapshotId': str(ids['snapshotId']), 'companyId': str(ids['companyId']),
                    'engine': engine, 'scope': 'instance', 'state': 'prepared',
                    'sourceContainerId': request['sourceContainerId'], 'serverVersion': server_version,
                    'toolVersion': tool_version, 'runtimeImageId': request['runtimeImageId'],
                    'startedAt': started, 'completedAt': utc(), 'checkpoint': after,
                    'binlog': binlog, 'artifacts': artifacts, 'restoreValidated': False, 'encrypted': False}
        write_json(target_path / 'manifest.json', manifest)
        manifest_hash = digest('manifest.json', dir_fd=stage_fd, sync=True)
        response = json.dumps({'snapshotId': str(ids['snapshotId']), 'engine': engine, 'state': 'prepared',
                               'scope': 'instance', 'relativePath': f'physical-snapshots/{ids["companyId"].hex}/{final_name}',
                               'manifestSha256': manifest_hash, 'manifest': manifest},
                              ensure_ascii=True, separators=(',', ':'), allow_nan=False)
        require(len(response.encode('ascii')) + 1 <= LIMIT, 'response_too_large')
        for root, dirs, files, root_fd in os.fwalk('.', dir_fd=stage_fd, topdown=False, follow_symlinks=False):
            os.fsync(root_fd)
        # Linux renameat2 NOREPLACE publishes whole directory without overwriting
        # any concurrent output, including an empty pre-existing directory.
        libc = ctypes.CDLL(None, use_errno=True)
        rename = libc.renameat2
        rename.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
        rename.restype = ctypes.c_int
        cancellation_signals = {signal.SIGTERM, signal.SIGINT, signal.SIGHUP}
        previous_mask = signal.pthread_sigmask(signal.SIG_BLOCK, cancellation_signals)
        try:
            for index, name in enumerate(('physical-snapshots', ids['companyId'].hex)):
                require(os.path.samestat(os.fstat(directory_fds[index + 1]),
                        os.stat(name, dir_fd=directory_fds[index], follow_symlinks=False)), 'output_directory_changed')
            require(os.path.samestat(stage_identity, os.stat(stage_name, dir_fd=parent_fd, follow_symlinks=False)), 'output_directory_changed')
            require(rename(parent_fd, os.fsencode(stage_name), parent_fd, os.fsencode(final_name), 1) == 0, 'publish_failed')
            published = final
            stage = None
        finally:
            signal.pthread_sigmask(signal.SIG_SETMASK, previous_mask)
        for directory in reversed(directory_fds):
            os.fsync(directory)
        for index, name in enumerate(('physical-snapshots', ids['companyId'].hex, final_name)):
            require(os.path.samestat(os.fstat(directory_fds[index + 1]),
                    os.stat(name, dir_fd=directory_fds[index], follow_symlinks=False)), 'output_directory_changed')
        previous_mask = signal.pthread_sigmask(signal.SIG_BLOCK, cancellation_signals)
        try:
            require(not signal.sigpending().intersection(cancellation_signals), 'cancelled')
            print(response, flush=True)
            succeeded = True
            for sig in cancellation_signals:
                signal.signal(sig, signal.SIG_IGN)
        finally:
            signal.pthread_sigmask(signal.SIG_SETMASK, previous_mask)
        return 0
    except Failure as error:
        print(json.dumps({'code': str(error), 'message': 'Physical snapshot rejected or failed.'}), file=sys.stderr)
        return 130 if str(error) == 'cancelled' else 1
    except Exception:
        print(json.dumps({'code': 'runtime_failed', 'message': 'Physical snapshot runtime failed.'}), file=sys.stderr)
        return 1
    finally:
        for sig in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
            signal.signal(sig, signal.SIG_IGN)
        try:
            if credentials is not None:
                credentials.unlink(missing_ok=True)
            if stage is not None:
                require(os.path.samestat(stage_identity, os.stat(stage.name, dir_fd=parent_fd, follow_symlinks=False)), 'output_directory_changed')
                shutil.rmtree(stage)
            if published is not None and not succeeded:
                require(os.path.samestat(stage_identity, os.stat(published.name, dir_fd=parent_fd, follow_symlinks=False)), 'output_directory_changed')
                shutil.rmtree(published)
        except Exception:
            print(json.dumps({'code': 'cleanup_failed', 'message': 'Physical snapshot cleanup failed.'}), file=sys.stderr)
        finally:
            for directory in reversed(directory_fds):
                os.close(directory)


if __name__ == '__main__':
    sys.exit(main())
