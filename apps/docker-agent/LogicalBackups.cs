using Docker.DotNet;
using Docker.DotNet.Models;
using System.Text;
using System.Text.RegularExpressions;

// Logical dumps of external / cloud-managed databases (RDS, Cloud SQL, Atlas...). Files live in the shared backups
// volume under logical/<company>/<backup>/; the worker encrypts and publishes them. Secrets travel only as container env.
internal sealed class LogicalBackups(IDockerClient docker, IConfiguration cfg, ILogger<LogicalBackups> logger)
{
    private readonly SemaphoreSlim gate = new(2, 2);

    internal sealed record DumpRequest(Guid CompanyId, Guid BackupId, string Engine, string Host, int Port, string Database,
        string Username, string Password, string Tls, string? MongoUri);
    internal sealed record VerifyRequest(Guid CompanyId, Guid BackupId, string Engine);
    internal sealed record RestoreRequest(Guid CompanyId, Guid BackupId, string Engine, string TargetContainer,
        string Username, string Password, string Database, string SourceDatabase);

    public async Task<IResult> DumpAsync(DumpRequest r, CancellationToken ct)
    {
        if (!Valid(r.CompanyId, r.BackupId, r.Engine) || r.Host.Length is 0 or > 255 || r.Host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            r.Port is < 1 or > 65535 || !Regex.IsMatch(r.Database, @"\A[A-Za-z0-9_$-]{1,64}\z") || r.Username.Length is 0 or > 128 ||
            r.Username.Any(char.IsControl) || r.Password.Length > 1024 || r.Tls is not ("disable" or "prefer" or "require" or "verify-full") ||
            r.Engine == "mongodb" && (r.MongoUri is null || !r.MongoUri.StartsWith("mongodb", StringComparison.Ordinal)))
            return Results.BadRequest(new { code = "logical_backup.invalid_request" });
        var env = new List<string> { $"CO={r.CompanyId:N}", $"BK={r.BackupId:N}", $"H={r.Host}", $"P={r.Port}", $"DB={r.Database}", $"U={r.Username}" };
        string image, script;
        switch (r.Engine)
        {
            case "postgresql":
                image = cfg["BACKUP_RUNTIME_IMAGE"] ?? "dunckops-backup-runtime:latest";
                env.AddRange([$"PGHOST={r.Host}", $"PGPORT={r.Port}", $"PGDATABASE={r.Database}", $"PGUSER={r.Username}", $"PGPASSWORD={r.Password}",
                    $"PGSSLMODE={r.Tls}", "PGCONNECT_TIMEOUT=15"]);
                script = Prologue + """
psql -Atqc 'show server_version' > "$d/version.txt"
pg_dump -Fc -Z6 --no-owner --no-privileges -f "$d/dump"
""" + "\n" + PostgresCounts("") + "\n" + Epilogue;
                break;
            case "mysql":
            case "mariadb":
            {
                var maria = r.Engine == "mariadb";
                image = cfg[maria ? "MARIADB_RESTORE_SERVER_IMAGE" : "MYSQL_RESTORE_SERVER_IMAGE"] ?? (maria ? "mariadb:11.4.13" : "mysql:8.4.11");
                var ssl = maria
                    ? r.Tls switch { "disable" => "--skip-ssl", "prefer" => "", "require" => "--ssl", _ => "--ssl --ssl-verify-server-cert" }
                    : r.Tls switch
                    {
                        // Without TLS, caching_sha2_password needs the server RSA key for the full authentication.
                        "disable" => "--ssl-mode=DISABLED --get-server-public-key", "prefer" => "--ssl-mode=PREFERRED --get-server-public-key",
                        "require" => "--ssl-mode=REQUIRED", _ => "--ssl-mode=VERIFY_IDENTITY"
                    };
                var client = maria ? "mariadb" : "mysql";
                var dump = maria ? "mariadb-dump" : "mysqldump --set-gtid-purged=OFF";
                env.AddRange([$"MYSQL_PWD={r.Password}", $"SSL={ssl}", $"CLI={client}"]);
                script = Prologue + $$"""
c() { $CLI $SSL --connect-timeout=15 -h"$H" -P"$P" -u"$U" "$@"; }
c -N -e 'select version()' > "$d/version.txt"
{{dump}} $SSL -h"$H" -P"$P" -u"$U" --single-transaction --quick --routines --triggers --no-tablespaces "$DB" | gzip -6 > "$d/dump"
""" + "\n" + MySqlCounts("c") + "\n" + Epilogue;
                break;
            }
            default:
                image = cfg["MONGO_OPERATIONS_RUNTIME_IMAGE"] ?? "dunckops-mongo-operations-runtime:development";
                env.Add($"URI={r.MongoUri}");
                script = Prologue + """
mongosh "$URI" --quiet --eval 'print(db.version())' > "$d/version.txt"
mongodump --uri="$URI" --db="$DB" --archive="$d/dump" --gzip --quiet
mongosh "$URI" --quiet --eval 'const t=db.getSiblingDB(process.env.DB); t.getCollectionNames().forEach(n=>print(n+"\t"+t.getCollection(n).countDocuments({})))' > "$d/manifest.tsv"
""" + "\n" + Epilogue;
                break;
        }
        return await RunAsync("dump", r.CompanyId, r.BackupId, image, env, script, await NetworkAsync(ct), ct);
    }

    public async Task<IResult> VerifyAsync(VerifyRequest r, CancellationToken ct)
    {
        if (!Valid(r.CompanyId, r.BackupId, r.Engine)) return Results.BadRequest(new { code = "logical_backup.invalid_request" });
        var env = new List<string> { $"CO={r.CompanyId:N}", $"BK={r.BackupId:N}" };
        string image, script;
        switch (r.Engine)
        {
            case "postgresql":
                image = cfg["LOGICAL_VERIFY_POSTGRES_IMAGE"] ?? "postgres:17";
                env.AddRange(["PGHOST=/tmp", "PGUSER=postgres", "PGDATABASE=verify"]);
                script = Prologue + """
mkdir -p /tmp/pg && chown postgres /tmp/pg
su postgres -c "initdb -D /tmp/pg -A trust >/dev/null && pg_ctl -D /tmp/pg -o \"-c listen_addresses= -k /tmp\" -w start >/dev/null"
su postgres -c "createdb -h /tmp verify"
# Missing provider roles/extensions only produce warnings; the table set and row counts decide.
pg_restore -h /tmp -U postgres -d verify --no-owner --no-privileges "$d/dump" 2> "$d/restore.log" || true
""" + "\n" + PostgresCounts("verify-") + "\n" + Epilogue;
                break;
            case "mysql":
            case "mariadb":
            {
                var maria = r.Engine == "mariadb";
                image = cfg[maria ? "MARIADB_RESTORE_SERVER_IMAGE" : "MYSQL_RESTORE_SERVER_IMAGE"] ?? (maria ? "mariadb:11.4.13" : "mysql:8.4.11");
                env.AddRange(["DB=verify", $"CLI={(maria ? "mariadb" : "mysql")}"]);
                script = Prologue + (maria
                    ? "mariadb-install-db --user=mysql --datadir=/tmp/my --auth-root-authentication-method=normal >/dev/null 2>&1\n" +
                      "mariadbd --user=mysql --datadir=/tmp/my --socket=/tmp/my.sock --skip-networking --skip-log-bin >/tmp/my.log 2>&1 &\n"
                    : "mysqld --initialize-insecure --user=mysql --datadir=/tmp/my >/dev/null 2>&1\n" +
                      "mysqld --user=mysql --datadir=/tmp/my --socket=/tmp/my.sock --skip-networking --skip-log-bin --mysqlx=OFF >/tmp/my.log 2>&1 &\n") + """
c() { $CLI --socket=/tmp/my.sock -uroot "$@"; }
for i in $(seq 1 90); do c -e 'select 1' >/dev/null 2>&1 && break; sleep 1; done
c -e 'create database verify'
gunzip -c "$d/dump" | c verify
""" + "\n" + MySqlCounts("c", "verify-") + """
c -e 'shutdown' || true
""" + "\n" + Epilogue;
                break;
            }
            default:
                image = cfg["MONGO_OPERATIONS_RUNTIME_IMAGE"] ?? "dunckops-mongo-operations-runtime:development";
                script = Prologue + """
mkdir -p /tmp/db
mongod --dbpath /tmp/db --port 27999 --bind_ip 127.0.0.1 --fork --logpath /tmp/m.log >/dev/null
mongorestore --port 27999 --archive="$d/dump" --gzip --quiet
DB=$(mongosh --port 27999 --quiet --eval 'print(db.adminCommand({listDatabases:1}).databases.map(x=>x.name).filter(n=>!["admin","local","config"].includes(n))[0]||"")')
DB="$DB" mongosh --port 27999 --quiet --eval 'const t=db.getSiblingDB(process.env.DB); t.getCollectionNames().forEach(n=>print(n+"\t"+t.getCollection(n).countDocuments({})))' > "$d/verify-manifest.tsv"
mongod --dbpath /tmp/db --shutdown >/dev/null || true
""" + "\n" + Epilogue;
                break;
        }
        return await RunAsync("verify", r.CompanyId, r.BackupId, image, env, script, "none", ct);
    }

    public async Task<IResult> RestoreIntoAsync(RestoreRequest r, CancellationToken ct)
    {
        if (!Valid(r.CompanyId, r.BackupId, r.Engine) || !Regex.IsMatch(r.TargetContainer, @"\A[a-f0-9]{64}\z") ||
            !Regex.IsMatch(r.Database, @"\A[A-Za-z0-9_$-]{1,64}\z") || !Regex.IsMatch(r.SourceDatabase, @"\A[A-Za-z0-9_$-]{1,64}\z") ||
            r.Username.Length is 0 or > 128 || r.Username.Any(char.IsControl) || r.Password.Length > 1024)
            return Results.BadRequest(new { code = "logical_backup.invalid_request" });
        ContainerInspectResponse target;
        try { target = await docker.Containers.InspectContainerAsync(r.TargetContainer, ct); }
        catch (DockerContainerNotFoundException) { return Results.NotFound(new { code = "logical_backup.target_missing" }); }
        // Only a running database the panel created for this company may receive a restore.
        if (target.State?.Running != true || target.Config?.Labels is not { } labels ||
            !labels.TryGetValue("pitr.managed", out var managed) || managed != "true" ||
            !labels.TryGetValue("pitr.company-id", out var owner) || owner != r.CompanyId.ToString("D"))
            return Results.Json(new { code = "logical_backup.target_ineligible" }, statusCode: 403);
        var env = new List<string> { $"CO={r.CompanyId:N}", $"BK={r.BackupId:N}", $"DB={r.Database}", $"SRC={r.SourceDatabase}", $"U={r.Username}" };
        string image, script;
        switch (r.Engine)
        {
            case "postgresql":
                image = cfg["BACKUP_RUNTIME_IMAGE"] ?? "dunckops-backup-runtime:latest";
                env.AddRange(["PGHOST=127.0.0.1", "PGPORT=5432", $"PGDATABASE={r.Database}", $"PGUSER={r.Username}", $"PGPASSWORD={r.Password}"]);
                script = Prologue + """
pg_restore -d "$DB" --no-owner --no-privileges "$d/dump" 2> "$d/restore-into.log" || true
""" + "\n" + PostgresCounts("restored-") + "\n" + Epilogue;
                break;
            case "mysql":
            case "mariadb":
            {
                var maria = r.Engine == "mariadb";
                image = cfg[maria ? "MARIADB_RESTORE_SERVER_IMAGE" : "MYSQL_RESTORE_SERVER_IMAGE"] ?? (maria ? "mariadb:11.4.13" : "mysql:8.4.11");
                env.AddRange([$"MYSQL_PWD={r.Password}", $"CLI={(maria ? "mariadb" : "mysql")}"]);
                script = Prologue + """
c() { $CLI -h127.0.0.1 -P3306 -u"$U" "$@"; }
gunzip -c "$d/dump" | c "$DB"
""" + "\n" + MySqlCounts("c", "restored-") + "\n" + Epilogue;
                break;
            }
            default:
                image = cfg["MONGO_OPERATIONS_RUNTIME_IMAGE"] ?? "dunckops-mongo-operations-runtime:development";
                env.Add($"URI=mongodb://{Uri.EscapeDataString(r.Username)}:{Uri.EscapeDataString(r.Password)}@127.0.0.1:27017/?authSource=admin&directConnection=true");
                script = Prologue + """
mongorestore --uri="$URI" --archive="$d/dump" --gzip --nsFrom="$SRC.*" --nsTo="$DB.*" --quiet
mongosh "$URI" --quiet --eval 'const t=db.getSiblingDB(process.env.DB); t.getCollectionNames().forEach(n=>print(n+"\t"+t.getCollection(n).countDocuments({})))' > "$d/restored-manifest.tsv"
""" + "\n" + Epilogue;
                break;
        }
        return await RunAsync("restore", r.CompanyId, r.BackupId, image, env, script, "container:" + target.ID, ct);
    }

    // Raw string literals drop their final newline: every part is joined with an explicit "\n".
    private const string Prologue = """
set -euo pipefail
umask 000
d="/backups/logical/$CO/$BK"
mkdir -p "$d"

""";
    // The worker (non-root) must read and later delete the files.
    private const string Epilogue = """

chmod -R a+rwX "$d"
""";

    private static string PostgresCounts(string prefix) => $"""
psql -Atq -c "select format('select %L, count(*) from %I.%I', n.nspname||'.'||c.relname, n.nspname, c.relname) from pg_class c join pg_namespace n on n.oid=c.relnamespace where c.relkind='r' and n.nspname not in ('pg_catalog','information_schema') and n.nspname not like 'pg_toast%'" | while IFS= read -r q; do psql -AtqF "$(printf '\t')" -c "$q"; done > "$d/{prefix}manifest.tsv"

""";

    private static string MySqlCounts(string client, string prefix = "") => $"""
{client} -N -e "select concat('select ', quote(table_name), ', count(*) from \`', replace(table_name,'\`','\`\`'), '\`;') from information_schema.tables where table_schema='$DB' and table_type='BASE TABLE'" | {client} -N "$DB" > "$d/{prefix}manifest.tsv"

""";

    private static bool Valid(Guid company, Guid backup, string engine) =>
        company != Guid.Empty && backup != Guid.Empty && engine is "postgresql" or "mysql" or "mariadb" or "mongodb";

    private async Task<string> NetworkAsync(CancellationToken ct)
    {
        // Egress to the provider endpoint goes through the platform network, like the PostgreSQL backup runtime.
        var network = cfg["BACKUP_RUNTIME_NETWORK"] ?? cfg["ENGINE_PROVISIONING_NETWORK"];
        if (!string.IsNullOrWhiteSpace(network)) return network;
        await Task.CompletedTask;
        return "bridge";
    }

    private async Task<IResult> RunAsync(string operation, Guid company, Guid backup, string imageName, List<string> env, string script,
        string network, CancellationToken ct)
    {
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(5), ct)) return Results.Json(new { code = "logical_backup.agent_busy" }, statusCode: 409);
        string? id = null;
        try
        {
            var image = await RuntimeImageCache.EnsureAsync(docker, cfg, imageName, ct);
            var volume = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Name = $"pitr-logical-{operation}-{backup:N}", Image = image.ID, User = "0:0", Env = env,
                Entrypoint = ["/bin/bash", "-c", script],
                Labels = new Dictionary<string, string> { ["pitr.logical-backup"] = backup.ToString("N"), ["pitr.company-id"] = company.ToString("D") },
                HostConfig = new HostConfig
                {
                    NetworkMode = network, CapDrop = ["NET_RAW", "MKNOD", "SYS_CHROOT"], SecurityOpt = ["no-new-privileges:true"],
                    Memory = 2048L * 1024 * 1024, PidsLimit = 512, LogConfig = new LogConfig { Type = "json-file" },
                    Mounts = [new Mount { Type = "volume", Source = volume, Target = "/backups", VolumeOptions = new VolumeOptions { NoCopy = true } }]
                }
            }, ct);
            id = created.ID;
            await docker.Containers.StartContainerAsync(id, new ContainerStartParameters(), ct);
            var minutes = int.TryParse(cfg["BACKUP_RUNTIME_TIMEOUT_MINUTES"], out var m) && m > 0 ? m : 720;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(minutes));
            var exit = await docker.Containers.WaitContainerAsync(id, deadline.Token);
            if (exit.StatusCode == 0) return Results.Json(new { ok = true });
            var code = Classify(await TailAsync(id, ct));
            logger.LogWarning("Logical backup {Operation} {BackupId} failed with {Code} (exit {Exit}).", operation, backup, code, exit.StatusCode);
            return Results.Json(new { code }, statusCode: 422);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return Results.Json(new { code = "logical_backup.timeout" }, statusCode: 504); }
        catch (DockerImageNotFoundException)
        { return Results.Json(new { code = "logical_backup.image_unavailable" }, statusCode: 503); }
        finally
        {
            if (id != null)
                try { await docker.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); }
                catch (DockerApiException) { }
            gate.Release();
        }
    }

    private async Task<string> TailAsync(string id, CancellationToken ct)
    {
        using var logs = await docker.Containers.GetContainerLogsAsync(id, false, new ContainerLogsParameters { ShowStderr = true, ShowStdout = true, Tail = "40" }, ct);
        var (stdout, stderr) = await logs.ReadOutputToEndAsync(ct);
        return stdout + "\n" + stderr;
    }

    // Raw tool output may echo hosts or identifiers; only a fixed code leaves the agent.
    private static string Classify(string output)
    {
        var o = output.ToLowerInvariant();
        if (o.Contains("ssl") || o.Contains("tls") || o.Contains("certificate")) return "logical_backup.tls_failed";
        if (o.Contains("password authentication failed") || o.Contains("access denied for user") && !o.Contains("to database") ||
            o.Contains("authentication failed") || o.Contains("auth failed")) return "logical_backup.auth_failed";
        if (o.Contains("permission denied") || o.Contains("access denied") || o.Contains("not authorized") || o.Contains("insufficient privilege"))
            return "logical_backup.privileges_missing";
        if (o.Contains("could not connect") || o.Contains("can't connect") || o.Contains("timed out") || o.Contains("no route") ||
            o.Contains("could not translate host") || o.Contains("unknown mysql server host") || o.Contains("server selection") || o.Contains("connection refused"))
            return "logical_backup.connect_failed";
        if (o.Contains("does not exist") || o.Contains("unknown database")) return "logical_backup.database_missing";
        if (o.Contains("no space left")) return "logical_backup.disk_full";
        return "logical_backup.tool_failed";
    }
}
