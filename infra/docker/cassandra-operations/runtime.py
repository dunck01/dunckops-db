"""Fail-closed Apache Cassandra 5.0 single-node keyspace operations. No raw native diagnostics escape.

snapshot        runs in the source network namespace: CQL (customer role) for schema/topology checks,
                local JMX (nodetool flush + snapshot) for a per-table consistent sstable snapshot, then copies
                the snapshot hard links from the read-only data volume and clears the native snapshot.
verify-restore  runs with network=none: starts a throwaway node on scratch storage, recreates the schema
                with the original table IDs (schema.cql WITH ID), imports the sstables (nodetool import) and
                reports a deterministic dataset digest. The target is always discarded.
start-log-collection  long-running collector in the source network namespace: moves archived commitlog
                segments (newer than the snapshot floor) into a sealed, hash-listed chain.
restore-pitr    verify-restore, then drain + restart with restore_point_in_time over the sealed segments
                (replay restricted to the keyspace tables) and a second dataset digest.
"""
import copy
import datetime as dt
import hashlib
import json
import os
import pathlib
import re
import shutil
import signal
import socket
import struct
import subprocess
import sys
import time
import uuid

from cassandra.auth import PlainTextAuthProvider
from cassandra.cluster import Cluster, ExecutionProfile, EXEC_PROFILE_DEFAULT
from cassandra.policies import WhiteListRoundRobinPolicy
from cassandra.query import SimpleStatement

ROOT = pathlib.Path('/backups/cassandra')
SOURCE = pathlib.Path('/source')
RAM = pathlib.Path('/run/cassandra-operations')
FORMAT = 'cassandra-keyspace-snapshot'
LOG_FORMAT = 'cassandra-sealed-commitlog-chain'
SEGMENT = re.compile(r'CommitLog-([0-9]{1,3})-([0-9]{1,19})\.log')
ARCHIVE_MARKER = '.dunckops-archive-v1'
# The isolated node never uses the default ports: restore-into shares the destination's network namespace.
ISO_CQL, ISO_STORAGE, ISO_SSL_STORAGE, ISO_JMX = 19042, 17000, 17001, 17199
IDENT = re.compile(r'[a-zA-Z][a-zA-Z0-9_]{0,47}')
stopping = False
children = []


class Rejected(Exception):
    pass


def require(value, code):
    if not value:
        raise Rejected(code)


def stop(*_):
    global stopping
    stopping = True
    for child in children:
        if child.poll() is None:
            child.terminate()


signal.signal(signal.SIGTERM, stop)
signal.signal(signal.SIGINT, stop)
os.umask(0o077)
os.environ['HOME'] = '/tmp'


def utc():
    return dt.datetime.now(dt.timezone.utc).isoformat()


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def fsync_dir(path):
    fd = os.open(path, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def atomic(path, value):
    temp = path.with_name(path.name + '.' + uuid.uuid4().hex + '.tmp')
    with temp.open('x', encoding='utf-8') as f:
        json.dump(value, f, separators=(',', ':'), sort_keys=True)
        f.flush()
        os.fsync(f.fileno())
    os.replace(temp, path)
    fsync_dir(path.parent)


def native(args, timeout=3600, capture=False, cleanup=False):
    """Native tools never write to the reply channel; output is only inspected, never forwarded."""
    require(cleanup or not stopping, 'cancelled')
    child = subprocess.Popen(args, stdout=subprocess.PIPE if capture else subprocess.DEVNULL,
                             stderr=subprocess.STDOUT if capture else subprocess.DEVNULL, text=capture)
    children.append(child)
    try:
        out, _ = child.communicate(timeout=timeout)
        require(child.returncode == 0 and (cleanup or not stopping), 'native_tool_failed')
        return out or ''
    except subprocess.TimeoutExpired:
        raise Rejected('native_tool_timeout')
    finally:
        if child.poll() is None:
            child.kill()
            child.wait()
        children.remove(child)


def nodetool(*args, capture=False, timeout=3600, cleanup=False, port=7199):
    return native(['nodetool', '-h', '127.0.0.1', '-p', str(port), *args], timeout=timeout, capture=capture, cleanup=cleanup)


def iso_nodetool(*args, **kwargs):
    return nodetool(*args, port=ISO_JMX, **kwargs)


def connect(username=None, password=None, port=9042):
    profile = ExecutionProfile(load_balancing_policy=WhiteListRoundRobinPolicy(['127.0.0.1']), request_timeout=120)
    cluster = Cluster(['127.0.0.1'], port=port, protocol_version=5, connect_timeout=10,
                      auth_provider=PlainTextAuthProvider(username, password) if username else None,
                      execution_profiles={EXEC_PROFILE_DEFAULT: profile}, control_connection_timeout=10)
    try:
        return cluster, cluster.connect()
    except Exception:
        cluster.shutdown()
        raise


def keyspace_name(p):
    ks = p.get('keyspace')
    require(isinstance(ks, str) and IDENT.fullmatch(ks) and not ks.lower().startswith('system'), 'invalid_keyspace')
    return ks


def tables(session, ks):
    rows = session.execute('SELECT table_name, id FROM system_schema.tables WHERE keyspace_name = %s', (ks,))
    result = sorted((r.table_name, str(r.id)) for r in rows)
    require(all(IDENT.fullmatch(name) for name, _ in result), 'unsupported_table_name')
    return result


def reject_counters(session, ks):
    rows = session.execute('SELECT type FROM system_schema.columns WHERE keyspace_name = %s', (ks,))
    require(not any(r.type == 'counter' for r in rows), 'cassandra_counter_tables_unsupported')


def source_state(session, table_list):
    try:
        row = session.execute("SELECT host_id, gossip_generation, truncated_at FROM system.local WHERE key = 'local'").one()
        require(row is not None and row.host_id is not None and row.gossip_generation is not None,
                'cassandra_source_state_unavailable')
        truncated = row.truncated_at or {}
        return {'hostId': str(row.host_id), 'generation': row.gossip_generation,
                'truncatedAt': {tid: bytes(truncated[uuid.UUID(tid)]).hex() if uuid.UUID(tid) in truncated else None
                                for _, tid in table_list}}
    except Rejected:
        raise
    except Exception:
        raise Rejected('cassandra_source_state_unavailable') from None


def unchanged_source(session, table_list, baseline):
    current = source_state(session, table_list)
    require(current['hostId'] == baseline['hostId'] and current['generation'] == baseline['generation'],
            'cassandra_node_restarted')
    require(current['truncatedAt'] == baseline['truncatedAt'], 'cassandra_truncate_detected')


def validate_source(session, ks):
    local = session.execute('SELECT release_version, partitioner, cluster_name FROM system.local').one()
    require(local is not None and re.fullmatch(r'5\.0\.[0-9]+', local.release_version or ''), 'unsupported_version')
    require(local.partitioner == 'org.apache.cassandra.dht.Murmur3Partitioner', 'unsupported_partitioner')
    require(session.execute('SELECT peer FROM system.peers_v2 LIMIT 1').one() is None, 'single_node_required')
    require(session.execute('SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = %s',
                            (ks,)).one() is not None, 'keyspace_not_found')
    # Views, triggers and user functions need a different recovery protocol; refuse instead of degrading.
    for table in ('views', 'triggers', 'functions', 'aggregates'):
        require(session.execute(f'SELECT keyspace_name FROM system_schema.{table} WHERE keyspace_name = %s LIMIT 1',
                                (ks,)).one() is None, f'{table}_not_supported')
    return local.release_version


def statements(text):
    """Split schema CQL on statement terminators outside quotes/comments."""
    out, buf, i, quote = [], [], 0, None
    while i < len(text):
        c = text[i]
        if quote:
            buf.append(c)
            if text.startswith(quote, i):
                if len(quote) == 2:
                    buf.append(text[i + 1])
                    i += 1
                quote = None
            i += 1
            continue
        if text.startswith('--', i) or text.startswith('//', i):
            end = text.find('\n', i)
            i = len(text) if end < 0 else end
            continue
        if text.startswith('/*', i):
            end = text.find('*/', i + 2)
            require(end >= 0, 'schema_parse_failed')
            i = end + 2
            continue
        if c in ("'", '"') or text.startswith('$$', i):
            quote = '$$' if text.startswith('$$', i) else c
            buf.append(text[i:i + len(quote)])
            i += len(quote)
            continue
        if c == ';':
            stmt = ''.join(buf).strip()
            if stmt:
                out.append(stmt)
            buf = []
        else:
            buf.append(c)
        i += 1
    require(quote is None and not ''.join(buf).strip(), 'schema_parse_failed')
    return out


def segment_id(name):
    m = SEGMENT.fullmatch(name)
    return int(m.group(2)) if m else None


def commitlog_floor():
    """Oldest live segment before flush: every later write lands in this or a newer segment."""
    ids = [segment_id(f.name) for f in (SOURCE / 'commitlog').iterdir() if segment_id(f.name) is not None]
    require(ids, 'commitlog_unreadable')
    return min(ids)


def archiving_enabled():
    archive = SOURCE / 'commitlog_archive'
    return archive.is_dir() and not archive.is_symlink() and (archive / ARCHIVE_MARKER).is_file()


def table_dir(name, table_id):
    return f'{name}-{uuid.UUID(table_id).hex}'


def snapshot(q, home):
    p = q['parameters']
    ks = keyspace_name(p)
    cluster, session = connect(p['username'], p['password'])
    final = home / 'snapshots' / q['operationId']
    final.parent.mkdir(parents=True, exist_ok=True)
    require(not final.exists(), 'snapshot_exists')
    stage = final.with_name(final.name + '.staging')
    stage.mkdir()
    tag = 'dunckops-' + q['operationId']
    tagged = False
    snapshot_ready = False
    cleanup_report = home / 'reports' / (q['operationId'] + '-cleanup.json')
    orphan_record = {'code': 'cassandra_snapshot_cleanup_failed', 'snapshotTag': tag,
                     'snapshotId': q['operationId'], 'sourceContainerId': q['sourceContainerId'],
                     'snapshotRelativePath': str(final.relative_to(home)), 'cataloged': False,
                     'orphanSnapshot': True, 'state': 'cleanup_pending', 'recordedAtUtc': utc()}
    try:
        version = validate_source(session, ks)
        before = tables(session, ks)
        if not before:
            return None  # An observation without snapshot/flush effects; the durable job waits for schema.
        reject_counters(session, ks)
        baseline = source_state(session, before)
        cluster.refresh_schema_metadata()
        schema = cluster.metadata.keyspaces[ks].export_as_string()
        archiving = archiving_enabled()
        floor = commitlog_floor()
        started = utc()
        nodetool('flush', '--', ks)
        tagged = True
        nodetool('snapshot', '-t', tag, '--', ks)
        # Schema change during the snapshot would make table IDs/columns ambiguous for import and replay.
        require(tables(session, ks) == before, 'schema_changed_during_snapshot')
        reject_counters(session, ks)
        unchanged_source(session, before, baseline)
        data = SOURCE / 'data' / ks
        require(data.is_dir() and not data.is_symlink(), 'unsupported_source_layout')
        artifacts = []
        (stage / 'data').mkdir()
        for name, table_id in before:
            native_dir = data / table_dir(name, table_id) / 'snapshots' / tag
            require(native_dir.is_dir() and not native_dir.is_symlink(), 'snapshot_table_missing')
            require((native_dir / 'schema.cql').is_file(), 'snapshot_schema_missing')
            target = stage / 'data' / table_dir(name, table_id)
            for f in sorted(native_dir.rglob('*')):
                require(not f.is_symlink(), 'snapshot_path_invalid')
                rel = f.relative_to(native_dir)
                require(all(re.fullmatch(r'[A-Za-z0-9._-]{1,200}', part) for part in rel.parts), 'snapshot_path_invalid')
                if f.is_dir():
                    (target / rel).mkdir(parents=True, exist_ok=True)
                    continue
                (target / rel).parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(f, target / rel)
                with (target / rel).open('rb') as copied:
                    os.fsync(copied.fileno())
                path = target / rel
                artifacts.append({'path': str(path.relative_to(stage)), 'sizeBytes': path.stat().st_size,
                                  'sha256': digest(path)})
        (stage / 'keyspace.cql').write_text(schema, encoding='utf-8')
        artifacts.append({'path': 'keyspace.cql', 'sizeBytes': (stage / 'keyspace.cql').stat().st_size,
                          'sha256': digest(stage / 'keyspace.cql')})
        manifest = {'schemaVersion': 1, 'engine': 'cassandra', 'format': FORMAT, 'scope': 'keyspace',
                    'companyId': q['companyId'], 'snapshotId': q['operationId'], 'keyspace': ks,
                    'sourceContainerId': q['sourceContainerId'], 'runtimeImageId': q['runtimeImageId'],
                    'serverVersion': version, 'snapshotTag': tag, 'startedAtUtc': started, 'completedAtUtc': utc(),
                    'tables': [{'name': n, 'id': i} for n, i in before], 'artifacts': artifacts,
                    'commitlogArchiving': archiving, 'commitlogFloorSegmentId': floor, 'sourceState': baseline,
                    'encrypted': False, 'restoreValidated': False, 'crossTableAtomic': False}
        atomic(stage / 'manifest.json', manifest)
        # Persist orphan evidence BEFORE publishing. A full disk or crash after rename cannot leave
        # an uncataloged snapshot without a report; successful native cleanup removes the report.
        cleanup_report.parent.mkdir(exist_ok=True)
        atomic(cleanup_report, orphan_record)
        os.rename(stage, final)
        fsync_dir(final.parent)
        result = {'snapshotId': q['operationId'], 'keyspace': ks, 'tableCount': len(before),
                  'manifestSha256': digest(final / 'manifest.json'), 'format': FORMAT, 'startedAtUtc': started}
        snapshot_ready = True
        return result
    finally:
        if tagged:
            try:
                nodetool('clearsnapshot', '-t', tag, '--', ks, timeout=30, cleanup=True)
                if snapshot_ready or not final.exists():
                    cleanup_report.unlink(missing_ok=True)
                    if cleanup_report.parent.exists():
                        fsync_dir(cleanup_report.parent)
                else:
                    orphan_record.update(state='orphan_snapshot', nativeSnapshotCleared=True)
                    atomic(cleanup_report, orphan_record)
            except Exception:
                # Always report cleanup failure, even if full backup storage prevents writing evidence.
                try:
                    cleanup_report.parent.mkdir(exist_ok=True)
                    orphan_record.update(state='cleanup_failed', orphanSnapshot=final.exists(), recordedAtUtc=utc())
                    atomic(cleanup_report, orphan_record)
                except Exception:
                    pass  # The stable reply code and operation ID still identify the retained native tag.
                try:
                    cluster.shutdown()
                finally:
                    shutil.rmtree(stage, ignore_errors=True)
                    raise Rejected('cassandra_snapshot_cleanup_failed') from None
        cluster.shutdown()
        if stage.exists():
            shutil.rmtree(stage)


def load_snapshot(home, snapshot_id):
    base = home / 'snapshots' / snapshot_id
    manifest = json.loads((base / 'manifest.json').read_text())
    require(manifest.get('snapshotId') == snapshot_id and manifest.get('companyId') == home.name and
            manifest.get('engine') == 'cassandra' and manifest.get('format') == FORMAT, 'snapshot_identity_invalid')
    keyspace_name(manifest)
    dirs = {table_dir(t['name'], t['id']) for t in manifest['tables']}
    expected = {a['path'] for a in manifest['artifacts']}
    actual = {str(f.relative_to(base)) for f in base.rglob('*') if f.is_file() and f != base / 'manifest.json'}
    require(expected == actual and 'keyspace.cql' in expected, 'snapshot_artifacts_invalid')
    for a in manifest['artifacts']:
        path = pathlib.PurePosixPath(a['path'])
        require(not path.is_absolute() and '..' not in path.parts and
                (a['path'] == 'keyspace.cql' or (path.parts[0] == 'data' and len(path.parts) >= 3 and path.parts[1] in dirs)),
                'snapshot_path_invalid')
        f = base / path
        require(not f.is_symlink() and f.stat().st_size == a['sizeBytes'] and digest(f) == a['sha256'],
                'snapshot_hash_mismatch')
    for d in dirs:
        require((base / 'data' / d / 'schema.cql').is_file(), 'snapshot_schema_missing')
    return base, manifest


def configure_target(scratch):
    conf = RAM / 'conf'
    shutil.copytree('/etc/cassandra', conf)
    for sub in ('data', 'commitlog', 'saved_caches', 'hints', 'cdc_raw', 'logs'):
        (scratch / sub).mkdir(parents=True)
    yaml = (conf / 'cassandra.yaml').read_text()
    replace = {
        'listen_address': '127.0.0.1', 'rpc_address': '127.0.0.1', 'commitlog_directory': str(scratch / 'commitlog'),
        'saved_caches_directory': str(scratch / 'saved_caches'), 'hints_directory': str(scratch / 'hints'),
        'cdc_raw_directory': str(scratch / 'cdc_raw'), 'cluster_name': "'dunckops-restore'", 'start_native_transport': 'true',
        'num_tokens': '16', 'native_transport_port': str(ISO_CQL), 'storage_port': str(ISO_STORAGE),
        'ssl_storage_port': str(ISO_SSL_STORAGE)}
    lines = []
    for line in yaml.splitlines():
        key = re.match(r'#?\s?([a-z_]+):', line)
        if key and key.group(1) in replace and not line.startswith(' '):
            continue
        if re.match(r'#?\s?data_file_directories:', line):
            continue
        lines.append(line)
    text = '\n'.join(lines)
    text = re.sub(r'- seeds: ".*"', f'- seeds: "127.0.0.1:{ISO_STORAGE}"', text)
    text += '\n' + '\n'.join(f'{k}: {v}' for k, v in replace.items())
    text += f'\ndata_file_directories:\n    - {scratch / "data"}\n'
    (conf / 'cassandra.yaml').write_text(text)
    env_sh = conf / 'cassandra-env.sh'
    env_text = env_sh.read_text()
    require('JMX_PORT="7199"' in env_text, 'target_start_failed')
    env_sh.write_text(env_text.replace('JMX_PORT="7199"', f'JMX_PORT="{ISO_JMX}"'))
    return conf


def start_target(scratch, conf=None, extra_jvm=''):
    conf = conf or configure_target(scratch)
    env = dict(os.environ, CASSANDRA_CONF=str(conf), CASSANDRA_LOG_DIR=str(scratch / 'logs'),
               MAX_HEAP_SIZE='768M', HEAP_NEWSIZE='160M', LOCAL_JMX='yes', TZ='UTC', JVM_EXTRA_OPTS=extra_jvm)
    server = subprocess.Popen(['cassandra', '-f', '-R'], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    children.append(server)
    deadline = time.monotonic() + 600
    while time.monotonic() < deadline:
        require(server.poll() is None and not stopping, 'target_start_failed')
        try:
            with socket.create_connection(('127.0.0.1', ISO_CQL), timeout=2):
                break
        except OSError:
            time.sleep(2)
    else:
        raise Rejected('target_start_failed')
    for _ in range(30):
        try:
            cluster, session = connect(port=ISO_CQL)
            return server, conf, cluster, session
        except Exception:
            require(server.poll() is None, 'target_start_failed')
            time.sleep(2)
    raise Rejected('target_start_failed')


def stop_target(server):
    if server is None:
        return
    server.terminate()
    try:
        server.wait(timeout=60)
    except subprocess.TimeoutExpired:
        server.kill()
        server.wait()
    children.remove(server)


def restore_schema(session, base, manifest):
    ks = manifest['keyspace']
    require(session.execute('SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = %s',
                            (ks,)).one() is None, 'target_not_empty')
    # Isolated single node: replication is target-local, never copied from the source topology.
    session.execute(f"CREATE KEYSPACE \"{ks}\" WITH replication = {{'class': 'SimpleStrategy', 'replication_factor': 1}}")
    for t in manifest['tables']:
        for stmt in statements((base / 'data' / table_dir(t['name'], t['id']) / 'schema.cql').read_text()):
            head = stmt.lstrip().upper()
            require(head.startswith(('CREATE TABLE', 'CREATE TYPE', 'CREATE INDEX', 'CREATE CUSTOM INDEX', 'ALTER TABLE')),
                    'schema_statement_not_allowed')
            session.execute(SimpleStatement(stmt, fetch_size=None))
    restored = tables(session, ks)
    require(restored == sorted((t['name'], t['id']) for t in manifest['tables']), 'schema_restore_mismatch')


def import_tables(base, manifest, scratch):
    ks = manifest['keyspace']
    for t in manifest['tables']:
        source = base / 'data' / table_dir(t['name'], t['id'])
        staging = scratch / 'import' / table_dir(t['name'], t['id'])
        staging.mkdir(parents=True)
        # Secondary index sstables are rebuilt by import; only base table components are staged.
        for f in source.iterdir():
            if f.is_file() and f.name not in ('schema.cql', 'manifest.json'):
                shutil.copyfile(f, staging / f.name)
        if not any(staging.iterdir()):
            continue
        out = iso_nodetool('import', '--', ks, t['name'], str(staging), capture=True)
        require('failed' not in out.lower(), 'sstable_import_failed')
        require(not any(p.name.endswith('-Data.db') for p in staging.iterdir()), 'sstable_import_incomplete')


def dataset(session, ks, with_ids=True):
    """Deterministic digest: token order, then clustering order, same driver both sides.

    restore-into compares an isolated node with a new keyspace whose tables get new IDs: digest names only."""
    h = hashlib.sha256()
    count = 0
    names = tables(session, ks)
    for name, table_id in names:
        h.update((f'\x00table:{name}:{table_id}\x00' if with_ids else f'\x00table:{name}\x00').encode())
        stmt = SimpleStatement(f'SELECT JSON * FROM "{ks}"."{name}"', fetch_size=1000)
        for row in session.execute(stmt, timeout=600):
            h.update(row[0].encode('utf-8'))
            h.update(b'\n')
            count += 1
    return {'tables': len(names), 'rows': count, 'sha256': h.hexdigest()}


def shadow_pre_snapshot_truncations(session, ks, manifest, floor):
    """Native replay skips mutations older than a truncation only on the node that truncated.

    The disposable node has no truncation record, so writes made before a TRUNCATE that precedes the base
    snapshot (still present in segments >= floor) would come back. Re-apply each such truncation as a partition
    deletion at the truncation instant: older cells are shadowed, later writes (newer timestamps) survive.
    """
    truncated = manifest['sourceState']['truncatedAt']
    tables_meta = session.cluster.metadata.keyspaces[ks].tables
    for t in manifest['tables']:
        record = truncated.get(t['id'])
        if record is None:
            continue
        raw = bytes.fromhex(record)
        require(len(raw) == 20, 'cassandra_source_state_unavailable')
        segment, _position, truncated_ms = struct.unpack('>qiq', raw)
        if segment < floor:
            continue  # Every mutation before this truncation lives in segments the chain never replays.
        keys = [c.name for c in tables_meta[t['name']].partition_key]
        require(keys and all(IDENT.fullmatch(k) for k in keys), 'unsupported_table_name')
        cols = ', '.join(f'"{k}"' for k in keys)
        delete = session.prepare(f'DELETE FROM "{ks}"."{t["name"]}" USING TIMESTAMP ? WHERE ' +
                                 ' AND '.join(f'"{k}" = ?' for k in keys))
        # +999 µs: never resurrect a cell written in the truncation millisecond before it ran.
        stamp = truncated_ms * 1000 + 999
        rows = session.execute(SimpleStatement(f'SELECT DISTINCT {cols} FROM "{ks}"."{t["name"]}"', fetch_size=1000),
                               timeout=600)
        for row in rows:
            session.execute(delete, (stamp, *row), timeout=60)


UTC_SECONDS = re.compile(r'[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z')


def parse_utc(text):
    require(isinstance(text, str) and UTC_SECONDS.fullmatch(text), 'utc_whole_seconds_required')
    return dt.datetime.fromisoformat(text.replace('Z', '+00:00'))


def iso_seconds(epoch):
    return dt.datetime.fromtimestamp(int(epoch), dt.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')


def load_collection(home, collection_id, base, manifest):
    path = home / 'collections' / collection_id
    # atomic() replaces the manifest only after immutable segments have been fsynced.
    # Read it once: later collector appends cannot enlarge this restore's sealed view.
    log = json.loads((path / 'manifest.json').read_text())
    require(log.get('state') in ('collecting', 'stopped') and log.get('companyId') == home.name and log.get('collectionId') == collection_id and
            log.get('snapshotId') == manifest['snapshotId'] and log.get('format') == LOG_FORMAT and
            log.get('snapshotManifestSha256') == digest(base / 'manifest.json'), 'collection_not_sealed_or_invalid')
    previous = None
    for index, a in enumerate(log['segments']):
        name = a['path'][9:]
        require(a['path'] == '%08d-%s' % (index, name) and segment_id(name) == a['segmentId'] and
                a['segmentId'] == (log['floorSegmentId'] if previous is None else previous + 1),
                'segment_chain_invalid')
        f = path / a['path']
        require(not f.is_symlink() and f.stat().st_size == a['sizeBytes'] and digest(f) == a['sha256'],
                'segment_hash_mismatch')
        previous = a['segmentId']
    require(len(log['segments']) >= 2 and log.get('coverageEndUtc'), 'collection_empty')
    parse_utc(log['coverageEndUtc'])
    return path, log


def schema_for_target(cluster, ks, target_ks):
    """CREATE TYPE/TABLE/INDEX statements of the reconstructed keyspace, renamed to the destination keyspace.

    The destination keeps its own keyspace (replication, grants) and gets fresh table IDs."""
    cluster.refresh_schema_metadata()
    meta = copy.deepcopy(cluster.metadata.keyspaces[ks])
    meta.name = target_ks
    for user_type in meta.user_types.values():
        user_type.keyspace = target_ks
    for table in meta.tables.values():
        table.keyspace_name = target_ks
        for index in table.indexes.values():
            index.keyspace_name = target_ks
    require(not meta.views and not meta.functions and not meta.aggregates, 'views_not_supported')
    out = []
    for stmt in statements(meta.export_as_string()):
        head = stmt.lstrip().upper()
        if head.startswith('CREATE KEYSPACE'):
            continue
        require(head.startswith(('CREATE TABLE', 'CREATE TYPE', 'CREATE INDEX', 'CREATE CUSTOM INDEX')),
                'schema_statement_not_allowed')
        out.append(stmt)
    return out


def restore_into(q, p, ks, iso_cluster, iso_session, scratch):
    """Load the reconstructed keyspace into a new managed Cassandra database (destination keyspace, same data)."""
    target_ks = keyspace_name(p)
    schema = schema_for_target(iso_cluster, ks, target_ks)
    iso_nodetool('flush', '--', ks, timeout=1800)
    restored = dataset(iso_session, ks, with_ids=False)
    # The importer reads the directory above <table>-<id> as a keyspace name: no hyphens allowed there.
    stage = SOURCE / 'dunckops-import' / uuid.UUID(q['operationId']).hex
    owner = SOURCE.stat()
    target_cluster = None
    try:
        target_cluster, target = connect(p['username'], p['password'])
        require(target.execute('SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = %s',
                               (target_ks,)).one() is not None, 'keyspace_not_found')
        require(not tables(target, target_ks), 'target_not_empty')
        for stmt in schema:
            target.execute(SimpleStatement(stmt, fetch_size=None), timeout=120)
        require(not stage.exists(), 'scratch_exists')
        stage.mkdir(parents=True)
        for path in (stage.parent, stage):
            os.chown(path, owner.st_uid, owner.st_gid)
        target_ids = dict(tables(target, target_ks))
        for name, table_id in tables(iso_session, ks):
            source_dir = scratch / 'data' / ks / table_dir(name, table_id)
            files = [f for f in source_dir.iterdir() if f.is_file() and not f.is_symlink()] if source_dir.is_dir() else []
            if not any(f.name.endswith('-Data.db') for f in files):
                continue
            require(name in target_ids, 'schema_restore_mismatch')
            # The importer identifies sstables by a <table>-<id> directory, as on the isolated node.
            staging = stage / table_dir(name, target_ids[name])
            staging.mkdir()
            os.chown(staging, owner.st_uid, owner.st_gid)
            for f in files:
                shutil.copyfile(f, staging / f.name)
                os.chown(staging / f.name, owner.st_uid, owner.st_gid)
            # The destination sees its own volume at /var/lib/cassandra (mounted here as /source).
            out = nodetool('import', '--', target_ks, name, f'/var/lib/cassandra/dunckops-import/{stage.name}/{staging.name}',
                           capture=True, timeout=3600)
            require('failed' not in out.lower(), 'sstable_import_failed')
            require(not any(f.name.endswith('-Data.db') for f in staging.iterdir()), 'sstable_import_incomplete')
        loaded = dataset(target, target_ks, with_ids=False)
        require(loaded == restored, 'restore_target_mismatch')
        return target_ks, restored, loaded
    finally:
        if target_cluster is not None:
            target_cluster.shutdown()
        shutil.rmtree(stage, ignore_errors=True)


def verify(q, home):
    p = q['parameters']
    base, manifest = load_snapshot(home, p['snapshotId'])
    into = q['operation'] == 'restore-into'
    pitr = q['operation'] == 'restore-pitr' or into and p.get('collectionId') is not None
    if pitr:
        path, log = load_collection(home, p['collectionId'], base, manifest)
        target = parse_utc(p['targetTimeUtc'])
        # Base sstables already hold every write up to the snapshot; replay cannot remove them.
        require(dt.datetime.fromisoformat(manifest['completedAtUtc']) < target <= parse_utc(log['coverageEndUtc']),
                'target_outside_coverage')
    scratch = home / 'scratch' / q['operationId']
    require(not scratch.exists(), 'scratch_exists')
    server = cluster = None
    ks = manifest['keyspace']
    try:
        server, conf, cluster, session = start_target(scratch)
        restore_schema(session, base, manifest)
        import_tables(base, manifest, scratch)
        base_data = dataset(session, ks)
        restored = base_data
        if pitr:
            segments = scratch / 'replay'
            segments.mkdir()
            for a in log['segments']:
                copied = segments / a['path'][9:]
                shutil.copyfile(path / a['path'], copied)
                require(copied.stat().st_size == a['sizeBytes'] and digest(copied) == a['sha256'],
                        'segment_hash_mismatch')
            cluster.shutdown()
            cluster = None
            iso_nodetool('drain', timeout=600)
            stop_target(server)
            server = None
            (conf / 'commitlog_archiving.properties').write_text(
                'archive_command=\nrestore_command=/bin/cp -f %from %to\n'
                f'restore_directories={segments}\n'
                f'restore_point_in_time={target.strftime("%Y:%m:%d %H:%M:%S")}\nprecision=MICROSECONDS\n')
            # Only this keyspace replays: source system/auth mutations never touch the target node.
            replay = ','.join(f'{ks}.{t["name"]}' for t in manifest['tables'])
            server, conf, cluster, session = start_target(scratch, conf, f'-Dcassandra.replayList={replay}')
            shadow_pre_snapshot_truncations(session, ks, manifest, log['floorSegmentId'])
            restored = dataset(session, ks)
        else:
            require(dataset(session, ks) == base_data, 'dataset_not_stable')
        if into:
            target_ks, restored_rows, loaded = restore_into(q, p, ks, cluster, session, scratch)
            report = {'schemaVersion': 1, 'operationId': q['operationId'], 'snapshotId': p['snapshotId'],
                      'snapshotManifestSha256': digest(base / 'manifest.json'), 'keyspace': ks, 'targetKeyspace': target_ks,
                      'targetBoundary': 'inclusive-instant' if pitr else 'inclusive-base', 'validatedAtUtc': utc(),
                      'restoredDataset': restored_rows, 'targetDataset': loaded,
                      'collectionId': p['collectionId'] if pitr else None, 'targetTimeUtc': p['targetTimeUtc'] if pitr else None,
                      'segmentsReplayed': len(log['segments']) if pitr else 0}
            reports = home / 'reports'
            reports.mkdir(exist_ok=True)
            require(not (reports / (q['operationId'] + '.json')).exists(), 'report_exists')
            atomic(reports / (q['operationId'] + '.json'), report)
            return report
        report = {'schemaVersion': 1, 'operationId': q['operationId'], 'snapshotId': p['snapshotId'],
                  'snapshotManifestSha256': digest(base / 'manifest.json'), 'keyspace': ks,
                  'targetBoundary': 'inclusive-instant' if pitr else 'inclusive-base', 'validatedAtUtc': utc(),
                  'isolated': True, 'targetRetained': False, 'baseDataset': base_data, 'restoredDataset': restored,
                  'nativeRestoreSucceeded': True}
        if pitr:
            report.update({'collectionId': p['collectionId'], 'targetTimeUtc': p['targetTimeUtc'],
                           'coverageEndUtc': log['coverageEndUtc'], 'segmentsReplayed': len(log['segments'])})
        reports = home / 'reports'
        reports.mkdir(exist_ok=True)
        require(not (reports / (q['operationId'] + '.json')).exists(), 'report_exists')
        atomic(reports / (q['operationId'] + '.json'), report)
        return report
    finally:
        if cluster is not None:
            cluster.shutdown()
        stop_target(server)
        shutil.rmtree(scratch, ignore_errors=True)


def previous_segments(q, home, ks, floor):
    """Index only final collections from this tenant/source/keyspace. Verify bytes when reusing.

    Old files are copied, never moved: retention of the donor does not become a dependency of the new chain.
    """
    root = home / 'collections'
    require(not root.is_symlink(), 'segment_path_invalid')
    index = {}
    if not root.exists():
        return index
    for directory in sorted(root.iterdir()):
        if directory.name == q['operationId'] or directory.is_symlink() or not directory.is_dir():
            continue
        try:
            if str(uuid.UUID(directory.name)) != directory.name:
                continue
            manifest_path = directory / 'manifest.json'
            if manifest_path.is_symlink() or not manifest_path.is_file():
                continue
            raw = manifest_path.read_bytes()
            m = json.loads(raw)
            if not isinstance(m, dict):
                continue
            if not (m.get('companyId') == q['companyId'] and m.get('collectionId') == directory.name and
                    m.get('sourceContainerId') == q['sourceContainerId'] and m.get('keyspace') == ks and
                    m.get('engine') == 'cassandra' and m.get('format') == LOG_FORMAT and
                    m.get('state') in ('stopped', 'failed')):
                continue
            manifest_hash = hashlib.sha256(raw).hexdigest()
            for sequence, a in enumerate(m['segments']):
                sid = a['segmentId']
                name = a['path'][9:]
                if (type(sid) is not int or sid < floor or segment_id(name) != sid or
                        a['path'] != '%08d-%s' % (sequence, name) or
                        type(a['sizeBytes']) is not int or a['sizeBytes'] < 1 or
                        not re.fullmatch(r'[a-f0-9]{64}', a['sha256'])):
                    continue
                mtime = parse_utc(a['closedNotBeforeUtc']).timestamp()
                origin = {'collectionId': directory.name, 'snapshotId': m['snapshotId'],
                          'manifestSha256': manifest_hash, 'path': a['path'], 'sha256': a['sha256']}
                index.setdefault(sid, []).append((directory / a['path'], a, mtime, origin))
        except (OSError, ValueError, KeyError, TypeError, Rejected):
            # A removed/malformed unrelated donor is not proof of a usable segment.
            continue
    return index


def collect(q, home):
    """Moves closed commitlog segments from the source archive into a hash-chained collection.

    The source archive keeps only uncollected segments (bounded by the archive script cap). A skipped
    archive (GAP marker), a schema change or a source mismatch fails the chain instead of degrading.
    """
    p = q['parameters']
    ks = keyspace_name(p)
    base, manifest = load_snapshot(home, p['snapshotId'])
    require(q['sourceContainerId'] == manifest['sourceContainerId'] and ks == manifest['keyspace'],
            'collection_source_mismatch')
    require(manifest.get('commitlogArchiving') is True and archiving_enabled(), 'commitlog_archiving_not_enabled')
    floor = manifest['commitlogFloorSegmentId']
    prior = previous_segments(q, home, ks, floor)
    expected_schema = (base / 'keyspace.cql').read_text()
    expected_tables = sorted((t['name'], t['id']) for t in manifest['tables'])
    cluster, session = connect(p['username'], p['password'])
    archive = SOURCE / 'commitlog_archive'
    path = home / 'collections' / q['operationId']
    path.mkdir(parents=True)
    state = {'schemaVersion': 1, 'engine': 'cassandra', 'format': LOG_FORMAT, 'companyId': q['companyId'],
             'collectionId': q['operationId'], 'snapshotId': p['snapshotId'], 'keyspace': ks,
             'sourceContainerId': q['sourceContainerId'], 'snapshotManifestSha256': digest(base / 'manifest.json'),
             'state': 'collecting', 'floorSegmentId': floor, 'coverageEndUtc': None,
             'coveragePolicy': 'previous-sealed-segment-mtime', 'segments': []}
    atomic(path / 'manifest.json', state)
    last = None
    previous_mtime = None
    waiting_since = None
    checked = 0.0
    try:
        require(isinstance(manifest.get('sourceState'), dict), 'cassandra_source_state_unavailable')
        unchanged_source(session, expected_tables, manifest['sourceState'])
        reject_counters(session, ks)
        emit(q, 'running', {'collectionId': q['operationId'], 'floorSegmentId': floor})

        def check_source():
            unchanged_source(session, expected_tables, manifest['sourceState'])
            reject_counters(session, ks)
            cluster.refresh_schema_metadata()
            require(tables(session, ks) == expected_tables and
                    cluster.metadata.keyspaces[ks].export_as_string() == expected_schema, 'schema_changed')

        while not stopping:
            if time.monotonic() - checked >= 30:
                check_source()
                checked = time.monotonic()
            names = sorted(f.name for f in archive.iterdir())
            for name in names:
                if name.startswith('GAP-'):
                    gap = segment_id(name[4:])
                    require(gap is None or gap < floor or gap in prior or (last is not None and gap <= last),
                            'commitlog_archive_gap')
                    if gap is None or gap < floor or (last is not None and gap <= last):
                        (archive / name).unlink(missing_ok=True)
            live = {segment_id(n): n for n in names if segment_id(n) is not None}
            candidates = sorted(set(live) | {sid for sid in prior if last is None or sid > last})
            for sid in candidates:
                name = live.get(sid)
                if sid < floor or (last is not None and sid <= last):
                    # Older than the snapshot floor: not part of this chain, release source space.
                    if name is not None:
                        (archive / name).unlink(missing_ok=True)
                    continue
                expected = floor if last is None else last + 1
                if sid != expected:
                    # Archival may complete out of order. No numeric jump proves a restart or continuity.
                    waiting_since = waiting_since or time.monotonic()
                    if time.monotonic() - waiting_since < 120:
                        break
                    unchanged_source(session, expected_tables, manifest['sourceState'])
                    raise Rejected('commitlog_chain_gap')
                waiting_since = None
                origin = None
                expected_hash = expected_size = None
                if name is not None:
                    src = archive / name
                    require(src.is_file() and not src.is_symlink(), 'segment_path_invalid')
                    mtime = src.stat().st_mtime
                else:
                    # Missing floor/following IDs may already have been unlinked by the old collector.
                    # Fail closed if the donor was removed, changed, or does not match its own manifest.
                    donor = next((d for d in prior[sid] if d[0].is_file() and not d[0].is_symlink()), None)
                    require(donor is not None, 'commitlog_chain_gap')
                    src, descriptor, mtime, origin = donor
                    expected_hash, expected_size = descriptor['sha256'], descriptor['sizeBytes']
                    name = src.name[9:]
                rel = '%08d-%s' % (len(state['segments']), name)
                temp = path / (rel + '.tmp')
                shutil.copyfile(src, temp)
                with temp.open('rb') as f:
                    os.fsync(f.fileno())
                copied_hash = digest(temp)
                copied_size = temp.stat().st_size
                if origin is not None:
                    require(copied_hash == expected_hash and copied_size == expected_size, 'segment_hash_mismatch')
                os.rename(temp, path / rel)
                fsync_dir(path)
                segment = {'path': rel, 'segmentId': sid, 'sizeBytes': copied_size,
                           'sha256': copied_hash, 'closedNotBeforeUtc': iso_seconds(mtime)}
                if origin is not None:
                    segment['provenance'] = origin
                state['segments'].append(segment)
                # Deliberately lag one sealed segment (N-1), truncated to whole seconds.
                # This is a conservative lab policy, not a proof against arbitrary clock skew.
                if previous_mtime is not None:
                    state['coverageEndUtc'] = iso_seconds(min(previous_mtime, mtime))
                previous_mtime = mtime
                atomic(path / 'manifest.json', state)
                if origin is None:
                    src.unlink()
                (archive / ('GAP-' + name)).unlink(missing_ok=True)
                last = sid
            for _ in range(10):
                if stopping:
                    break
                time.sleep(0.5)
        check_source()  # Do not seal over a change between the periodic check and SIGTERM.
        state['state'] = 'stopped'
    except Exception as ex:
        state['state'] = 'failed'
        state['code'] = str(ex) if isinstance(ex, Rejected) else 'collection_failed'
    finally:
        state['completedAtUtc'] = utc()
        atomic(path / 'manifest.json', state)
        cluster.shutdown()
    require(state['state'] == 'stopped', state.get('code', 'collection_failed'))


def collection_status(q, home):
    cid = str(uuid.UUID(q['parameters']['collectionId']))
    path = home / 'collections' / cid / 'manifest.json'
    require(path.is_file() and not path.is_symlink(), 'cassandra_collection_state_unavailable')
    state = json.loads(path.read_text())
    require(state.get('companyId') == home.name and state.get('collectionId') == cid and
            state.get('engine') == 'cassandra' and state.get('format') == LOG_FORMAT and
            state.get('state') in ('collecting', 'stopped', 'failed'), 'cassandra_collection_state_unavailable')
    if state['state'] == 'collecting' and not q.get('collectorRunning'):
        # A missing container does not prove a clean seal. Preserve the manifest for reconciliation.
        require(q.get('collectorExitCode') is not None, 'cassandra_collection_state_unavailable')
        state.update(state='failed', code='collector_did_not_stop_cleanly', completedAtUtc=utc())
        atomic(path, state)
    if state['state'] == 'stopped' and q.get('collectorExitCode') not in (None, 0):
        state.update(state='failed', code='collector_did_not_stop_cleanly', completedAtUtc=utc())
        atomic(path, state)
    final = state['state']
    code = state.get('code') if final == 'failed' else None
    require(final != 'failed' or isinstance(code, str), 'cassandra_collection_state_unavailable')
    if state.get('coverageEndUtc') is not None:
        parse_utc(state['coverageEndUtc'])
    require(code is None or re.fullmatch(r'[a-z][a-z0-9_]{0,95}', code), 'cassandra_collection_state_unavailable')
    return 'running' if final == 'collecting' else final, {
        'collectionId': cid, 'coverageVerified': False, 'coverageEndUtc': state.get('coverageEndUtc'), 'code': code}


def emit(q, state, details):
    print(json.dumps({'operationId': q['operationId'], 'engine': 'cassandra', 'operation': q['operation'],
                      'state': state, 'details': details}, separators=(',', ':')), flush=True)


def main():
    RAM.mkdir(exist_ok=True)
    q = json.loads(sys.stdin.buffer.readline(65537))
    for key in ('companyId', 'operationId'):
        require(str(uuid.UUID(q[key])) == q[key], 'invalid_identity')
    home = ROOT / q['companyId']
    home.mkdir(parents=True, exist_ok=True)
    try:
        if q['operation'] == 'snapshot':
            result = snapshot(q, home)
            emit(q, 'completed' if result is not None else 'waiting-for-schema',
                 result if result is not None else {'code': 'cassandra_waiting_for_schema'})
        elif q['operation'] in ('verify-restore', 'restore-pitr', 'restore-into'):
            emit(q, 'completed', verify(q, home))
        elif q['operation'] == 'start-log-collection':
            collect(q, home)
        elif q['operation'] in ('stop-log-collection', 'collection-status'):
            state, details = collection_status(q, home)
            emit(q, state, details)
        else:
            raise Rejected('unsupported_operation')
    except Exception as ex:
        emit(q, 'failed', {'code': str(ex) if isinstance(ex, Rejected) else 'runtime_failed'})
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
