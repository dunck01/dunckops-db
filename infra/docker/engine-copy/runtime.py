import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile


class Rejected(Exception):
    pass


def tools(engine, family):
    dump = "mariadb-dump" if engine == "mariadb" else "mysqldump"
    client = "mariadb" if engine == "mariadb" else "mysql"
    versions = []
    for tool in (dump, client):
        result = subprocess.run([tool, "--version"], capture_output=True, timeout=10, check=True)
        text = result.stdout.decode("utf-8", "replace").strip()
        pattern = r"(?:Distrib|from)\s+(\d+\.\d+)\." if engine == "mariadb" else r"Ver\s+(\d+\.\d+)\."
        match = re.search(pattern, text)
        if not match or match.group(1) != family or (("MariaDB" in text) != (engine == "mariadb")):
            raise Rejected("native_tool_family_mismatch")
        versions.append(text)
    return dump, client, versions


def quoted(value):
    # MySQL option-file quoting, not shell or SQL quoting.
    return '"' + str(value).replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n").replace("\r", "\\r") + '"'


def defaults(path, connection, engine):
    values = {"host": connection["host"], "port": connection["port"],
              "user": connection["username"], "password": connection["password"],
              "protocol": "TCP", "default-character-set": "utf8mb4"}
    mode = connection["sslMode"]
    if engine == "mysql":
        values["ssl-mode"] = {"None": "DISABLED", "Preferred": "PREFERRED", "Required": "REQUIRED",
                              "VerifyCA": "VERIFY_CA", "VerifyFull": "VERIFY_IDENTITY"}[mode]
    elif mode == "None":
        values["skip-ssl"] = "1"
    elif mode == "Preferred":
        # MariaDB CLI's permissive TLS mode matches the connector's Preferred policy.
        values["ssl"] = "1"
        values["ssl-verify-server-cert"] = "0"
    else:
        values["ssl"] = "1"
        values["ssl-verify-server-cert"] = "1" if mode in ("VerifyCA", "VerifyFull") else "0"
    with open(path, "x", encoding="utf-8") as handle:
        os.chmod(path, 0o600)
        handle.write("[client]\n")
        for key, value in values.items():
            handle.write(key + "=" + quoted(value) + "\n")


def main():
    os.umask(0o077)
    payload = json.loads(sys.stdin.buffer.readline(1024 * 1024))
    engine, family = payload["engine"], payload["family"]
    dump, client, versions = tools(engine, family)
    if payload["phase"] == "probe":
        source = payload["source"]
        with tempfile.TemporaryDirectory(prefix="probe-", dir="/run/engine-copy") as work:
            config = work + "/source.cnf"
            defaults(config, source, engine)
            result = subprocess.run([client, "--defaults-extra-file=" + config, "--batch", "--skip-column-names",
                                     source["database"], "--execute=SELECT VERSION(), DATABASE(), @@character_set_database, @@collation_database"],
                                    capture_output=True, timeout=30)
            if result.returncode != 0:
                raise Rejected("native_source_cli_preflight_failed")
            fields = result.stdout.decode("utf-8").strip().split("\t")
            if len(fields) != 4:
                raise Rejected("native_source_preflight_invalid")
        print(json.dumps({"exportToolVersion": versions[0], "importToolVersion": versions[1],
                          "sourceVersion": fields[0], "sourceDatabase": fields[1], "encoding": fields[2], "collation": fields[3]}))
        return
    if payload["phase"] != "copy":
        raise Rejected("invalid_copy_phase")
    source, target = payload["source"], payload["target"]
    identifiers = [source["database"], target["database"]] + payload["tables"]
    if any(not re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9_$-]{0,63}", name) for name in identifiers):
        raise Rejected("unsupported_identifier")
    with tempfile.TemporaryDirectory(prefix="copy-", dir="/run/engine-copy") as work:
        source_file, target_file = work + "/source.cnf", work + "/target.cnf"
        defaults(source_file, source, engine)
        defaults(target_file, target, engine)
        export = [dump, "--defaults-extra-file=" + source_file, "--single-transaction", "--quick",
                  "--skip-lock-tables", "--skip-add-locks", "--skip-comments", "--hex-blob",
                  "--skip-triggers", "--skip-events", "--skip-routines", "--no-tablespaces"]
        if engine == "mysql":
            export += ["--set-gtid-purged=OFF", "--column-statistics=0"]
        if not payload["tables"]:
            export += ["--no-data"]
        export += [source["database"]] + payload["tables"]
        restore = [client, "--defaults-extra-file=" + target_file, "--binary-mode=1", target["database"]]
        digest, transferred = hashlib.sha256(), 0
        producer = consumer = None
        try:
            with open(work + "/export.err", "xb") as export_errors, open(work + "/import.err", "xb") as import_errors:
                producer = subprocess.Popen(export, stdout=subprocess.PIPE, stderr=export_errors)
                consumer = subprocess.Popen(restore, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=import_errors)
                while True:
                    chunk = producer.stdout.read(65536)
                    if not chunk:
                        break
                    consumer.stdin.write(chunk)
                    digest.update(chunk)
                    transferred += len(chunk)
                consumer.stdin.close()
                if producer.wait() != 0:
                    raise Rejected("native_export_failed")
                if consumer.wait() != 0:
                    raise Rejected("native_import_failed")
        finally:
            for process in (producer, consumer):
                if process is not None and process.poll() is None:
                    process.kill()
                    process.wait(timeout=10)
        if transferred == 0:
            raise Rejected("empty_native_export")
        print(json.dumps({"format": "native-sql-single-database-v1", "exportToolVersion": versions[0],
                          "importToolVersion": versions[1], "dumpSha256": digest.hexdigest(),
                          "transferredBytes": transferred}))


try:
    main()
except Exception as error:
    # Never emit native diagnostics: connection errors can contain credentials or source data.
    code = str(error) if isinstance(error, Rejected) else "native_copy_failed"
    print(json.dumps({"code": code}), file=sys.stderr)
    sys.exit(1)
