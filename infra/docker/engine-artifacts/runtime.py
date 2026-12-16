"""Credential-free native inventory transport. No database tools or source mounts."""
import ctypes
import errno
import fcntl
import hashlib
import json
import os
import re
import signal
import stat
import sys
import tarfile
import uuid

META_LIMIT = 8 * 1024 * 1024
COUNT_LIMIT = 10000
ABS_LIMIT = 1 << 40
CHUNK = 1024 * 1024
FINISH = b'DKEA-IMPORT-COMPLETE\n'
DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
REGULAR = os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK


class Rejected(Exception):
    def __init__(self, status=422):
        self.status = status


def require(value, status=422):
    if not value:
        raise Rejected(status)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result)
        result[key] = value
    return result


def decode(data):
    require(0 < len(data) <= META_LIMIT)
    value = json.loads(data.decode('utf-8'), object_pairs_hook=unique,
                       parse_constant=lambda _: (_ for _ in ()).throw(Rejected()))
    require(isinstance(value, dict))
    return value


def sha(data):
    return hashlib.sha256(data).hexdigest()


def hash_value(value):
    return isinstance(value, str) and re.fullmatch(r'[a-f0-9]{64}', value) is not None


def path_parts(path):
    require(isinstance(path, str) and 0 < len(path.encode('utf-8')) <= 2048 and
            '\\' not in path and ':' not in path and
            all(ord(c) >= 32 and ord(c) != 127 for c in path))
    parts = path.split('/')
    require(all(p not in ('', '.', '..') for p in parts))
    return parts


def directory(root, parts, create=False):
    fd = os.dup(root)
    try:
        for part in parts:
            if create:
                try:
                    os.mkdir(part, 0o750, dir_fd=fd)
                    os.fsync(fd)
                except FileExistsError:
                    pass
            child = os.open(part, DIRECTORY, dir_fd=fd)
            os.close(fd)
            fd = child
        return fd
    except BaseException:
        os.close(fd)
        raise


def open_file(root, path):
    parts = path_parts(path)
    parent = directory(root, parts[:-1])
    try:
        fd = os.open(parts[-1], REGULAR, dir_fd=parent)
    finally:
        os.close(parent)
    try:
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1)
        return fd, info
    except BaseException:
        os.close(fd)
        raise


def identity(info):
    return (info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns, info.st_nlink)


def content(root, path):
    fd, info = open_file(root, path)
    try:
        require(0 < info.st_size <= META_LIMIT)
        with os.fdopen(fd, 'rb', closefd=False) as stream:
            data = stream.read(META_LIMIT + 1)
        require(len(data) == info.st_size and identity(info) == identity(os.fstat(fd)))
        return data
    finally:
        os.close(fd)


def validate_request(q):
    require(set(q) == {'operation', 'selector', 'maximumBytes', 'timeoutSeconds'}, 400)
    s = q['selector']
    require(isinstance(s, dict) and set(s) == {'companyId', 'engine', 'kind', 'snapshotId', 'collectionId',
            'expectedManifestSha256', 'expectedSourceContainerId'}, 400)
    for key in ('companyId', 'snapshotId'):
        require(str(uuid.UUID(s[key])) == s[key] and uuid.UUID(s[key]).int != 0, 400)
    require(s['engine'] in ('mysql', 'mariadb', 'mongodb', 'cassandra') and s['kind'] in ('snapshot', 'logs'), 400)
    require(hash_value(s['expectedSourceContainerId']), 400)
    if s['kind'] == 'logs':
        require(str(uuid.UUID(s['collectionId'])) == s['collectionId'] and uuid.UUID(s['collectionId']).int != 0, 400)
    else:
        require(s['collectionId'] is None, 400)
    require(s['expectedManifestSha256'] is None or hash_value(s['expectedManifestSha256']), 400)
    require(q['operation'] in ('inspect', 'export', 'import', 'delete'), 400)
    require(q['operation'] == 'inspect' or hash_value(s['expectedManifestSha256']), 400)
    require(q['operation'] != 'delete' or s['kind'] == 'snapshot' or s['engine'] in ('mysql', 'mariadb', 'mongodb', 'cassandra'), 400)
    require(type(q['maximumBytes']) is int and 1 <= q['maximumBytes'] <= ABS_LIMIT, 400)
    require(type(q['timeoutSeconds']) is int and 1 <= q['timeoutSeconds'] <= 43200, 400)
    return s


def layout(s):
    company, snapshot = uuid.UUID(s['companyId']), uuid.UUID(s['snapshotId'])
    if s['kind'] == 'snapshot':
        if s['engine'] in ('mysql', 'mariadb'):
            return f'physical-snapshots/{company.hex}/{snapshot.hex}'
        if s['engine'] == 'mongodb':
            return f'mongodb/{company}/snapshots/{snapshot}'
        return f'cassandra/{company}/snapshots/{snapshot}'
    collection = uuid.UUID(s['collectionId'])
    if s['engine'] in ('mysql', 'mariadb'):
        return f'mysql-log-collections/{company.hex}/{collection.hex}'
    if s['engine'] == 'mongodb':
        return f'mongodb/{company}/collections/{collection}'
    return f'cassandra/{company}/collections/{collection}'


def bind(m, s, source=True, engine=True):
    require(m.get('companyId') == s['companyId'] and m.get('snapshotId') == s['snapshotId'], 403)
    if source:
        require(m.get('sourceContainerId') == s['expectedSourceContainerId'], 403)
    if engine:
        require(m.get('engine') == s['engine'], 403)
    if s['kind'] == 'logs':
        require(m.get('collectionId') == s['collectionId'], 403)


def descriptor(path, size, digest):
    path_parts(path)
    require(type(size) is int and 0 <= size <= ABS_LIMIT and hash_value(digest))
    return {'path': path, 'sizeBytes': size, 'sha256': digest}


def base_manifest(backups, s, q):
    selector = dict(s, kind='snapshot', collectionId=None)
    root = directory(backups, path_parts(layout(selector)))
    try:
        raw = content(root, 'manifest.json')
        m = decode(raw)
        bind(m, selector)
        return m, sha(raw)
    finally:
        os.close(root)


def primary_name(root, s):
    if s['kind'] == 'logs' and s['engine'] in ('mysql', 'mariadb'):
        names = sorted(n for n in os.listdir(root) if re.fullmatch(r'index\.\d{8}\.json', n))
        return names[-1] if names else 'collection.json'
    return 'manifest.json'


def primary_plan(data, name, s, q):
    """Derive metadata allowlist before accepting any artifact bytes."""
    m = decode(data)
    metadata = [name]
    files = []
    if s['kind'] == 'snapshot':
        require(name == 'manifest.json')
        bind(m, s)
        if s['engine'] in ('mysql', 'mariadb'):
            require(m.get('schemaVersion') == 1 and m.get('scope') == 'instance' and m.get('state') == 'prepared' and
                    m.get('encrypted') is False and m.get('restoreValidated') is False)
            files = [descriptor(a['path'], a['sizeBytes'], a['sha256']) for a in m['artifacts']]
            format_name = 'mysql-physical-prepared' if s['engine'] == 'mysql' else 'mariadb-physical-prepared'
        elif s['engine'] == 'mongodb':
            require(m.get('schemaVersion') == 1 and m.get('format') == 'mongodump-directory-with-oplog' and
                    m.get('encrypted') is False and m.get('restoreValidated') is False)
            files = [descriptor(a['path'], a['sizeBytes'], a['sha256']) for a in m['artifacts']]
            require(all(a['path'].startswith('dump/') for a in files))
            format_name = m['format']
        elif s['engine'] == 'cassandra':
            require(m.get('schemaVersion') == 1 and m.get('format') == 'cassandra-keyspace-snapshot' and
                    m.get('scope') == 'keyspace' and m.get('encrypted') is False and m.get('restoreValidated') is False)
            require(isinstance(m.get('keyspace'), str) and re.fullmatch(r'[a-zA-Z][a-zA-Z0-9_]{0,47}', m['keyspace']))
            files = [descriptor(a['path'], a['sizeBytes'], a['sha256']) for a in m['artifacts']]
            require(all(a['path'] == 'keyspace.cql' or a['path'].startswith('data/') for a in files))
            format_name = m['format']
        else:
            require(False, 400)
        require(0 < len(files) < COUNT_LIMIT)
    elif s['engine'] == 'mongodb':
        require(name == 'manifest.json')
        bind(m, s, source=False, engine=False)
        # A failed collection is terminal: inspect/delete only, never exported for restore.
        require(m.get('state') in (('collecting', 'stopped', 'failed') if q['operation'] in ('inspect', 'delete') else ('collecting', 'stopped')))
        files = [descriptor(a['path'], a['sizeBytes'], a['sha256']) for a in m['batches']]
        require(all(a['path'] == f'{i:08d}.bson' for i, a in enumerate(files)))
        format_name = 'mongodb-sealed-oplog-prefix'
    elif s['engine'] == 'cassandra':
        require(name == 'manifest.json')
        bind(m, s, source=True, engine=True)
        require(m.get('schemaVersion') == 1 and m.get('format') == 'cassandra-sealed-commitlog-chain' and
                m.get('state') in ('collecting', 'stopped', 'failed'))
        files = [descriptor(a['path'], a['sizeBytes'], a['sha256']) for a in m['segments']]
        require(all(re.fullmatch(r'%08d-CommitLog-[0-9]{1,3}-[0-9]{1,19}\.log' % i, a['path']) for i, a in enumerate(files)))
        format_name = 'cassandra-sealed-commitlog-chain'
    else:
        require(name == 'collection.json' or re.fullmatch(r'index\.\d{8}\.json', name))
        if name != 'collection.json':
            sequence = m.get('sequence')
            # A failed chain is terminal (collector exited, credentials removed): it may be inspected and deleted, never exported.
            terminal_kinds = ('sealed', 'ddl', 'stopped', 'failed') if q['operation'] in ('inspect', 'delete') else ('sealed', 'stopped')
            require(type(sequence) is int and 0 <= sequence < COUNT_LIMIT and name == f'index.{sequence:08d}.json' and
                    m.get('collectionId') == s['collectionId'] and m.get('kind') in terminal_kinds)
            metadata += ['collection.json'] + [f'index.{i:08d}.json' for i in range(sequence)]
        format_name = 'mysql-sealed-binlog-chain'
    paths = metadata + [a['path'] for a in files]
    require(len(paths) <= COUNT_LIMIT and len(paths) == len(set(paths)))
    require(all(a['path'] not in metadata for a in files))
    return m, metadata, files, format_name


def plan(root, backups, s, q, name=None):
    name = name or primary_name(root, s)
    raw = content(root, name)
    require(s['expectedManifestSha256'] is None or sha(raw) == s['expectedManifestSha256'], 409)
    m, metadata, files, format_name = primary_plan(raw, name, s, q)
    if s['kind'] == 'logs':
        base, base_hash = base_manifest(backups, s, q)
        if s['engine'] in ('mongodb', 'cassandra'):
            require(m.get('snapshotManifestSha256') == base_hash, 403)
        else:
            genesis_data = content(root, 'collection.json')
            genesis = decode(genesis_data)
            bind(genesis, s, source=False)
            require(genesis.get('sourceIdentity', {}).get('containerId') == s['expectedSourceContainerId'] and
                    genesis.get('manifestSha256') == base_hash and genesis.get('binlog') == base.get('binlog'), 403)
            head = sha(genesis_data)
            count = 0 if name == 'collection.json' else m['sequence'] + 1
            terminal = False
            for i in range(count):
                data = content(root, f'index.{i:08d}.json')
                record = decode(data)
                require(not terminal and record.get('sequence') == i and record.get('previousSha256') == head and
                        record.get('collectionId') == s['collectionId'] and
                        record.get('kind') in (('sealed', 'ddl', 'stopped', 'failed') if q['operation'] in ('inspect', 'delete') else ('sealed', 'stopped')))
                if record['kind'] == 'failed':
                    require(record.get('credentialsRemoved') is True)
                    terminal = True
                elif record['kind'] in ('sealed', 'ddl'):
                    # 'ddl' seals the binlog up to a DDL boundary; only 'failed' may follow it.
                    require(record['kind'] == 'sealed' or i + 1 == count or decode(content(root, f'index.{i + 1:08d}.json')).get('kind') == 'failed')
                    require(isinstance(record['file'], str) and re.fullmatch(r'[A-Za-z0-9_-]+\.\d{6}', record['file']))
                    files.append(descriptor('sealed/' + record['file'], record['sizeBytes'], record['sha256']))
                else:
                    require(record.get('credentialsRemoved') is True and record.get('activeLogExcluded') is True)
                    terminal = True
                head = sha(data)
    paths = metadata + [a['path'] for a in files]
    require(len(paths) <= COUNT_LIMIT and len(paths) == len(set(paths)))
    entries = [descriptor(p, len(content(root, p)), sha(content(root, p))) for p in metadata] + files
    require(sum(a['sizeBytes'] for a in entries) <= q['maximumBytes'])
    return {'manifestSha256': sha(raw), 'manifest': m, 'relativePath': layout(s),
            'sizeBytes': sum(a['sizeBytes'] for a in entries), 'format': format_name}, entries, m


def inventory(root):
    found = set()
    def walk(fd, prefix):
        for name in os.listdir(fd):
            path = prefix + name
            path_parts(path)
            info = os.stat(name, dir_fd=fd, follow_symlinks=False)
            require(stat.S_ISDIR(info.st_mode) or (stat.S_ISREG(info.st_mode) and info.st_nlink == 1))
            if stat.S_ISDIR(info.st_mode):
                child = os.open(name, DIRECTORY, dir_fd=fd)
                try:
                    walk(child, path + '/')
                finally:
                    os.close(child)
            else:
                found.add(path)
                require(len(found) <= COUNT_LIMIT)
    walk(root, '')
    return found


def verify(root, entries, exact=False, allow_missing=False):
    if exact:
        found, expected = inventory(root), {a['path'] for a in entries}
        require(found <= expected if allow_missing else found == expected)
    for entry in entries:
        try:
            fd, info = open_file(root, entry['path'])
        except FileNotFoundError:
            require(allow_missing)
            continue
        try:
            require(info.st_size == entry['sizeBytes'])
            h = hashlib.sha256()
            with os.fdopen(fd, 'rb', closefd=False) as f:
                while True:
                    data = f.read(CHUNK)
                    if not data:
                        break
                    h.update(data)
            require(h.hexdigest() == entry['sha256'] and identity(info) == identity(os.fstat(fd)))
        finally:
            os.close(fd)


def export(root, entries, prefix):
    output = sys.stdout.buffer
    for entry in entries:
        fd, info = open_file(root, entry['path'])
        try:
            require(info.st_size == entry['sizeBytes'])
            header = tarfile.TarInfo(prefix + '/' + entry['path'])
            header.size, header.mode, header.uid, header.gid = info.st_size, 0o440, 0, 0
            output.write(header.tobuf(tarfile.PAX_FORMAT, encoding='utf-8'))
            h = hashlib.sha256()
            remaining = info.st_size
            with os.fdopen(fd, 'rb', closefd=False) as f:
                while remaining:
                    data = f.read(min(CHUNK, remaining))
                    require(data)
                    h.update(data)
                    output.write(data)
                    remaining -= len(data)
            require(h.hexdigest() == entry['sha256'] and identity(info) == identity(os.fstat(fd)))
            output.write(b'\0' * (-info.st_size % 512))
        finally:
            os.close(fd)
    output.write(b'\0' * 1024)
    output.flush()


def read_exact(stream, size):
    data = bytearray()
    while len(data) < size:
        part = stream.read(size - len(data))
        require(part)
        data.extend(part)
    return bytes(data)


def tar_entries(stream):
    """Parse only regular USTAR files and bounded path-only PAX, never hidden link types."""
    pax = None
    while True:
        block = read_exact(stream, 512)
        if block == b'\0' * 512:
            require(pax is None and read_exact(stream, 512) == b'\0' * 512)
            # tarfile writers may pad to 10 KiB. Consume bounded zero padding before success footer.
            first = read_exact(stream, 1)
            padding = 0
            while first == b'\0':
                padding += 1
                require(padding <= 10240)
                first = read_exact(stream, 1)
            require(first + read_exact(stream, len(FINISH) - 1) == FINISH and stream.read(1) == b'')
            return
        require(block[257:263] == b'ustar\0' and block[263:265] == b'00')
        def octal(value):
            value = value.rstrip(b'\0 ').lstrip(b' ')
            require(value and re.fullmatch(rb'[0-7]+', value))
            return int(value, 8)
        require(octal(block[148:156]) == sum(block[:148]) + 256 + sum(block[156:]))
        size = octal(block[124:136])
        kind = block[156:157]
        require(kind in (b'0', b'\0', b'x') and not block[157:257].strip(b'\0'))
        name = block[:100].split(b'\0', 1)[0].decode('utf-8')
        prefix = block[345:500].split(b'\0', 1)[0].decode('utf-8')
        name = (prefix + '/' if prefix else '') + name
        if kind == b'x':
            require(pax is None and 0 < size <= 8192)
            data = read_exact(stream, size)
            require(read_exact(stream, -size % 512) == b'\0' * (-size % 512))
            split = data.find(b' ')
            require(split > 0 and re.fullmatch(rb'[0-9]+', data[:split]) and int(data[:split]) == len(data) and
                    data[split + 1:].startswith(b'path=') and data.endswith(b'\n') and data.count(b'\n') == 1)
            pax = data[split + 6:-1].decode('utf-8')
            path_parts(pax)
            continue
        if pax is not None:
            name, pax = pax, None
        path_parts(name)
        yield name, size
        require(read_exact(stream, -size % 512) == b'\0' * (-size % 512))


def erase(root, entries, anchor='manifest.json'):
    # Only verified owned inventory. No recursive delete of shared namespaces.
    parents = set()
    # Keep the trust anchor until all owned data is gone, so interrupted deletes can resume.
    for entry in sorted(entries, key=lambda a: (a['path'].endswith('.json'), a['path'] in ('collection.json', anchor), a['path'] == anchor)):
        parts = path_parts(entry['path'])
        for i in range(1, len(parts)):
            parents.add('/'.join(parts[:i]))
        try:
            parent = directory(root, parts[:-1])
        except FileNotFoundError:
            continue
        try:
            try:
                fd, info = open_file(root, entry['path'])
            except FileNotFoundError:
                continue
            try:
                current = os.stat(parts[-1], dir_fd=parent, follow_symlinks=False)
                require(identity(info) == identity(current))
                os.unlink(parts[-1], dir_fd=parent)
                os.fsync(parent)
            finally:
                os.close(fd)
        finally:
            os.close(parent)
    for path in sorted(parents, key=lambda p: p.count('/'), reverse=True):
        parts = path_parts(path)
        try:
            parent = directory(root, parts[:-1])
        except FileNotFoundError:
            continue
        try:
            try:
                os.rmdir(parts[-1], dir_fd=parent)
            except FileNotFoundError:
                pass
        finally:
            os.close(parent)
    os.fsync(root)


def remove_empty_directories(root):
    # Snapshot tools can leave empty directories outside the file manifest.
    # Remove directories only; unexpected files and links remain untouched.
    for name in os.listdir(root):
        info = os.stat(name, dir_fd=root, follow_symlinks=False)
        if not stat.S_ISDIR(info.st_mode):
            continue
        child = os.open(name, DIRECTORY, dir_fd=root)
        try:
            require((info.st_dev, info.st_ino) == (os.fstat(child).st_dev, os.fstat(child).st_ino))
            remove_empty_directories(child)
            current = os.stat(name, dir_fd=root, follow_symlinks=False)
            require((current.st_dev, current.st_ino) == (info.st_dev, info.st_ino))
            try:
                os.rmdir(name, dir_fd=root)
            except OSError as error:
                if error.errno not in (errno.ENOTEMPTY, errno.EEXIST):
                    raise
        finally:
            os.close(child)
    os.fsync(root)


def cleanup_stage(root):
    # This FD is exclusively ours; never follow links even during failure cleanup.
    for name in os.listdir(root):
        info = os.stat(name, dir_fd=root, follow_symlinks=False)
        if stat.S_ISDIR(info.st_mode):
            child = os.open(name, DIRECTORY, dir_fd=root)
            try:
                cleanup_stage(child)
            finally:
                os.close(child)
            os.rmdir(name, dir_fd=root)
        else:
            os.unlink(name, dir_fd=root)


def import_archive(backups, s, q):
    parts = path_parts(layout(s))
    parent = directory(backups, parts[:-1], create=True)
    stage_name = '.engine-artifacts-' + uuid.uuid4().hex + '.staging'
    stage = None
    published = False
    try:
        os.mkdir(stage_name, 0o750, dir_fd=parent)
        stage = os.open(stage_name, DIRECTORY, dir_fd=parent)
        seen, metadata, files = set(), [], []
        primary = None
        total = 0
        stream = sys.stdin.buffer
        for name, size in tar_entries(stream):
            prefix = layout(s) + '/'
            require(name.startswith(prefix))
            path = name[len(prefix):]
            path_parts(path)
            require(path not in seen and len(seen) < COUNT_LIMIT and 0 <= size <= q['maximumBytes'])
            total += size
            require(total <= q['maximumBytes'])
            if primary is None:
                require(size <= META_LIMIT)
                raw = read_exact(stream, size)
                require(sha(raw) == s['expectedManifestSha256'], 409)
                _, metadata, files, _ = primary_plan(raw, path, s, q)
                primary = path
            else:
                require(path in metadata or (set(metadata) <= seen and path in {a['path'] for a in files}))
                if path in metadata:
                    require(size <= META_LIMIT)
                    raw = read_exact(stream, size)
                else:
                    raw = None
            target_parent = directory(stage, path_parts(path)[:-1], create=True)
            try:
                fd = os.open(path_parts(path)[-1], os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o440, dir_fd=target_parent)
                try:
                    with os.fdopen(fd, 'wb', closefd=False) as output:
                        if raw is not None:
                            output.write(raw)
                        else:
                            expected = next(a for a in files if a['path'] == path)
                            require(size == expected['sizeBytes'])
                            remaining, h = size, hashlib.sha256()
                            while remaining:
                                data = read_exact(stream, min(CHUNK, remaining))
                                output.write(data)
                                h.update(data)
                                remaining -= len(data)
                            require(h.hexdigest() == expected['sha256'])
                        output.flush()
                        os.fsync(fd)
                finally:
                    os.close(fd)
                os.fsync(target_parent)
            finally:
                os.close(target_parent)
            seen.add(path)
            if set(metadata) <= seen:
                _, entries, _ = plan(stage, backups, s, q, primary)
                files = [a for a in entries if a['path'] not in metadata]
        require(primary is not None)
        result, entries, _ = plan(stage, backups, s, q, primary)
        require(seen == {a['path'] for a in entries})
        verify(stage, entries, exact=True)
        os.fsync(stage)
        # Linux renameat2 is atomic and refuses existing destinations, including empty directories.
        libc = ctypes.CDLL(None, use_errno=True)
        rename = libc.renameat2
        rename.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
        rename.restype = ctypes.c_int
        if rename(parent, stage_name.encode(), parent, parts[-1].encode(), 1) != 0:
            code = ctypes.get_errno()
            if code != errno.EEXIST:
                raise OSError(code, 'Artifact publication failed')
            existing = directory(parent, [parts[-1]])
            try:
                old, old_entries, _ = plan(existing, backups, s, q)
                verify(existing, old_entries, exact=True)
                require(old == result and old_entries == entries, 409)
            finally:
                os.close(existing)
        else:
            published = True
            os.fsync(parent)
        return result
    finally:
        if stage is not None:
            try:
                if not published:
                    cleanup_stage(stage)
                    os.rmdir(stage_name, dir_fd=parent)
                    os.fsync(parent)
            finally:
                os.close(stage)
        os.close(parent)


def main():
    line = sys.stdin.buffer.readline(65537)
    require(len(line) <= 65536 and line.endswith(b'\n'), 400)
    q = decode(line)
    s = validate_request(q)
    signal.signal(signal.SIGALRM, lambda *_: (_ for _ in ()).throw(Rejected(504)))
    signal.signal(signal.SIGTERM, lambda *_: (_ for _ in ()).throw(Rejected(504)))
    signal.alarm(q['timeoutSeconds'])
    backups = os.open('/backups', DIRECTORY)
    try:
        if q['operation'] == 'import':
            result = import_archive(backups, s, q)
        else:
            root = directory(backups, path_parts(layout(s)))
            writer_lock = None
            try:
                result, entries, manifest = plan(root, backups, s, q)
                removing_collection = q['operation'] == 'delete' and s['kind'] == 'logs' and s['engine'] in ('mysql', 'mariadb', 'mongodb', 'cassandra')
                if removing_collection:
                    if s['engine'] in ('mysql', 'mariadb'):
                        require(manifest.get('credentialsRemoved') is True and
                                (manifest.get('kind') == 'failed' or manifest.get('kind') == 'stopped' and manifest.get('activeLogExcluded') is True), 409)
                        writer_lock, info = open_file(root, 'writer.lock')
                        try:
                            fcntl.flock(writer_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                        except BlockingIOError:
                            raise Rejected(409)
                        require(info.st_size == 0, 409)
                        entries.append(descriptor('writer.lock', 0, sha(b'')))
                    else:
                        require(manifest.get('state') in (('stopped', 'failed') if s['engine'] in ('cassandra', 'mongodb') else ('stopped',)), 409)
                verify(root, entries, exact=removing_collection or s['kind'] == 'snapshot', allow_missing=q['operation'] == 'delete')
                if q['operation'] == 'export':
                    export(root, entries, layout(s))
                    return 0
                if q['operation'] == 'delete':
                    erase(root, entries, primary_name(root, s))
                    remove_empty_directories(root)
                    parts = path_parts(layout(s))
                    parent = directory(backups, parts[:-1])
                    try:
                        current = os.stat(parts[-1], dir_fd=parent, follow_symlinks=False)
                        require((current.st_dev, current.st_ino) == (os.fstat(root).st_dev, os.fstat(root).st_ino))
                        os.rmdir(parts[-1], dir_fd=parent)
                        os.fsync(parent)
                    finally:
                        os.close(parent)
            finally:
                if writer_lock is not None:
                    os.close(writer_lock)
                os.close(root)
        encoded = json.dumps(result, separators=(',', ':'), ensure_ascii=True).encode('utf-8')
        require(len(encoded) <= META_LIMIT)
        sys.stdout.buffer.write(encoded)
        sys.stdout.buffer.flush()
        return 0
    finally:
        os.close(backups)


if __name__ == '__main__':
    try:
        sys.exit(main())
    except SystemExit:
        raise
    except Rejected as error:
        sys.exit({400: 40, 403: 43, 409: 49, 504: 54}.get(error.status, 42))
    except FileNotFoundError:
        sys.exit(44)
    except Exception:
        # No native exceptions, filenames, metadata, or key material in logs.
        sys.exit(42)
