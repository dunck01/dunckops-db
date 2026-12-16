"""Native continuous capture and narrow, fail-closed transactional recovery."""

import datetime
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import struct
import subprocess
import tempfile
import time
import uuid
import zlib

import entrypoint as ops
import physical_snapshot as native

require = native.require
TEMP = native.TEMP
ENV = {'PATH': '/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin',
       'HOME': str(TEMP), 'TMPDIR': str(TEMP), 'LC_ALL': 'C', 'TZ': 'UTC'}
COMMON = ('companyId', 'operationId', 'snapshotId', 'mode')
FILENAME = r'[A-Za-z0-9_][A-Za-z0-9_.-]*\.[0-9]{6,}'
ROTATE_SECONDS = 300


class CollectionStopped(BaseException):
    pass


def identity(value):
    require(isinstance(value, str) and str(uuid.UUID(value)) == value and uuid.UUID(value).int != 0, 'invalid_uuid')
    return uuid.UUID(value).hex


def stamp(microseconds):
    epoch = datetime.datetime(1970, 1, 1, tzinfo=datetime.timezone.utc)
    return (epoch + datetime.timedelta(microseconds=microseconds)).isoformat().replace('+00:00', 'Z')


def target_time(value, engine):
    require(isinstance(value, str) and value.endswith('Z'), 'invalid_target_time')
    date = datetime.datetime.fromisoformat(value.replace('Z', '+00:00'))
    require(date.utcoffset() == datetime.timedelta(0), 'invalid_target_time')
    require(engine != 'mariadb' or date.microsecond == 0, 'mariadb_second_resolution_required')
    return int(date.timestamp()) * 1000000 + date.microsecond


def directory(parts, create=False, exclusive=False):
    descriptors = [os.open('/archive' if create else '/backups', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)]
    try:
        for i, part in enumerate(parts):
            if create:
                try:
                    os.mkdir(part, mode=0o700, dir_fd=descriptors[-1])
                except FileExistsError:
                    require(not (exclusive and i == len(parts) - 1), 'collection_exists')
                os.fsync(descriptors[-1])
            descriptors.append(os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=descriptors[-1]))
        return Path(f'/proc/self/fd/{descriptors[-1]}'), descriptors
    except BaseException:
        for fd in reversed(descriptors):
            os.close(fd)
        raise


def publish(root, name, value):
    stage = name + '.staging'
    native.write_json(root / stage, value)
    os.link(root / stage, root / name, follow_symlinks=False)
    (root / stage).unlink()
    fd = os.open(root, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
    return native.digest(root / name)


class Session:
    def __init__(self, request, engine, host='127.0.0.1', user='username', password='password'):
        fd, name = tempfile.mkstemp(dir=TEMP, suffix='.cnf')
        self.path = Path(name)
        self.client = 'mysql' if engine == 'mysql' else 'mariadb'
        self.binlog = 'mysqlbinlog' if engine == 'mysql' else 'mariadb-binlog'
        self.cancelled = None
        tls = 'ssl-mode=REQUIRED\n' if engine == 'mysql' else 'ssl=1\nssl-verify-server-cert=1\n'
        with os.fdopen(fd, 'w') as stream:
            stream.write('[client]\nuser=' + native.option(request[user]) + '\npassword=' + native.option(request[password])
                         + '\nhost=' + native.option(host) + '\nport=3306\nprotocol=tcp\n' + tls)

    def sql(self, query, headers=False):
        # SQL may contain a replication password: stdin only, never --execute/argv.
        with tempfile.TemporaryFile(dir=TEMP) as output, tempfile.TemporaryFile(dir=TEMP) as diagnostics:
            args = [self.client, f'--defaults-file={self.path}', '--batch', '--raw', '--connect-timeout=3']
            if not headers:
                args.append('--skip-column-names')
            process = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=output, stderr=diagnostics,
                                       env=ENV, start_new_session=True)
            try:
                data = query.encode('utf-8')
                if self.cancelled is None:
                    process.communicate(data, timeout=70)
                else:
                    deadline = time.monotonic() + 70
                    while True:
                        if self.cancelled():
                            raise CollectionStopped()
                        require(time.monotonic() < deadline, 'sql_session_failed')
                        try:
                            process.communicate(data, timeout=0.2)
                            break
                        except subprocess.TimeoutExpired:
                            data = None
                if process.returncode != 0:
                    diagnostics.seek(0)
                    error = re.search(rb'ERROR ([0-9]{1,5}) \(', diagnostics.read(4096))
                    raise native.Failure('sql_error_' + error[1].decode('ascii') if error else 'sql_session_failed')
                require(output.tell() <= native.LIMIT, 'sql_output_limit')
                output.seek(0)
                return output.read(native.LIMIT + 1).decode('utf-8').rstrip('\n')
            finally:
                kill(process)

    def ready(self):
        deadline = time.monotonic() + 90
        while True:
            try:
                require(self.sql('SELECT 1;') == '1', 'sql_session_failed')
                break
            except native.Failure:
                require(time.monotonic() < deadline, 'sql_session_unavailable')
                time.sleep(2)
        require(bool(self.sql("SHOW SESSION STATUS LIKE 'Ssl_cipher';").split('\t')[-1]), 'tls_required')

    def close(self):
        self.path.unlink(missing_ok=True)


def kill(process):
    if process is not None and process.poll() is None:
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                raise native.Failure('native_process_cleanup_failed')


def next_file(name):
    require(re.fullmatch(FILENAME, name) is not None and '..' not in name, 'invalid_binlog_name')
    prefix, number = name.rsplit('.', 1)
    return prefix + '.' + str(int(number) + 1).zfill(len(number))


def source_identity(session, manifest, engine):
    version = session.sql('SELECT VERSION();')
    require(version == manifest['serverVersion'], 'source_version_changed')
    settings = dict(line.split('\t', 1) for line in session.sql(
        "SHOW GLOBAL VARIABLES WHERE Variable_name IN ('server_id','binlog_format','binlog_checksum','log_bin','gtid_mode','bind_address','binlog_transaction_compression','log_bin_compress');").splitlines())
    require(settings.get('log_bin') == 'ON' and settings.get('binlog_format') == 'ROW'
            and settings.get('binlog_checksum') == 'CRC32', 'row_crc32_required')
    require(settings.get('binlog_transaction_compression', 'OFF') == 'OFF'
            and settings.get('log_bin_compress', 'OFF') == 'OFF', 'compressed_binlog_unsupported')
    require(settings.get('gtid_mode', 'OFF') == 'OFF', 'mysql_gtid_mode_unsupported')
    server_id = int(settings['server_id'])
    require(0 < server_id < 2**32, 'invalid_server_id')
    result = {'containerId': manifest['sourceContainerId'], 'serverId': server_id, 'serverVersion': version}
    if engine == 'mysql':
        result['serverUuid'] = str(uuid.UUID(session.sql('SELECT @@server_uuid;')))
    return result, settings


def binary_logs(session):
    result = []
    for line in session.sql('SHOW BINARY LOGS;').splitlines():
        columns = line.split('\t')
        require(len(columns) in (2, 3) and re.fullmatch(FILENAME, columns[0]) is not None
                and '..' not in columns[0] and columns[1].isdecimal(), 'invalid_binary_logs')
        require(len(columns) == 2 or columns[2] == 'No', 'encrypted_binlog_unsupported')
        result.append((columns[0], int(columns[1])))
    require(result, 'binary_logs_missing')
    for i in range(1, len(result)):
        require(next_file(result[i-1][0]) == result[i][0], 'binlog_gap')
    return result


def events(path, server_id, engine):
    """Validate framing, positions and CRC32 independently of native decoder."""
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), 'rb') as stream:
        require(stat.S_ISREG(os.fstat(stream.fileno()).st_mode), 'unsafe_binlog')
        require(stream.read(4) == b'\xfebin', 'invalid_binlog_magic')
        first = True
        while True:
            start = stream.tell()
            header = stream.read(19)
            if not header:
                break
            require(len(header) == 19, 'truncated_binlog')
            timestamp, kind, origin, size, end, flags = struct.unpack('<IBIIIH', header)
            # MariaDB leaves log_pos=0 on cached annotation/table-map/row events.
            # CRC32 + physical framing + the real XID end position still bind their bytes.
            cached_maria = engine == 'mariadb' and kind in (160, 19, 23, 24, 25, 30, 31, 32) and end == 0
            require(23 <= size <= 64 * 1024 * 1024 and (end == start + size or cached_maria) and origin == server_id, 'binlog_position_or_identity')
            body = stream.read(size - 19)
            require(len(body) == size - 19 and zlib.crc32(header + body[:-4]) == int.from_bytes(body[-4:], 'little'), 'binlog_checksum_failed')
            if first:
                require(kind == 15 and len(body) > 57 and body[-5] == 1 and not flags & 1
                        and body[56] == 19, 'binlog_not_closed_crc32')
                version = body[2:52].split(b'\0', 1)[0].decode('ascii')
                require(version.startswith('8.4.11' if engine == 'mysql' else '11.4.13-MariaDB'), 'binlog_version_changed')
                first = False
            yield {'start': start, 'end': start + size, 'type': kind, 'time': timestamp * 1000000, 'body': body[:-4]}
        require(not first, 'empty_binlog')


def transactions(path, start_position, server_id, engine, stop_at_ddl=False):
    # stop_at_ddl: return the verified groups committed before the first DDL plus that DDL's commit instant,
    # so the chain can still cover every transaction up to the statement that ends it.
    transaction = None
    boundary = start_position == 4
    last_commit = None
    rotate = None
    first_time, last_time = None, None
    groups = []
    format_time = None
    def ddl(start, commit):
        require(last_commit is None or commit >= last_commit, 'nonmonotonic_commit_time')
        return groups, {'formatTimestampUtc': stamp(format_time), 'firstEventTimestampUtc': stamp(first_time) if first_time else None,
                        'lastEventTimestampUtc': stamp(last_time) if last_time else None, 'rotateNext': None,
                        'ddlStartPosition': start, 'ddlCommitUtc': stamp(commit)}
    for event in events(path, server_id, engine):
        if event['type'] == 15:
            require(format_time is None and event['time'] > 0, 'binlog_epoch_missing')
            format_time = event['time']
        if event['time']:
            first_time = min(first_time or event['time'], event['time'])
            last_time = max(last_time or event['time'], event['time'])
        if event['start'] < start_position:
            require(event['end'] <= start_position, 'snapshot_position_not_boundary')
            boundary |= event['end'] == start_position
            continue
        kind, body = event['type'], event['body']
        require(boundary, 'snapshot_position_not_boundary')
        if kind in (33, 34, 162):
            require(transaction is None, 'nested_transaction')
            commit = None
            if engine == 'mysql':
                require(kind in (33, 34) and len(body) >= 49 and body[25] == 2, 'commit_timestamp_missing')
                commit = int.from_bytes(body[42:49], 'little') & ((1 << 55) - 1)
                require(commit > 0, 'commit_timestamp_missing')
            else:
                # MariaDB marks DDL groups with FL_DDL (32); their GTID event time is the commit instant.
                if stop_at_ddl and kind == 162 and len(body) >= 13 and body[12] & 32 and format_time is not None:
                    return ddl(event['start'], event['time'])
                require(kind == 162 and len(body) >= 13 and body[12] & 4 and not body[12] & 1, 'nontransactional_group')
            transaction = {'start': event['start'], 'commit': commit, 'tables': set(), 'rows': False, 'time': event['time']}
        elif kind == 2:
            require(transaction is not None and len(body) >= 13, 'statement_binlog_unsupported')
            db_length, status_length = body[8], int.from_bytes(body[11:13], 'little')
            query = body[13 + status_length + db_length + 1:]
            if stop_at_ddl and query != b'BEGIN' and engine == 'mysql' and not transaction['tables'] and format_time is not None:
                return ddl(transaction['start'], transaction['commit'])
            require(query == b'BEGIN', 'ddl_or_statement_unsupported')
        elif kind == 19:
            require(transaction is not None and len(body) >= 10, 'table_map_without_transaction')
            offset = 8
            db_length = body[offset]
            db = body[offset+1:offset+1+db_length].decode('utf-8')
            offset += db_length + 2
            table_length = body[offset]
            table = body[offset+1:offset+1+table_length].decode('utf-8')
            require(db not in ('mysql', 'sys', 'performance_schema', 'information_schema'), 'system_table_replay_unsupported')
            transaction['tables'].add((db, table))
        elif kind in (23, 24, 25, 30, 31, 32):
            require(transaction is not None and transaction['tables'], 'rows_without_transaction')
            transaction['rows'] = True
        elif kind == 16:
            require(transaction is not None and transaction['rows'], 'incomplete_transaction')
            commit = transaction['commit'] or event['time']
            require(commit >= transaction['time'] and (last_commit is None or commit >= last_commit), 'nonmonotonic_commit_time')
            transaction.update(end=event['end'], commit=commit)
            transaction['tables'] = sorted(transaction['tables'])
            groups.append(transaction)
            require(len(groups) <= 100000, 'transaction_limit')
            last_commit = commit
            transaction = None
        elif kind == 4:
            require(transaction is None and len(body) > 8 and int.from_bytes(body[:8], 'little') == 4, 'rotation_inside_transaction')
            rotate = body[8:].decode('ascii')
            next_file(rotate)
        elif kind in (15, 35, 161, 163):
            require(transaction is None, 'metadata_inside_transaction')
        elif kind in (29, 160):
            require(transaction is not None, 'annotation_without_transaction')
        else:
            raise native.Failure('unsupported_binlog_event')
        if transaction is not None:
            transaction['time'] = max(transaction['time'], event['time'])
    require(boundary and transaction is None and rotate == next_file(path.name), 'unsealed_or_incomplete_binlog')
    return groups, {'formatTimestampUtc': stamp(format_time), 'firstEventTimestampUtc': stamp(first_time) if first_time else None,
                    'lastEventTimestampUtc': stamp(last_time) if last_time else None, 'rotateNext': rotate}


def collect(request, engine, manifest, manifest_hash, session):
    identity(request['collectionId'])
    require(request['collectionId'] == request['operationId'], 'collection_operation_mismatch')
    require(request['sourceContainerId'] == manifest['sourceContainerId'] and request['manifestSha256'] == manifest_hash, 'source_snapshot_mismatch')
    origin, _ = source_identity(session, manifest, engine)
    initial = manifest['binlog']['file']
    available = dict(binary_logs(session))
    require(initial in available and 4 <= manifest['binlog']['position'] <= available[initial], 'initial_binlog_missing')
    root, descriptors = directory(('mysql-log-collections', identity(request['companyId']), identity(request['collectionId'])), True, True)
    receiver = None
    stopped = False
    sequence = 0
    head = None
    credentials_removed = False

    def append(kind, **extra):
        nonlocal sequence, head
        value = {'schemaVersion': 1, 'sequence': sequence, 'previousSha256': head,
                 'collectionId': request['collectionId'], 'kind': kind, **extra}
        head = publish(root, f'index.{sequence:08d}.json', value)
        sequence += 1

    def stop(signum, frame):
        nonlocal stopped
        stopped = True

    def check_stop():
        if stopped:
            raise CollectionStopped()

    def run(args, code):
        check_stop()
        process = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                   stderr=subprocess.DEVNULL, env=ENV, start_new_session=True,
                                   pass_fds=tuple(descriptors))
        deadline = time.monotonic() + 60
        try:
            while True:
                check_stop()
                require(time.monotonic() < deadline, code)
                try:
                    require(process.wait(timeout=0.2) == 0, code)
                    return
                except subprocess.TimeoutExpired:
                    pass
        finally:
            kill(process)

    def finish(kind, code=None):
        nonlocal credentials_removed
        kill(receiver)
        session.close()
        credentials_removed = True
        for name in ('streaming', 'incoming'):
            path = root / name
            if path.exists():
                shutil.rmtree(path)
        if kind == 'stopped':
            append('stopped', stoppedAtUtc=native.utc(), credentialsRemoved=True, activeLogExcluded=True)
        elif head is not None:
            append('failed', failedAtUtc=native.utc(), credentialsRemoved=True, code=code)

    try:
        lock = os.open(root / 'writer.lock', os.O_CREAT | os.O_EXCL | os.O_RDWR | os.O_NOFOLLOW, 0o600)
        descriptors.append(lock)
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        for name in ('streaming', 'incoming', 'sealed'):
            (root / name).mkdir(mode=0o700)
        genesis = {'schemaVersion': 1, 'collectionId': request['collectionId'], 'companyId': request['companyId'],
                   'snapshotId': request['snapshotId'], 'engine': engine, 'sourceIdentity': origin,
                   'manifestSha256': manifest_hash, 'binlog': manifest['binlog'], 'startedAtUtc': native.utc(),
                   'runtimeImageId': request['runtimeImageId'], 'checksum': 'CRC32', 'captureStartPosition': manifest['binlog']['position']}
        head = publish(root, 'collection.json', genesis)
        for sig in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
            signal.signal(sig, stop)
        session.cancelled = lambda: stopped
        args = [session.binlog, f'--defaults-file={session.path}', '--read-from-remote-server', '--raw', '--stop-never',
                '--verify-binlog-checksum', f'--start-position={manifest["binlog"]["position"]}',
                f'--result-file={root / "streaming"}/',
                ('--connection-server-id=' if engine == 'mysql' else '--stop-never-slave-server-id=') + str((uuid.UUID(request['collectionId']).int % (2**31 - 1)) + 1), initial]
        receiver = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                    env=ENV, start_new_session=True, pass_fds=tuple(descriptors))
        # Readiness means native receiver exists AND creates its initial stream file, not a one-off SQL query.
        deadline = time.monotonic() + 30
        while not (root / 'streaming' / initial).exists():
            check_stop()
            require(receiver.poll() is None and time.monotonic() < deadline, 'native_stream_start_failed')
            time.sleep(0.2)
        check_stop()
        print(json.dumps({'collectionId': request['collectionId'], 'snapshotId': request['snapshotId'],
                          'manifestSha256': manifest_hash, 'sourceContainerId': manifest['sourceContainerId'],
                          'state': 'collecting', 'continuous': True}), flush=True)
        expected = initial
        last_commit = None
        # Quiet sources only rotate at max_binlog_size: seal the active file periodically when it holds new events, so the
        # PITR window (and DDL detection) lags by at most ROTATE_SECONDS, like archive_timeout. The flush itself is never
        # written to the binlog. Without RELOAD the source keeps its native rotation.
        floor = None
        rotated_at = time.monotonic()
        rotation = True
        while not stopped:
            check_stop()
            require(receiver.poll() is None, 'native_stream_disconnected')
            require(source_identity(session, manifest, engine)[0] == origin, 'source_identity_changed')
            available = binary_logs(session)
            active, active_size = available[-1]
            if floor is None or floor[0] != active:
                floor = (active, active_size)
                rotated_at = time.monotonic()
            elif rotation and active_size > floor[1] and time.monotonic() - rotated_at >= ROTATE_SECONDS:
                rotated_at = time.monotonic()
                try:
                    session.sql('FLUSH NO_WRITE_TO_BINLOG BINARY LOGS;')
                except native.Failure:
                    rotation = False
                continue
            names = [item[0] for item in available]
            require(expected in names, 'binlog_gap_or_purged')
            for name, size in available[names.index(expected):-1]:
                check_stop()
                require(sequence < 9998, 'chain_limit')
                require(name == expected and 0 < size <= 1024 * 1024 * 1024, 'binlog_gap_or_limit')
                # Only a SQL-confirmed non-active file is downloaded for archival; streaming output is never sealed.
                run([session.binlog, f'--defaults-file={session.path}', '--read-from-remote-server', '--raw',
                            '--verify-binlog-checksum', '--start-position=4', f'--result-file={root / "incoming"}/', name],
                    'sealed_download_failed')
                check_stop()
                path = root / 'incoming' / name
                require(path.stat().st_size == size, 'sealed_size_mismatch')
                confirmed = binary_logs(session)
                require(name in dict(confirmed) and confirmed[-1][0] != name and dict(confirmed)[name] == size
                        and source_identity(session, manifest, engine)[0] == origin, 'source_log_changed_during_capture')
                groups, evidence = transactions(path, manifest['binlog']['position'] if name == initial else 4, origin['serverId'], engine, True)
                boundary = {key: evidence.pop(key) for key in ('ddlStartPosition', 'ddlCommitUtc') if key in evidence}
                check_stop()
                if name == initial:
                    require(target_time(evidence['formatTimestampUtc'], 'mysql') <= target_time(manifest['completedAt'], 'mysql'), 'initial_binlog_epoch_changed')
                run([session.binlog, '--no-defaults', '--verify-binlog-checksum', '--skip-force-if-open', str(path)],
                    'native_decoder_failed')
                if groups:
                    require(last_commit is None or groups[0]['commit'] >= last_commit, 'nonmonotonic_commit_time')
                    last_commit = groups[-1]['commit']
                file_hash = native.digest(path, sync=True)
                check_stop()
                # No cancellation point inside publication: finish the verified file + index,
                # or record failure; never acknowledge an unknown partial seal as stopped.
                os.link(path, root / 'sealed' / name, follow_symlinks=False)
                path.unlink()
                seal_fd = os.open(root / 'sealed', os.O_RDONLY | os.O_DIRECTORY)
                try:
                    os.fsync(seal_fd)
                finally:
                    os.close(seal_fd)
                append('ddl' if boundary else 'sealed', file=name, sizeBytes=size, sha256=file_hash, **evidence,
                       transactionCount=len(groups), firstCommitUtc=stamp(groups[0]['commit']) if groups else None,
                       lastCommitUtc=stamp(groups[-1]['commit']) if groups else None, sealedAtUtc=native.utc(), **boundary)
                if boundary:
                    raise native.Failure('ddl_or_statement_unsupported')
                (root / 'streaming' / name).unlink(missing_ok=True)
                expected = next_file(name)
            time.sleep(1)
        finish('stopped')
        return 0
    except CollectionStopped:
        finish('stopped')
        return 0
    except BaseException as error:
        finish('failed', str(error) if isinstance(error, native.Failure) else 'operations_runtime_failed')
        raise
    finally:
        kill(receiver)
        if not credentials_removed:
            session.close()
        shutil.rmtree(root / 'streaming', ignore_errors=True)
        shutil.rmtree(root / 'incoming', ignore_errors=True)
        for fd in reversed(descriptors):
            os.close(fd)


def chain(request, engine, manifest=None, manifest_hash=None, expected_sequence=None, allow_failed=False):
    root, descriptors = directory(('mysql-log-collections', identity(request['companyId']), identity(request['collectionId'])))
    try:
        genesis = ops.load(root / 'collection.json')
        ops.exact(genesis, ('schemaVersion', 'collectionId', 'companyId', 'snapshotId', 'engine', 'sourceIdentity',
                            'manifestSha256', 'binlog', 'startedAtUtc', 'runtimeImageId', 'checksum', 'captureStartPosition'))
        require(genesis['companyId'] == request['companyId'] and genesis['collectionId'] == request['collectionId']
                and genesis['snapshotId'] == request['snapshotId'] and genesis['engine'] == engine and genesis['checksum'] == 'CRC32', 'collection_identity_mismatch')
        if manifest is not None:
            require(genesis['manifestSha256'] == manifest_hash and genesis['binlog'] == manifest['binlog']
                    and genesis['sourceIdentity']['containerId'] == manifest['sourceContainerId'], 'collection_snapshot_mismatch')
        head = native.digest(root / 'collection.json')
        names = sorted(p.name for p in root.iterdir() if p.name.startswith('index.') and p.name.endswith('.json'))
        require(len(names) <= 10000, 'chain_limit')
        records = []
        for i, name in enumerate(names):
            require(name == f'index.{i:08d}.json', 'index_gap')
            if expected_sequence is not None and i > expected_sequence:
                break
            value = ops.load(root / name)
            common = ('schemaVersion', 'sequence', 'previousSha256', 'collectionId', 'kind')
            sealed = ('file', 'sizeBytes', 'sha256', 'formatTimestampUtc', 'firstEventTimestampUtc', 'lastEventTimestampUtc',
                      'rotateNext', 'transactionCount', 'firstCommitUtc', 'lastCommitUtc', 'sealedAtUtc')
            extra = {'sealed': sealed, 'ddl': sealed + ('ddlStartPosition', 'ddlCommitUtc'),
                     'stopped': ('stoppedAtUtc', 'credentialsRemoved', 'activeLogExcluded'),
                     'failed': ('failedAtUtc', 'credentialsRemoved', 'code')}
            require(value.get('kind') in extra, 'index_hash_chain_invalid')
            ops.exact(value, common + extra[value['kind']])
            require(type(value['schemaVersion']) is int and value['schemaVersion'] == 1 and type(value['sequence']) is int
                    and value['sequence'] == i and value['previousSha256'] == head
                    and value['collectionId'] == request['collectionId'] and value['kind'] in ('sealed', 'ddl', 'stopped', 'failed'), 'index_hash_chain_invalid')
            require(not records or records[-1]['kind'] == 'sealed' or (records[-1]['kind'] == 'ddl' and value['kind'] == 'failed'), 'index_after_terminal')
            head = native.digest(root / name)
            records.append(value)
        require(allow_failed or not records or records[-1]['kind'] != 'failed', 'collection_failed')
        return genesis, records, head, root, descriptors
    except BaseException:
        for fd in reversed(descriptors):
            os.close(fd)
        raise


def plan(request, engine, manifest, manifest_hash):
    cutoff = target_time(request['targetTimeUtc'], engine)
    require(cutoff >= target_time(manifest['completedAt'], 'mysql'), 'target_before_snapshot')
    sequence = request.get('planSequence')
    genesis, records, head, root, descriptors = chain(request, engine, manifest, manifest_hash, sequence, allow_failed=True)
    try:
        if 'planHeadSha256' in request:
            require(head == request['planHeadSha256'] and len(records) == sequence + 1, 'pitr_plan_changed')
        expected = manifest['binlog']['file']
        included = []
        covered = None
        previous = None
        excluded = False
        tables = set()
        transaction_count = 0
        for record in records:
            if record['kind'] not in ('sealed', 'ddl'):
                continue
            require(record['file'] == expected, 'binlog_gap')
            path = root / 'sealed' / expected
            require(path.stat().st_size == record['sizeBytes'] and native.digest(path) == record['sha256'], 'sealed_hash_mismatch')
            start = manifest['binlog']['position'] if expected == manifest['binlog']['file'] else 4
            groups, evidence = transactions(path, start, genesis['sourceIdentity']['serverId'], engine, record['kind'] == 'ddl')
            require(('ddlCommitUtc' in evidence) == (record['kind'] == 'ddl'), 'sealed_metadata_mismatch')
            if expected == manifest['binlog']['file']:
                require(target_time(evidence['formatTimestampUtc'], 'mysql') <= target_time(manifest['completedAt'], 'mysql'), 'initial_binlog_epoch_changed')
            require(all(record[key] == value for key, value in evidence.items()) and record['transactionCount'] == len(groups)
                    and record['firstCommitUtc'] == (stamp(groups[0]['commit']) if groups else None)
                    and record['lastCommitUtc'] == (stamp(groups[-1]['commit']) if groups else None), 'sealed_metadata_mismatch')
            end = None
            for group in groups:
                require(previous is None or group['commit'] >= previous, 'nonmonotonic_commit_time')
                previous = group['commit']
                covered = group['commit']
                if group['commit'] < cutoff:
                    require(not excluded, 'nonmonotonic_cutoff')
                    end = group['end']
                    transaction_count += 1
                    tables.update(tuple(pair) for pair in group['tables'])
                else:
                    excluded = True
            if end is not None:
                included.append({'file': expected, 'startPosition': start, 'stopPosition': end})
            if record['kind'] == 'ddl':
                # The DDL is never replayed: only instants up to its commit are covered.
                commit = target_time(record['ddlCommitUtc'], 'mysql')
                require(previous is None or commit >= previous, 'nonmonotonic_commit_time')
                covered = commit
                excluded = excluded or commit >= cutoff
                break
            expected = next_file(expected)
        require(covered is not None and covered >= cutoff and excluded, 'target_not_covered_by_sealed_transactions')
        return {'collectionId': request['collectionId'], 'manifestSha256': manifest_hash, 'planHeadSha256': head,
                'planSequence': len(records) - 1, 'targetTimeUtc': request['targetTimeUtc'], 'coveredThroughUtc': stamp(covered),
                'cutoffSemantics': 'commit-before-exclusive-utc', 'transactionCount': transaction_count,
                'files': included, 'tables': sorted(tables)}, root, descriptors
    except BaseException:
        for fd in reversed(descriptors):
            os.close(fd)
        raise


def coverage(request, engine, manifest, manifest_hash):
    # Read-only view of a running or stopped chain: the newest sealed commit bounds an exclusive UTC cut
    # (the native plan needs a commit at or after the cut), the snapshot completion is the lower bound.
    genesis, records, head, root, descriptors = chain(request, engine, manifest, manifest_hash, allow_failed=True)
    try:
        sealed = [r for r in records if r['kind'] in ('sealed', 'ddl')]
        last = records[-1]['kind'] if records else None
        commits = [r['ddlCommitUtc'] if r['kind'] == 'ddl' else r['lastCommitUtc'] for r in sealed
                   if r['kind'] == 'ddl' or r['lastCommitUtc'] is not None]
        print(json.dumps({'collectionId': request['collectionId'], 'snapshotId': request['snapshotId'],
                          'state': {'stopped': 'stopped', 'failed': 'failed'}.get(last, 'collecting'),
                          'code': records[-1]['code'] if last == 'failed' else None,
                          'sealedFiles': len(sealed), 'snapshotCompletedAtUtc': manifest['completedAt'],
                          'coverageEndUtc': commits[-1] if commits else None}, separators=(',', ':')), flush=True)
        return 0
    finally:
        for fd in reversed(descriptors):
            os.close(fd)


def quote(name):
    return '`' + name.replace('`', '``') + '`'


def literal(text):
    return 'CONVERT(0x' + text.encode('utf-8').hex() + ' USING utf8mb4)'


def fingerprint(session, database):
    # Aggregates only (no names or rows leave the runtime): object inventory, row counts and native checksums.
    digest = hashlib.sha256()
    tables = session.sql('SELECT TABLE_NAME, TABLE_TYPE FROM information_schema.TABLES WHERE TABLE_SCHEMA=' + literal(database)
                         + ' ORDER BY TABLE_NAME;')
    objects = rows = 0
    for line in [l for l in tables.splitlines() if l]:
        name, kind = line.split('\t')
        objects += 1
        digest.update(json.dumps(['table', name, kind]).encode())
        if kind == 'BASE TABLE':
            count = int(session.sql('SELECT COUNT(*) FROM ' + quote(database) + '.' + quote(name) + ';'))
            checksum = session.sql('CHECKSUM TABLE ' + quote(database) + '.' + quote(name) + ' EXTENDED;').split('\t')[-1]
            rows += count
            digest.update(json.dumps([count, checksum]).encode())
    for kind, query in (('routine', 'SELECT ROUTINE_TYPE, ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA='),
                        ('trigger', 'SELECT EVENT_OBJECT_TABLE, TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='),
                        ('event', 'SELECT EVENT_NAME, STATUS FROM information_schema.EVENTS WHERE EVENT_SCHEMA=')):
        for line in sorted(l for l in session.sql(query + literal(database) + ';').splitlines() if l):
            objects += 1
            digest.update(json.dumps([kind, line]).encode())
    return {'objects': objects, 'rows': rows, 'sha256': digest.hexdigest()}


DEFINER = re.compile(rb'DEFINER=(`[^`]*`|[^ @*]+)@(`[^`]*`|[^ *]+) ?')


def transfer(request, engine, mode):
    # export: from the isolated restored target (network namespace of the target, source credentials).
    # import: into the new, empty managed destination (its namespace and credentials). The dump is logical
    # and scoped to one database; DEFINER clauses are dropped so objects belong to the destination role.
    database = request['database']
    require(isinstance(database, str) and re.fullmatch(r'[a-zA-Z0-9_$-]{1,64}', database) is not None, 'invalid_database')
    require('/transfer' in Path('/proc/self/mountinfo').read_text(), 'transfer_mount_missing')
    path = Path('/transfer/dump.sql')
    session = Session(request, engine)
    process = None
    try:
        session.ready()
        if mode == 'export':
            require(session.sql('SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME=' + literal(database) + ';') == '1',
                    'source_database_missing')
            args = ['mysqldump' if engine == 'mysql' else 'mariadb-dump', f'--defaults-file={session.path}', '--single-transaction',
                    '--routines', '--triggers', '--events', '--no-tablespaces', '--skip-lock-tables', '--hex-blob',
                    '--default-character-set=utf8mb4']
            if engine == 'mysql':
                args.append('--set-gtid-purged=OFF')
            args.append(database)
            process = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                       env=ENV, start_new_session=True)
            hasher = hashlib.sha256()
            with open(path, 'xb') as output:
                for line in process.stdout:
                    line = DEFINER.sub(b'', line)
                    hasher.update(line)
                    output.write(line)
                output.flush()
                os.fsync(output.fileno())
            require(process.wait(timeout=3600) == 0, 'export_failed')
            os.chmod(path, 0o644)
            value = {'database': database, 'sha256': hasher.hexdigest(), 'sizeBytes': path.stat().st_size,
                     'dataset': fingerprint(session, database)}
        else:
            require(re.fullmatch(r'[a-f0-9]{64}', request['expectedSha256']) is not None and native.digest(path) == request['expectedSha256'],
                    'transfer_hash_mismatch')
            require(session.sql('SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=' + literal(database) + ';') == '0',
                    'destination_not_empty')
            with open(path, 'rb') as source:
                process = subprocess.Popen([session.client, f'--defaults-file={session.path}', '--binary-mode', database],
                                           stdin=source, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=ENV, start_new_session=True)
                require(process.wait(timeout=3600) == 0, 'import_failed')
            value = {'database': database, 'sha256': request['expectedSha256'], 'sizeBytes': path.stat().st_size,
                     'dataset': fingerprint(session, database)}
        print(json.dumps(value, separators=(',', ':')), flush=True)
        return 0
    finally:
        kill(process)
        session.close()


def replay(request, engine, manifest, manifest_hash, session):
    value, root, descriptors = plan(request, engine, manifest, manifest_hash)
    decoder = client = None
    try:
        session.ready()
        # The agent may start the isolated copy writable for replay (and re-open it read-only afterwards);
        # otherwise toggle read_only around the replay as before.
        writable = session.sql('SELECT @@global.read_only;') == '0'
        for db, table in value['tables']:
            literal = lambda s: "CONVERT(0x" + s.encode('utf-8').hex() + " USING utf8mb4)"
            require(session.sql('SELECT ENGINE FROM information_schema.TABLES WHERE TABLE_SCHEMA=' + literal(db)
                                + ' AND TABLE_NAME=' + literal(table) + ';') == 'InnoDB', 'non_innodb_replay_unsupported')
        if writable:
            pass
        elif engine == 'mysql':
            session.sql('SET GLOBAL super_read_only=OFF; SET GLOBAL read_only=OFF;')
        else:
            session.sql('SET GLOBAL read_only=OFF;')
        files = value['files']
        if files:
            args = [session.binlog, '--no-defaults', '--verify-binlog-checksum', '--skip-force-if-open', '--disable-log-bin',
                    f'--start-position={files[0]["startPosition"]}', f'--stop-position={files[-1]["stopPosition"]}']
            if engine == 'mysql':
                args.append('--skip-gtids')
            args += [str(root / 'sealed' / item['file']) for item in files]
            decoder = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                       env=ENV, start_new_session=True, pass_fds=tuple(descriptors))
            client = subprocess.Popen([session.client, f'--defaults-file={session.path}', '--binary-mode'], stdin=decoder.stdout,
                                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=ENV, start_new_session=True)
            decoder.stdout.close()
            require(client.wait(timeout=600) == 0 and decoder.wait(timeout=30) == 0, 'native_replay_failed')
        if writable:
            # The one-off replay account created by the agent for this isolated copy is removed with the replay.
            session.sql("DROP USER IF EXISTS 'dunckops_replay'@'127.0.0.1';")
        if not writable:
            session.sql('SET GLOBAL read_only=ON;' + (' SET GLOBAL super_read_only=ON;' if engine == 'mysql' else ''))
            require(session.sql('SELECT @@global.read_only;') == '1', 'target_not_readonly')
        value.pop('tables')
        value.update(snapshotId=request['snapshotId'], companyId=request['companyId'], operationId=request['operationId'],
                     engine=engine, state='replayed', completedAtUtc=native.utc(), sourceUnmodified=True)
        ops.report(request, value, 'pitr', '/archive')
        print(json.dumps(value, separators=(',', ':')), flush=True)
        return 0
    finally:
        kill(client)
        kill(decoder)
        for fd in reversed(descriptors):
            os.close(fd)


def replica_status(session, engine):
    text = session.sql('SHOW REPLICA STATUS;' if engine == 'mysql' else 'SHOW SLAVE STATUS;', True)
    if not text:
        return {}
    rows = text.splitlines()
    require(len(rows) == 2, 'multiple_replication_channels_unsupported')
    fields, values = rows[0].split('\t'), rows[1].split('\t')
    require(len(fields) == len(values), 'replication_status_shape_invalid')
    return dict(zip(fields, values))


def sql_literal(value):
    # CHANGE REPLICATION requires string literals, not hex expressions. Escape after selecting known SQL mode.
    return "'" + value.replace('\\', '\\\\').replace("'", "\\'") + "'"


def position(session, engine):
    text = session.sql('SHOW BINARY LOG STATUS;' if engine == 'mysql' else 'SHOW MASTER STATUS;')
    row = text.split('\t')
    require(len(row) >= 2 and re.fullmatch(FILENAME, row[0]) is not None and row[1].isdecimal(), 'source_position_unavailable')
    return row[0], int(row[1])


def behind(status, current, engine):
    file = status.get('Relay_Source_Log_File' if engine == 'mysql' else 'Relay_Master_Log_File', '')
    pos = status.get('Exec_Source_Log_Pos' if engine == 'mysql' else 'Exec_Master_Log_Pos', '')
    require(re.fullmatch(FILENAME, file) is not None and pos.isdecimal(), 'replica_position_unavailable')
    prefix, sequence = file.rsplit('.', 1)
    current_prefix, current_sequence = current[0].rsplit('.', 1)
    require(prefix == current_prefix, 'source_binlog_prefix_changed')
    return int(sequence) < int(current_sequence) or (sequence == current_sequence and int(pos) < current[1])


def replication(request, engine, manifest, manifest_hash, session):
    session.ready()
    mysql = engine == 'mysql'
    mode = request['mode']
    replica = 'REPLICA' if mysql else 'SLAVE'
    prefix = 'SOURCE' if mysql else 'MASTER'
    source = Session(request, engine, host='origin')
    phase = 'source'
    try:
        source.ready()
        origin, settings = source_identity(source, manifest, engine)
        require(origin['containerId'] == request['sourceContainerId'], 'source_snapshot_mismatch')
        require(session.sql('SELECT @@server_id;') != str(origin['serverId']), 'duplicate_server_id')
        phase = 'status'
        status = replica_status(session, engine)
        session.sql("SET SESSION sql_mode='';")
        if mode == 'standby-configure':
            require(not status and type(request['delaySeconds']) is int and 1 <= request['delaySeconds'] <= 86400, 'standby_not_fresh_or_invalid_delay')
            require(manifest['binlog']['file'] in dict(binary_logs(source)), 'initial_binlog_missing')
            options = [f'{prefix}_HOST=\'origin\'', f'{prefix}_PORT=3306',
                       f'{prefix}_USER={sql_literal(request["replicationUser"])}', f'{prefix}_PASSWORD={sql_literal(request["replicationPassword"])}',
                       f'{prefix}_LOG_FILE={sql_literal(manifest["binlog"]["file"])}', f'{prefix}_LOG_POS={manifest["binlog"]["position"]}',
                       f'{prefix}_DELAY={request["delaySeconds"]}', f'{prefix}_SSL=1']
            options += ['SOURCE_AUTO_POSITION=0'] if mysql else ['MASTER_USE_GTID=no', 'MASTER_SSL_VERIFY_SERVER_CERT=1']
            change = ('CHANGE REPLICATION SOURCE TO ' if mysql else 'CHANGE MASTER TO ') + ','.join(options) + ';'
            phase = 'change'
            session.sql("SET SESSION sql_mode=''; " + change + f' START {replica};')
            phase = 'status'
            deadline = time.monotonic() + 45
            while True:
                status = replica_status(session, engine)
                io = status.get('Replica_IO_Running' if mysql else 'Slave_IO_Running')
                sql = status.get('Replica_SQL_Running' if mysql else 'Slave_SQL_Running')
                if io == sql == 'Yes':
                    break
                require(status.get('Last_IO_Errno', '0') == '0' and status.get('Last_SQL_Errno', '0') == '0'
                        and time.monotonic() < deadline, 'replication_start_failed')
                time.sleep(1)
            require(int(status.get('SQL_Delay', '-1')) == request['delaySeconds']
                    and status.get('Source_SSL_Allowed' if mysql else 'Master_SSL_Allowed') == 'Yes'
                    and session.sql('SELECT @@global.read_only;') == '1', 'replica_configuration_unverified')
            value = {'state': 'standby', 'actualDelaySeconds': int(status['SQL_Delay']), 'ioRunning': True, 'sqlRunning': True,
                     'readOnly': True, 'tlsRequired': True, 'secondsBehindSource': status.get('Seconds_Behind_Source' if mysql else 'Seconds_Behind_Master'),
                     'remainingDelaySeconds': status.get('SQL_Remaining_Delay'), 'sourceContainerId': manifest['sourceContainerId']}
        else:
            require(status and status.get('Source_Host' if mysql else 'Master_Host') == 'origin'
                    and status.get('Source_SSL_Allowed' if mysql else 'Master_SSL_Allowed') == 'Yes'
                    and session.sql('SELECT @@global.read_only;') == '1', 'not_owned_active_standby')
            delay = int(status['SQL_Delay'])
            detached = False
            try:
                if request['catchUp']:
                    session.sql(f'STOP {replica}; ' + ('CHANGE REPLICATION SOURCE TO ' if mysql else 'CHANGE MASTER TO ') + f'{prefix}_DELAY=0; START {replica};')
                    watermark = position(source, engine)
                    wait = 'SOURCE_POS_WAIT' if mysql else 'MASTER_POS_WAIT'
                    result = session.sql(f'SELECT {wait}({sql_literal(watermark[0])},{watermark[1]},60);')
                    require(result.isdecimal(), 'catch_up_timeout')
                session.sql(f'STOP {replica};')
                status = replica_status(session, engine)
                loss = behind(status, position(source, engine), engine)
                require(not loss or request['allowDataLoss'] is True, 'data_loss_consent_required')
                session.sql(f'RESET {replica} ALL;')
                detached = True
                session.sql(('SET GLOBAL super_read_only=OFF; ' if mysql else '') + 'SET GLOBAL read_only=OFF;')
                require(not replica_status(session, engine) and session.sql('SELECT @@global.read_only;') == '0', 'promotion_unverified')
                value = {'state': 'promoted', 'readOnly': False, 'replicationDetached': True, 'dataLossRisk': loss,
                         'catchUpRequested': request['catchUp'], 'sourceFenced': False, 'sourceUnmodified': True,
                         'sourceContainerId': manifest['sourceContainerId']}
            except BaseException:
                if not detached:
                    session.sql(('CHANGE REPLICATION SOURCE TO ' if mysql else 'CHANGE MASTER TO ') + f'{prefix}_DELAY={delay}; START {replica};')
                raise
        value.update(companyId=request['companyId'], operationId=request['operationId'], snapshotId=request['snapshotId'],
                     manifestSha256=manifest_hash, targetContainerId=request['targetContainerId'], engine=engine, completedAtUtc=native.utc())
        phase = 'report'
        ops.report(request, value, 'standby' if mode == 'standby-configure' else 'promotion', '/archive')
        print(json.dumps(value, separators=(',', ':')), flush=True)
        return 0
    except native.Failure:
        raise
    except Exception:
        raise native.Failure('replication_' + phase + '_schema_failed')
    finally:
        source.close()


def abandon(request, engine):
    """Seal a collection whose collector died without a terminal record (host reboot, removal).
    The agent proved the collector container is gone; the free writer lock proves no writer remains."""
    ops.exact(request, ('companyId', 'operationId', 'collectionId', 'mode'))
    for key in ('companyId', 'operationId', 'collectionId'):
        identity(request[key])
    parts = ('mysql-log-collections', identity(request['companyId']), identity(request['collectionId']))
    root, descriptors = directory(parts)
    try:
        genesis = ops.load(root / 'collection.json')
    finally:
        for fd in reversed(descriptors):
            os.close(fd)
    genesis_request = dict(request, snapshotId=genesis.get('snapshotId'))
    _, records, head, _, descriptors = chain(genesis_request, engine, allow_failed=True)
    try:
        if not records or records[-1]['kind'] not in ('stopped', 'failed'):
            require('/archive' in Path('/proc/self/mountinfo').read_text(), 'archive_mount_missing')
            root, writable = directory(parts, create=True)
            descriptors += writable
            lock = os.open(root / 'writer.lock', os.O_RDWR | os.O_NOFOLLOW)
            descriptors.append(lock)
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                require(False, 'collector_still_writing')
            for name in ('streaming', 'incoming'):
                if (root / name).exists():
                    shutil.rmtree(root / name)
            publish(root, f'index.{len(records):08d}.json', {
                'schemaVersion': 1, 'sequence': len(records), 'previousSha256': head, 'collectionId': request['collectionId'],
                'kind': 'failed', 'failedAtUtc': native.utc(), 'credentialsRemoved': True, 'code': 'collector_not_running'})
        print(json.dumps({'collectionId': request['collectionId'], 'state': 'failed'}), flush=True)
        return 0
    finally:
        for fd in reversed(descriptors):
            os.close(fd)


def execute(request, engine):
    if request.get('mode') == 'abandon':
        return abandon(request, engine)
    mode = request['mode']
    extra = {
        'collect': ('collectionId', 'sourceContainerId', 'manifestSha256', 'runtimeImageId', 'username', 'password'),
        'collection-status': ('collectionId',),
        'pitr-plan': ('collectionId', 'targetTimeUtc', 'manifestSha256'),
        'replay': ('collectionId', 'targetTimeUtc', 'manifestSha256', 'planHeadSha256', 'planSequence', 'username', 'password'),
        'source-probe': ('manifestSha256', 'username', 'password'),
        'standby-configure': ('manifestSha256', 'sourceContainerId', 'targetContainerId', 'delaySeconds', 'username', 'password', 'replicationUser', 'replicationPassword'),
        'promote': ('manifestSha256', 'sourceContainerId', 'targetContainerId', 'catchUp', 'allowDataLoss', 'username', 'password'),
        'coverage': ('collectionId',),
        'export': ('manifestSha256', 'username', 'password', 'database'),
        'import': ('manifestSha256', 'username', 'password', 'database', 'expectedSha256')
    }
    ops.exact(request, COMMON + extra[mode])
    for key in ('companyId', 'operationId', 'snapshotId'):
        identity(request[key])
    if mode in ('collect', 'collection-status', 'pitr-plan', 'replay', 'coverage'):
        identity(request['collectionId'])
    # Reuse mount checks, but only report-producing modes need writable backup storage.
    ops.mounts('inspect')
    if mode in ('collect', 'replay', 'standby-configure', 'promote'):
        require('/archive' in Path('/proc/self/mountinfo').read_text(), 'archive_mount_missing')
    session = None
    descriptors = []
    try:
        if mode == 'collection-status':
            genesis, records, head, root, descriptors = chain(request, engine)
            require(records and records[-1]['kind'] == 'stopped' and records[-1]['credentialsRemoved'] is True, 'collector_not_cleanly_stopped')
            print(json.dumps({'collectionId': request['collectionId'], 'snapshotId': request['snapshotId'], 'state': 'stopped',
                              'headSha256': head, 'sealedFiles': sum(item['kind'] in ('sealed', 'ddl') for item in records),
                              'credentialsRemoved': True, 'activeLogExcluded': True}), flush=True)
            return 0
        manifest, manifest_hash, _, descriptors = ops.snapshot(request, engine)
        if mode == 'coverage':
            return coverage(request, engine, manifest, manifest_hash)
        require(manifest_hash == request['manifestSha256'], 'manifest_changed')
        if mode in ('export', 'import'):
            return transfer(request, engine, mode)
        if mode == 'pitr-plan':
            value, root, plan_descriptors = plan(request, engine, manifest, manifest_hash)
            try:
                value.pop('tables')
                print(json.dumps(value, separators=(',', ':')), flush=True)
            finally:
                for fd in reversed(plan_descriptors):
                    os.close(fd)
            return 0
        session = Session(request, engine)
        session.ready()
        if mode == 'collect':
            return collect(request, engine, manifest, manifest_hash, session)
        if mode == 'replay':
            return replay(request, engine, manifest, manifest_hash, session)
        if mode == 'source-probe':
            origin, settings = source_identity(session, manifest, engine)
            require(settings.get('bind_address') in ('', '*', '0.0.0.0', '::'), 'source_not_network_reachable')
            require(manifest['binlog']['file'] in dict(binary_logs(session)), 'initial_binlog_missing')
            print(json.dumps({'sourceIdentity': origin, 'tlsEncrypted': True}), flush=True)
            return 0
        return replication(request, engine, manifest, manifest_hash, session)
    finally:
        if session is not None:
            session.close()
        for fd in reversed(descriptors):
            os.close(fd)
