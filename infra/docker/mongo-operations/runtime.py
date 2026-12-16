"""Fail-closed manual logical MongoDB operations. No raw native diagnostics escape."""
import datetime as dt
import copy
import hashlib
import json
import os
import pathlib
import re
import shutil
import signal
import struct
import subprocess
import sys
import time
import uuid
from urllib.parse import quote

from bson import BSON, Timestamp, json_util
from pymongo import MongoClient, ASCENDING, CursorType

ROOT = pathlib.Path('/backups/mongodb')
RAM = pathlib.Path('/run/mongo-operations')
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


def utc():
    return dt.datetime.now(dt.timezone.utc).isoformat()


def tools_version():
    out = subprocess.run(['mongodump', '--version'], capture_output=True, text=True).stdout.splitlines()
    return next((line.rsplit(' ', 1)[-1] for line in out if line.startswith('mongodump version:')), 'unknown')


def stamp(value):
    return {'seconds': value.time, 'increment': value.inc}


def timestamp(value):
    require(set(value) == {'seconds', 'increment'}, 'invalid_cluster_time')
    require(all(type(v) is int and 0 <= v <= 0xffffffff for v in value.values()), 'invalid_cluster_time')
    return Timestamp(value['seconds'], value['increment'])


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def atomic(path, value):
    temp = path.with_name(path.name + '.tmp')
    with temp.open('x', encoding='utf-8') as f:
        json.dump(value, f, separators=(',', ':'), sort_keys=True)
        f.flush()
        os.fsync(f.fileno())
    os.replace(temp, path)
    fd = os.open(path.parent, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def records(path):
    with path.open('rb') as f:
        while header := f.read(4):
            require(len(header) == 4, 'invalid_bson')
            size = struct.unpack('<i', header)[0]
            require(5 <= size <= 64 * 1024 * 1024, 'invalid_bson')
            body = f.read(size - 4)
            require(len(body) == size - 4, 'invalid_bson')
            yield BSON(header + body).decode()


def transaction(record):
    # Multi-document transactions (prepared, split across entries or committed as one applyOps) need a
    # different recovery protocol: never split them or claim this replay handles them. Self-contained writes
    # are replayable entry by entry: plain CRUD, retryable writes (lsid/txnNumber/stmtId on a CRUD entry),
    # batched writes (applyOps without a session) and retryable batched writes (applyOps with multiOpType,
    # whose operations are applied separately, not atomically as a transaction).
    o = record.get('o', {}) if isinstance(record.get('o'), dict) else {}
    if record.get('op') == 'c':
        if any(k in o for k in ('commitTransaction', 'abortTransaction', 'prepare', 'partialTxn', 'commitTimestamp')):
            return True
        if 'applyOps' in o:
            if 'lsid' in record or 'txnNumber' in record:
                return 'multiOpType' not in record
            return False
        return 'txnNumber' in record
    return False


def native(args):
    require(not stopping, 'cancelled')
    child = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    children.append(child)
    try:
        require(child.wait(timeout=3600) == 0 and not stopping, 'native_tool_failed')
    finally:
        if child.poll() is None:
            child.kill()
            child.wait()
        children.remove(child)


def source(p):
    client = MongoClient('127.0.0.1', 27017, username=p['username'], password=p['password'],
                         authSource='admin', directConnection=True, serverSelectionTimeoutMS=10000,
                         socketTimeoutMS=30000, appname='dunckops-mongo-operations')
    hello = client.admin.command('hello')
    require(hello.get('isWritablePrimary') and hello.get('setName') == p['replicaSet'] and
            hello.get('msg') != 'isdbgrid', 'primary_replica_set_required')
    version = client.admin.command('buildInfo')['version']
    require(version.startswith(('8.0.', '8.2.')), 'unsupported_version')
    require(client.admin.command('getParameter', featureCompatibilityVersion=1)['featureCompatibilityVersion'] in
            ({'version': '8.0'}, {'version': '8.2'}), 'stable_fcv_80_required')
    opts = client.admin.command('getCmdLineOpts')['parsed']
    require(not opts.get('sharding') and opts.get('storage', {}).get('dbPath') == '/data/db',
            'unsupported_topology_or_datadir')
    require(opts.get('security', {}).get('authorization') == 'enabled', 'authentication_required')
    config = client.admin.command('replSetGetConfig')['config']
    require(not config.get('configsvr') and len(config['members']) >= 1, 'unsharded_required')
    status = client.admin.command('replSetGetStatus')
    require(status['myState'] == 1, 'primary_required')
    rbid = rollback_id(client)
    # Tools consume secrets only from a private tmpfs YAML file, never argv/env.
    cfg = RAM / 'tools.yml'
    cfg.write_text('uri: ' + json.dumps('mongodb://' + quote(p['username'], safe='') +
                   '@127.0.0.1:27017/?directConnection=true&authSource=admin') +
                   '\npassword: ' + json.dumps(p['password']) + '\n', encoding='utf-8')
    return client, rbid


def rollback_id(client):
    record = client.local['system.rollback.id'].find_one({'_id': 'rollbackId'})
    require(record is not None and type(record.get('rollbackId')) is int, 'rollback_id_unavailable')
    return record['rollbackId']


def identity(client, rbid, replica_set):
    hello = client.admin.command('hello')
    require(hello.get('isWritablePrimary') and hello.get('setName') == replica_set and
            rollback_id(client) == rbid, 'source_timeline_changed')
    return client.admin.command('replSetGetStatus')['optimes']['lastCommittedOpTime']['ts']


def snapshot(q, home):
    p = q['parameters']
    client, rbid = source(p)
    final = home / 'snapshots' / q['operationId']
    final.parent.mkdir(parents=True, exist_ok=True)
    require(not final.exists(), 'snapshot_exists')
    stage = final.with_name(final.name + '.staging')
    stage.mkdir()
    try:
        start = utc()
        native(['mongodump', '--config=' + str(RAM / 'tools.yml'),
                '--oplog', '--out=' + str(stage / 'dump')])
        first = end = None
        count = 0
        for r in records(stage / 'dump' / 'oplog.bson'):
            require(not transaction(r), 'transactions_not_supported')
            require(isinstance(r.get('ts'), Timestamp) and (end is None or end < r['ts']), 'oplog_order_invalid')
            if first is None:
                first = r['ts']
            end = r['ts']
            count += 1
        require(count > 0, 'empty_dump_oplog_no_proven_boundary')
        require(end <= identity(client, rbid, p['replicaSet']), 'snapshot_not_majority_committed')
        require(client.local['oplog.rs'].find_one({'ts': end}) is not None, 'oplog_rolled_over')
        files = [{'path': str(f.relative_to(stage)), 'sizeBytes': f.stat().st_size, 'sha256': digest(f)}
                 for f in sorted(stage.rglob('*')) if f.is_file()]
        for a in files:
            with (stage / a['path']).open('rb') as f:
                os.fsync(f.fileno())
        manifest = {'schemaVersion': 1, 'engine': 'mongodb', 'format': 'mongodump-directory-with-oplog',
                    'companyId': q['companyId'], 'snapshotId': q['operationId'],
                    'sourceContainerId': q['sourceContainerId'], 'runtimeImageId': q['runtimeImageId'],
                    'serverVersion': client.admin.command('buildInfo')['version'], 'toolsVersion': tools_version(),
                    'replicaSet': p['replicaSet'], 'rollbackId': rbid, 'startedAtUtc': start,
                    'completedAtUtc': utc(), 'firstClusterTime': stamp(first),
                    'lastClusterTime': stamp(end), 'oplogRecordCount': count, 'artifacts': files, 'encrypted': False,
                    'restoreValidated': False, 'transactionsSupported': False}
        atomic(stage / 'manifest.json', manifest)
        os.rename(stage, final)
        fd = os.open(final.parent, os.O_DIRECTORY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)
        return {'snapshotId': q['operationId'], 'lastClusterTime': stamp(end),
                'manifestSha256': digest(final / 'manifest.json'), 'format': manifest['format']}
    finally:
        client.close()
        if stage.exists():
            shutil.rmtree(stage)


def load_snapshot(home, snapshot_id):
    base = home / 'snapshots' / snapshot_id
    manifest = json.loads((base / 'manifest.json').read_text())
    require(manifest['snapshotId'] == snapshot_id and manifest['companyId'] == home.name,
            'snapshot_identity_invalid')
    expected = {a['path'] for a in manifest['artifacts']}
    require(expected == {str(f.relative_to(base)) for f in (base / 'dump').rglob('*') if f.is_file()},
            'snapshot_artifacts_invalid')
    for a in manifest['artifacts']:
        path = pathlib.PurePosixPath(a['path'])
        require(not path.is_absolute() and '..' not in path.parts and path.parts[0] == 'dump',
                'snapshot_path_invalid')
        f = base / path
        require(not f.is_symlink() and f.stat().st_size == a['sizeBytes'] and digest(f) == a['sha256'],
                'snapshot_hash_mismatch')
    return base, manifest


def collect(q, home):
    p = q['parameters']
    base, manifest = load_snapshot(home, p['snapshotId'])
    require(q['sourceContainerId'] == manifest['sourceContainerId'] and p['replicaSet'] == manifest['replicaSet'],
            'collection_source_mismatch')
    client, rbid = source(p)
    require(rbid == manifest['rollbackId'], 'source_timeline_changed')
    last = timestamp(manifest['lastClusterTime'])
    oplog = client.local['oplog.rs']
    require(oplog.find_one({'ts': last}) is not None, 'oplog_rolled_over')
    path = home / 'collections' / q['operationId']
    path.mkdir(parents=True)
    state = {'schemaVersion': 1, 'companyId': q['companyId'], 'collectionId': q['operationId'],
             'snapshotId': p['snapshotId'], 'snapshotManifestSha256': digest(base / 'manifest.json'),
             'state': 'collecting', 'lastClusterTime': stamp(last), 'batches': []}
    atomic(path / 'manifest.json', state)
    emit(q, 'running', {'collectionId': q['operationId'], 'lastClusterTime': stamp(last)})
    try:
        while not stopping:
            committed = identity(client, rbid, p['replicaSet'])
            require(oplog.find_one({'ts': last}) is not None, 'oplog_rolled_over')
            cursor = oplog.find({'ts': {'$gte': last}}, cursor_type=CursorType.TAILABLE_AWAIT).max_await_time_ms(1000)
            batch = []
            try:
                anchor = next(cursor)
                require(anchor['ts'] == last, 'oplog_gap')
                size = 0
                while cursor.alive and len(batch) < 1000 and size < 8 * 1024 * 1024 and not stopping:
                    try:
                        r = next(cursor)
                    except StopIteration:
                        break
                    if r['ts'] > committed:
                        break
                    require(not transaction(r), 'transactions_not_supported')
                    require(r['ts'] > (batch[-1]['ts'] if batch else last), 'oplog_order_invalid')
                    batch.append(r)
                    size += len(BSON.encode(r))
            finally:
                cursor.close()
            # Check the anchor again before publishing. Rollover or rollback during
            # cursor traversal cannot silently create a replayable-looking gap.
            identity(client, rbid, p['replicaSet'])
            require(oplog.find_one({'ts': last}) is not None, 'oplog_rolled_over')
            if batch:
                name = '%08d.bson' % len(state['batches'])
                temp = path / (name + '.tmp')
                with temp.open('xb') as f:
                    for r in batch:
                        f.write(BSON.encode(r))
                    f.flush()
                    os.fsync(f.fileno())
                os.rename(temp, path / name)
                state['batches'].append({'path': name, 'after': stamp(last), 'first': stamp(batch[0]['ts']),
                                        'last': stamp(batch[-1]['ts']), 'sha256': digest(path / name),
                                        'sizeBytes': (path / name).stat().st_size})
                last = batch[-1]['ts']
                state['lastClusterTime'] = stamp(last)
                atomic(path / 'manifest.json', state)
            else:
                time.sleep(0.5)
        state['state'] = 'stopped'
    except Exception as ex:
        state['state'] = 'failed'
        state['code'] = str(ex) if isinstance(ex, Rejected) else 'collection_failed'
    finally:
        state['completedAtUtc'] = utc()
        atomic(path / 'manifest.json', state)
        client.close()
    require(state['state'] == 'stopped', state.get('code', 'collection_failed'))


def dataset(client):
    # Return only aggregates/digests, never names or document contents.
    result = hashlib.sha256()
    collections = documents = 0
    for dbname in sorted(client.list_database_names()):
        if dbname in ('local', 'admin', 'config'):
            continue
        db = client[dbname]
        for info in sorted(db.list_collections(), key=lambda x: x['name']):
            if info['type'] != 'collection' or info['name'].startswith('system.'):
                continue
            collections += 1
            result.update(BSON.encode({'db': dbname, 'collection': info['name'], 'options': info.get('options', {})}))
            for document in db[info['name']].find().sort('_id', ASCENDING):
                documents += 1
                result.update(BSON.encode(document))
    return {'collections': collections, 'documents': documents, 'sha256': result.hexdigest()}


def dataset_db(client, dbname):
    # One database, independent of its name: lets a source and a renamed destination be compared.
    result = hashlib.sha256()
    collections = documents = 0
    db = client[dbname]
    for info in sorted(db.list_collections(), key=lambda x: x['name']):
        if info['type'] != 'collection' or info['name'].startswith('system.'):
            continue
        collections += 1
        result.update(BSON.encode({'collection': info['name'], 'options': info.get('options', {})}))
        for document in db[info['name']].find().sort('_id', ASCENDING):
            documents += 1
            result.update(BSON.encode(document))
    return {'collections': collections, 'documents': documents, 'sha256': result.hexdigest()}


def coverage(q, home):
    # Read-only view of a running or stopped oplog collection: exclusive UTC cut bounded by the last
    # durably published batch; the base snapshot completion is the lower bound.
    p = q['parameters']
    path = home / 'collections' / p['collectionId']
    log = json.loads((path / 'manifest.json').read_text())
    require(log['companyId'] == q['companyId'] and log['collectionId'] == p['collectionId'] and
            log['snapshotId'] == p['snapshotId'] and log['state'] in ('collecting', 'stopped', 'failed'), 'collection_not_available')
    base, manifest = load_snapshot(home, p['snapshotId'])
    require(log['snapshotManifestSha256'] == digest(base / 'manifest.json'), 'collection_snapshot_mismatch')
    base_seconds = timestamp(manifest['lastClusterTime']).time
    upper = timestamp(log['lastClusterTime']).time
    fmt = lambda s: dt.datetime.fromtimestamp(s, dt.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
    failed = log['state'] == 'failed'
    return log['state'], {'collectionId': p['collectionId'], 'snapshotId': p['snapshotId'], 'batches': len(log['batches']),
                          'snapshotCompletedAtUtc': fmt(base_seconds),
                          'coverageEndUtc': fmt(upper) if upper > base_seconds and not failed else None,
                          'code': (log.get('code') or 'collection_failed') if failed else None}


def restore_into(q, home):
    p = q['parameters']
    for key in ('sourceDatabase', 'targetDatabase'):
        require(isinstance(p[key], str) and re.fullmatch(r'[a-zA-Z0-9_-]{1,63}', p[key]) is not None, 'invalid_database')
    # Destination: the new managed primary in this network namespace (port 27017); tools.yml holds its secret.
    client, _ = source(p)
    try:
        require(not [c for c in client[p['targetDatabase']].list_collection_names() if not c.startswith('system.')],
                'destination_not_empty')

        def load(target, report):
            archive = RAM / 'into.archive'
            native(['mongodump', '--host=127.0.0.1', '--port=27018', '--db=' + p['sourceDatabase'], '--archive=' + str(archive)])
            native(['mongorestore', '--config=' + str(RAM / 'tools.yml'), '--archive=' + str(archive), '--stopOnError',
                    '--nsInclude=' + p['sourceDatabase'] + '.*', '--nsFrom=' + p['sourceDatabase'] + '.*',
                    '--nsTo=' + p['targetDatabase'] + '.*'])
            archive.unlink(missing_ok=True)
            restored = dataset_db(target, p['sourceDatabase'])
            loaded = dataset_db(client, p['targetDatabase'])
            require(restored == loaded, 'restore_target_mismatch')
            pitr = bool(p.get('collectionId'))
            return {'schemaVersion': 1, 'operationId': q['operationId'], 'snapshotId': p['snapshotId'],
                    'manifestSha256': report['snapshotManifestSha256'], 'sourceDatabase': p['sourceDatabase'],
                    'targetDatabase': p['targetDatabase'], 'targetBoundary': 'exclusive-instant' if pitr else 'snapshot',
                    'collectionId': p['collectionId'] if pitr else None, 'targetTimeUtc': p['targetTimeUtc'] if pitr else None,
                    'restoredDataset': restored, 'targetDataset': loaded, 'validatedAtUtc': utc()}

        return restore(q, home, port=27018, after=load)
    finally:
        client.close()


def standby(q, home):
    p = q['parameters']
    require(p['allowReplicaSetReconfigure'] is True and type(p['secondaryDelaySecs']) is int and
            0 <= p['secondaryDelaySecs'] <= 86400, 'standby_consent_or_delay_invalid')
    client, rbid = source(p)
    target = MongoClient(q['targetAddress'], 27017, username=p['username'], password=p['password'],
                         authSource='admin', directConnection=True, serverSelectionTimeoutMS=10000,
                         socketTimeoutMS=30000)
    submitted = False
    try:
        hello = target.admin.command('hello')
        require(hello.get('setName') == p['replicaSet'] and hello.get('secondary') and
                hello.get('me') == p['targetMemberHost'] and hello.get('msg') != 'isdbgrid' and
                target.admin.command('buildInfo')['version'].startswith(('8.0.', '8.2.')), 'standby_secondary_required')
        opts = target.admin.command('getCmdLineOpts')['parsed']
        require(not opts.get('sharding') and opts.get('storage', {}).get('dbPath') == '/data/db' and
                opts.get('security', {}).get('authorization') == 'enabled', 'standby_topology_invalid')
        original = client.admin.command('replSetGetConfig', commitmentStatus=True)
        require(original.get('commitmentStatus') is True, 'replica_config_not_committed')
        config = original['config']
        remote_config = target.admin.command('replSetGetConfig')['config']
        replica_set_id = config.get('settings', {}).get('replicaSetId')
        require(replica_set_id is not None and
                remote_config.get('settings', {}).get('replicaSetId') == replica_set_id and
                remote_config == config, 'standby_replica_config_mismatch')
        members = [m for m in config['members'] if m['host'] == p['targetMemberHost']]
        require(len(members) == 1 and members[0].get('hidden') is True and
                members[0].get('priority') == 0 and members[0].get('votes') == 0 and
                not members[0].get('arbiterOnly'), 'existing_hidden_nonvoter_required')
        status = client.admin.command('replSetGetStatus')
        require(any(m['name'] == p['targetMemberHost'] and m['state'] == 2 and m['health'] == 1
                    for m in status['members']), 'standby_not_healthy')
        oldest = client.local['oplog.rs'].find_one(sort=[('$natural', 1)])
        require(oldest is not None and identity(client, rbid, p['replicaSet']).time - oldest['ts'].time >=
                p['secondaryDelaySecs'], 'standby_delay_exceeds_observed_oplog_window')
        path = home / 'topology' / q['operationId']
        path.mkdir(parents=True)
        # Extended JSON preserves config BSON types. Restore is an operator action:
        # never automatically force-reconfigure or overwrite a newer topology.
        atomic(path / 'original-config.json', json.loads(json_util.dumps(config)))
        changed = copy.deepcopy(config)
        changed['version'] += 1
        member = next(m for m in changed['members'] if m['host'] == p['targetMemberHost'])
        member['secondaryDelaySecs'] = p['secondaryDelaySecs']
        identity(client, rbid, p['replicaSet'])
        require(client.admin.command('replSetGetConfig')['config'] == config, 'replica_config_changed')
        require(target.admin.command('replSetGetConfig')['config'] == config, 'standby_replica_config_changed')
        atomic(path / 'intent.json', {'operationId': q['operationId'], 'companyId': q['companyId'],
                                    'secondaryDelaySecs': p['secondaryDelaySecs'], 'consentAtUtc': utc(),
                                    'originalConfigSha256': digest(path / 'original-config.json')})
        require(not stopping, 'cancelled_before_reconfigure')
        submitted = True
        client.admin.command('replSetReconfig', changed, maxTimeMS=30000)
        for _ in range(60):
            observed = client.admin.command('replSetGetConfig', commitmentStatus=True)
            if observed.get('commitmentStatus') and observed['config'] == changed:
                remote = target.admin.command('replSetGetConfig')['config']
                if remote == changed and target.admin.command('replSetGetStatus')['myState'] == 2:
                    report = {'operationId': q['operationId'], 'secondaryDelaySecs': p['secondaryDelaySecs'],
                              'hidden': True, 'priority': 0, 'votes': 0, 'configVersion': changed['version'],
                              'configCommitted': True, 'secondaryVerified': True,
                              'originalConfigSha256': digest(path / 'original-config.json'), 'verifiedAtUtc': utc()}
                    atomic(path / 'report.json', report)
                    return report
            require(not stopping, 'cancelled_after_reconfigure_operator_review_required')
            time.sleep(0.5)
        raise Rejected('reconfigure_outcome_unverified_operator_review_required')
    except Exception:
        if submitted:
            raise Rejected('reconfigure_outcome_unverified_operator_review_required') from None
        raise
    finally:
        client.close()
        target.close()


def restore(q, home, port=27017, after=None):
    p = q['parameters']
    base, manifest = load_snapshot(home, p['snapshotId'])
    replay = RAM / 'replay.bson'
    target = timestamp(manifest['lastClusterTime'])
    applied = target
    into = q['operation'] == 'restore-into'
    if q['operation'] == 'restore-pitr' or into and p.get('collectionId'):
        path = home / 'collections' / p['collectionId']
        log = json.loads((path / 'manifest.json').read_text())
        # A running collection publishes batches atomically: its manifest is a consistent prefix.
        require((log['state'] == 'stopped' or into and log['state'] == 'collecting') and log['companyId'] == q['companyId'] and
                log['collectionId'] == p['collectionId'] and log['snapshotId'] == p['snapshotId'] and
                log['snapshotManifestSha256'] == digest(base / 'manifest.json'), 'collection_not_sealed_or_invalid')
        upper = timestamp(log['lastClusterTime'])
        target = timestamp(p['targetClusterTime']) if p.get('targetClusterTime') is not None else None
        if target is None:
            text = p['targetTimeUtc']
            require(re.fullmatch(r'[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z', text) is not None,
                    'utc_whole_seconds_required')
            requested = dt.datetime.fromisoformat(text.replace('Z', '+00:00'))
            seconds = int(requested.timestamp())
            require(0 <= seconds <= 0xffffffff, 'invalid_cluster_time')
            target = Timestamp(seconds, 0)
        # Native base restore includes its final oplog entry and cannot undo it.
        require(timestamp(manifest['lastClusterTime']) < target <= upper, 'target_outside_coverage')
        last = timestamp(manifest['lastClusterTime'])
        with replay.open('xb') as output:
            for index, a in enumerate(log['batches']):
                require(a['path'] == '%08d.bson' % index, 'batch_path_invalid')
                f = path / a['path']
                require(not f.is_symlink() and f.stat().st_size == a['sizeBytes'] and digest(f) == a['sha256'] and
                        timestamp(a['after']) == last, 'batch_hash_or_chain_invalid')
                first = None
                for r in records(f):
                    require(isinstance(r.get('ts'), Timestamp) and r['ts'] > last and not transaction(r),
                            'batch_order_or_transaction_invalid')
                    if first is None:
                        first = r['ts']
                    last = r['ts']
                    if last < target:
                        output.write(BSON.encode(r))
                        applied = last
                require(first == timestamp(a['first']) and last == timestamp(a['last']), 'batch_bounds_invalid')
            require(last == upper, 'collection_coverage_invalid')
    # This runtime has network=none and no published ports. Fresh tmpfs target.
    dbpath = RAM / 'target'
    dbpath.mkdir()
    server = subprocess.Popen(['mongod', '--dbpath=' + str(dbpath), '--bind_ip=127.0.0.1',
                               '--port=' + str(port), '--nounixsocket'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    children.append(server)
    client = MongoClient('127.0.0.1', port, serverSelectionTimeoutMS=500, directConnection=True)
    try:
        for _ in range(60):
            require(server.poll() is None and not stopping, 'target_start_failed')
            try:
                client.admin.command('ping')
                break
            except Exception:
                time.sleep(0.5)
        else:
            raise Rejected('target_start_failed')
        require(set(client.list_database_names()) <= {'admin', 'config', 'local'}, 'target_not_empty')
        native(['mongorestore', '--host=127.0.0.1', '--port=' + str(port), '--oplogReplay', '--stopOnError', str(base / 'dump')])
        base_data = dataset(client)
        if replay.exists() and replay.stat().st_size:
            empty = RAM / 'empty'
            empty.mkdir()
            native(['mongorestore', '--host=127.0.0.1', '--port=' + str(port), '--oplogReplay', '--oplogFile=' + str(replay),
                    '--stopOnError', str(empty)])
        report = {'schemaVersion': 1, 'operationId': q['operationId'], 'snapshotId': p['snapshotId'],
                  'snapshotManifestSha256': digest(base / 'manifest.json'), 'targetClusterTime': stamp(target),
                  'targetBoundary': 'exclusive' if q['operation'] == 'restore-pitr' else 'inclusive-base',
                  'lastAppliedClusterTime': stamp(applied),
                  'validatedAtUtc': utc(), 'isolated': True, 'targetRetained': False,
                  'baseDataset': base_data, 'restoredDataset': dataset(client), 'nativeRestoreSucceeded': True}
        if after is not None:
            return after(client, report)
        reports = home / 'reports'
        reports.mkdir(exist_ok=True)
        require(not (reports / (q['operationId'] + '.json')).exists(), 'report_exists')
        atomic(reports / (q['operationId'] + '.json'), report)
        return report
    finally:
        client.close()
        server.terminate()
        try:
            server.wait(timeout=20)
        except subprocess.TimeoutExpired:
            server.kill()
            server.wait()
        children.remove(server)


def abandon(q, home):
    # Reached only after the agent proved the collector container is gone (host reboot, removal).
    collection = q['parameters']['collectionId']
    require(str(uuid.UUID(collection)) == collection, 'invalid_identity')
    path = home / 'collections' / collection / 'manifest.json'
    state = json.loads(path.read_text())
    require(state['companyId'] == q['companyId'] and state['collectionId'] == collection, 'collection_identity_mismatch')
    if state['state'] == 'collecting':
        state.update(state='failed', code='collector_not_running', completedAtUtc=utc())
        atomic(path, state)
    return {'code': 'collector_failed_stopped'}


def emit(q, state, details):
    print(json.dumps({'operationId': q['operationId'], 'engine': 'mongodb', 'operation': q['operation'],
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
            emit(q, 'completed', snapshot(q, home))
        elif q['operation'] == 'start-log-collection':
            collect(q, home)
        elif q['operation'] in ('verify-restore', 'restore-pitr'):
            emit(q, 'completed', restore(q, home))
        elif q['operation'] == 'restore-into':
            emit(q, 'completed', restore_into(q, home))
        elif q['operation'] == 'collection-status':
            state, details = coverage(q, home)
            emit(q, state, details)
            return 0
        elif q['operation'] == 'stop-log-collection':
            emit(q, 'failed', abandon(q, home))
        elif q['operation'] == 'configure-standby':
            emit(q, 'completed', standby(q, home))
        else:
            raise Rejected('unsupported_operation')
    except Exception as ex:
        emit(q, 'failed', {'code': str(ex) if isinstance(ex, Rejected) else 'runtime_failed'})
        return 1
    finally:
        for secret in ('tools.yml',):
            (RAM / secret).unlink(missing_ok=True)
    return 0


if __name__ == '__main__':
    sys.exit(main())
