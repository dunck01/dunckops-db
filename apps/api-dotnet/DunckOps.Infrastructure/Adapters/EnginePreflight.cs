using System.Data.Common;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using MongoDB.Bson;
using MongoDB.Driver;
using MySqlConnector;
using Npgsql;

namespace DunckOps.Infrastructure.Adapters;

// Only read-only database probes. Remediation is displayed, never executed.
public sealed class EnginePreflight(IEncryptionService encryption) : IEnginePreflight
{
    private static string L(string pt, string en) => LocalizedText.Select(pt, en);

    public async Task<EnginePreflightResult> RunAsync(DatabaseInstance instance, CancellationToken cancellationToken = default,
        string? certificateHost = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = budget.Token;
        var checks = new List<EnginePreflightCheck>();
        var authenticated = false;
        var engine = instance.Engine.ToString().ToLowerInvariant();
        void Add(string code, bool passed, string title, string pt, string en, string command, string severity = "blocking") =>
            checks.Add(new($"{engine}.{code}", severity, passed, title,
                passed ? L("Verificação confirmada.", "Check confirmed.") : L(pt, en),
                passed ? "" : command));

        try
        {
            if (instance.ConnectionSecret == null) throw new ArgumentException();
            var raw = encryption.Decrypt(instance.ConnectionSecret.EncryptedValue);
            if (instance.Engine == DatabaseEngine.Mongodb)
            {
                var settings = MongoClientSettings.FromConnectionString(QueryConnectionStrings.Mongo(instance, raw, ct));
                settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
                settings.ConnectTimeout = TimeSpan.FromSeconds(5);
                settings.HeartbeatInterval = TimeSpan.FromSeconds(1);
                settings.ReadPreference = ReadPreference.PrimaryPreferred;
                if (certificateHost != null)
                    settings.SslSettings = new SslSettings { ServerCertificateValidationCallback = (_, cert, chain, errors) => ValidateCertificate(cert, chain, errors, certificateHost) };
                var client = new MongoClient(settings);
                // Unlike ping, listing collections requires authentication/authorization.
                using var cursor = await client.GetDatabase(instance.DatabaseName).ListCollectionNamesAsync(cancellationToken: ct);
                await cursor.MoveNextAsync(ct);
                authenticated = true;
                Add("authentication_configured", settings.Credential != null, L("Autenticação MongoDB", "MongoDB authentication"),
                    "Conexão sem credencial. Confirme controle de acesso e crie usuário de backup antes de produção.",
                    "Connection without credentials. Verify access control and create a backup user before production.",
                    "use admin\ndb.createUser({user:'<user>',pwd:passwordPrompt(),roles:[{role:'backup',db:'admin'}]})", "warning");
                async Task<BsonDocument?> Probe(string db, BsonDocument command)
                {
                    try { return await client.GetDatabase(db).RunCommandAsync<BsonDocument>(command, cancellationToken: ct); }
                    catch (OperationCanceledException) { throw; }
                    catch { return null; }
                }
                var hello = await Probe("admin", new BsonDocument("hello", 1));
                var replicaSetName = hello?.GetValue("setName", BsonNull.Value);
                Add("replica_set", replicaSetName is { IsString: true }, "Replica Set", "Replica Set ausente. Configure replication.replSetName, reinicie mongod e inicie o conjunto.", "Replica Set missing. Configure replication.replSetName, restart mongod, then initiate the set.", "# mongod.conf\nreplication:\n  replSetName: rs0\n# mongosh, após reiniciar mongod / after restarting mongod\nrs.initiate()");
                Add("primary", hello?.GetValue("isWritablePrimary", false).ToBoolean() == true, "PRIMARY", "Conecte ao PRIMARY do Replica Set.", "Connect to the Replica Set PRIMARY.", "db.hello()\n// mongodb://<user>:<password>@<primary>:27017/<db>?replicaSet=<replicaSet>&authSource=<authSource>");
                var status = await Probe("admin", new BsonDocument("replSetGetStatus", 1));
                Add("replica_set_status", status != null, "replSetGetStatus", "Usuário não consegue consultar o estado do Replica Set. Peça ao administrador para validar configuração e estado.", "User cannot query Replica Set status. Ask the administrator to validate configuration and state.", "use admin\ndb.grantRolesToUser('<user>', [{role:'clusterMonitor',db:'admin'}])", "warning");
                var oplog = await Probe("local", new BsonDocument { { "find", "oplog.rs" }, { "filter", new BsonDocument() }, { "limit", 1 }, { "singleBatch", true } });
                Add("oplog_access", oplog != null, "Oplog", "Oplog inacessível; mongodump --oplog exige acesso ao Replica Set.", "Oplog inaccessible; mongodump --oplog requires Replica Set access.", "use admin\ndb.grantRolesToUser('<user>', [{role:'backup',db:'admin'}])");
                var roles = await Probe("admin", new BsonDocument { { "connectionStatus", 1 }, { "showPrivileges", true } });
                var roleList = roles?.GetValue("authInfo", new BsonDocument()).AsBsonDocument.GetValue("authenticatedUserRoles", new BsonArray()).AsBsonArray;
                Add("backup_roles", roleList?.Any(r => r.AsBsonDocument.GetValue("db", "") == "admin" && r.AsBsonDocument.GetValue("role", "").AsString is "backup" or "root") == true,
                    "mongodump --oplog", "Confirme papel backup em admin para copiar coleções e documentos com Oplog.", "Confirm the backup role on admin to copy collections and documents with Oplog.", "use admin\ndb.grantRolesToUser('<user>', [{role:'backup',db:'admin'}])");
            }
            else if (instance.Engine == DatabaseEngine.Cassandra)
            {
                await using var cql = await CassandraCql.ConnectAsync(instance, raw, ct);
                // Schema read requires an authenticated, authorized session.
                var keyspaceRows = (await cql.ExecuteAsync(new Cassandra.SimpleStatement(
                    "SELECT replication FROM system_schema.keyspaces WHERE keyspace_name = ?", instance.DatabaseName), ct)).ToList();
                authenticated = true;
                async Task<List<Cassandra.Row>?> Rows(string cql_, params object[] values)
                {
                    try { return (await cql.ExecuteAsync(new Cassandra.SimpleStatement(cql_, values), ct)).ToList(); }
                    catch (OperationCanceledException) { throw; }
                    catch { return null; }
                }
                var release = (await Rows("SELECT release_version FROM system.local"))?.FirstOrDefault()?.GetValue<string>("release_version") ?? "";
                Add("version", release.StartsWith("5.0.", StringComparison.Ordinal), $"Apache Cassandra {release}".Trim(),
                    "Perfil homologável exige Apache Cassandra 5.0.x.", "The supported profile requires Apache Cassandra 5.0.x.",
                    "SELECT release_version FROM system.local;");
                Add("keyspace", keyspaceRows.Count == 1, "Keyspace", "Keyspace não encontrado ou sem permissão de leitura do schema.",
                    "Keyspace not found or schema read not permitted.", "DESCRIBE KEYSPACES;");
                var settings = (await Rows("SELECT name, value FROM system_views.settings"))?
                    .GroupBy(row => row.GetValue<string>("name")).ToDictionary(g => g.Key, g => g.First().GetValue<string>("value") ?? "", StringComparer.Ordinal);
                string Setting(params string[] names) => settings is null ? "" : names.Select(n => settings.GetValueOrDefault(n, "")).FirstOrDefault(v => v.Length > 0) ?? "";
                Add("authenticator", Setting("authenticator", "authenticator.class_name").Contains("PasswordAuthenticator", StringComparison.Ordinal),
                    "PasswordAuthenticator", "Autenticação por senha não confirmada. Configure PasswordAuthenticator no cassandra.yaml e reinicie o node.",
                    "Password authentication not confirmed. Configure PasswordAuthenticator in cassandra.yaml and restart the node.",
                    "# cassandra.yaml\nauthenticator:\n  class_name: PasswordAuthenticator");
                Add("authorizer", Setting("authorizer", "authorizer.class_name").Contains("CassandraAuthorizer", StringComparison.Ordinal),
                    "CassandraAuthorizer", "Controle de permissões por role não confirmado. Configure CassandraAuthorizer no cassandra.yaml.",
                    "Role permission control not confirmed. Configure CassandraAuthorizer in cassandra.yaml.",
                    "# cassandra.yaml\nauthorizer:\n  class_name: CassandraAuthorizer");
                var peers = await Rows("SELECT peer FROM system.peers_v2");
                Add("single_node", peers is { Count: 0 }, "Single-node",
                    "O perfil atual aceita somente cluster de um node. Snapshot e commitlog de vários nodes exigem coordenação ainda não suportada.",
                    "The current profile only accepts a single-node cluster. Multi-node snapshots and commitlogs require coordination that is not supported yet.",
                    "nodetool status");
                var replication = keyspaceRows.FirstOrDefault()?.GetValue<IDictionary<string, string>>("replication");
                var factors = replication?.Where(kv => kv.Key != "class").Select(kv => int.TryParse(kv.Value, out var rf) ? rf : -1).ToList() ?? [];
                Add("replication_factor", factors.Count == 1 && factors[0] == 1, "Replication factor",
                    "Keyspace deve usar replication factor 1 em uma única datacenter neste perfil.",
                    "Keyspace must use replication factor 1 in a single datacenter in this profile.",
                    $"ALTER KEYSPACE {CassandraCql.QuoteIdentifier(instance.DatabaseName)} WITH replication = {{'class': 'NetworkTopologyStrategy', 'datacenter1': 1}};", "warning");
                var views = await Rows("SELECT view_name FROM system_schema.views WHERE keyspace_name = ?", instance.DatabaseName);
                Add("materialized_views", views is { Count: 0 }, "Materialized views",
                    "Keyspace com materialized views não é suportado: o restore não reconstrói views de forma comprovada.",
                    "Keyspaces with materialized views are not supported: restore does not provably rebuild views.",
                    $"SELECT view_name FROM system_schema.views WHERE keyspace_name = '{instance.DatabaseName}';");
                var defaultRole = await Rows("SELECT can_login FROM system_auth.roles WHERE role = 'cassandra'");
                Add("default_superuser", defaultRole is not null && (defaultRole.Count == 0 || !defaultRole[0].GetValue<bool>("can_login")),
                    "Role cassandra", "Role padrão cassandra ativa ou não verificável. Crie um superuser próprio e desative o login da role cassandra.",
                    "Default cassandra role active or not verifiable. Create your own superuser and disable login for the cassandra role.",
                    "CREATE ROLE <admin> WITH SUPERUSER = true AND LOGIN = true AND PASSWORD = '<password>';\nALTER ROLE cassandra WITH LOGIN = false;", "warning");
                Add("commitlog_archiving_unverified", false, "Commitlog archiving",
                    "CQL não comprova commitlog_archiving.properties nem o volume de arquivo. O agente valida antes de iniciar a coleta.",
                    "CQL cannot verify commitlog_archiving.properties or the archive volume. The agent validates it before collection starts.",
                    "# conf/commitlog_archiving.properties\narchive_command=/bin/ln %path /var/lib/cassandra/commitlog_archive/%name");
            }
            else
            {
                await using DbConnection connection = instance.Engine switch
                {
                    DatabaseEngine.Postgresql => new NpgsqlConnection(PostgreSqlAdapter.ConnectionString(instance, raw)),
                    DatabaseEngine.Mysql or DatabaseEngine.Mariadb => new MySqlConnection(QueryConnectionStrings.MySql(instance, raw)),
                    _ => throw new NotSupportedException()
                };
                if (certificateHost != null)
                {
                    if (connection is NpgsqlConnection pg)
                        pg.SslClientAuthenticationOptionsCallback = options => options.RemoteCertificateValidationCallback =
                            (_, cert, chain, errors) => ValidateCertificate(cert, chain, errors, certificateHost);
                    if (connection is MySqlConnection my)
                        my.RemoteCertificateValidationCallback = (_, cert, chain, errors) => ValidateCertificate(cert, chain, errors, certificateHost);
                }
                await connection.OpenAsync(ct);
                authenticated = true;
                async Task<string?> Query(string sql)
                {
                    try
                    {
                        await using var cmd = connection.CreateCommand();
                        cmd.CommandText = sql;
                        cmd.CommandTimeout = 3;
                        var value = await cmd.ExecuteScalarAsync(ct);
                        return value is null or DBNull ? null : Convert.ToString(value);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { return null; }
                }
                switch (instance.Engine)
                {
                    case DatabaseEngine.Postgresql:
                        var knownVersion = int.TryParse(await Query("SHOW server_version_num"), out var version);
                        Add("version", knownVersion && version >= 120000, knownVersion ? $"PostgreSQL {version / 10000}.{version % 10000}" : "PostgreSQL", "Versão ausente ou anterior a 12. Atualize o servidor.", "Version unavailable or older than 12. Upgrade the server.", "SHOW server_version;", "warning");
                        Add("wal_level", await Query("SHOW wal_level") is "replica" or "logical", "wal_level", "WAL exige wal_level replica ou logical. Reinício necessário.", "WAL requires replica or logical wal_level. Restart required.", "ALTER SYSTEM SET wal_level = 'replica';\n# Reinicie o serviço / Restart the service");
                        Add("archive_mode", await Query("SHOW archive_mode") is "on" or "always", "archive_mode", "Arquivamento WAL desativado. Configure também archive_command com destino validado.", "WAL archiving disabled. Also configure archive_command with a verified destination.", "ALTER SYSTEM SET archive_mode = 'on';\n# Configure archive_command; reinicie / restart");
                        Add("backup_privilege", await Query("SELECT (rolsuper OR rolreplication)::text FROM pg_roles WHERE rolname = current_user") == "true", "basebackup", "Usuário exige REPLICATION ou superuser para basebackup.", "User requires REPLICATION or superuser for basebackup.", "ALTER ROLE \"<user>\" WITH REPLICATION;");
                        Add("archive_command", !string.IsNullOrWhiteSpace(await Query("SHOW archive_command")), "archive_command", "Configure e valide destino WAL antes de ativar PITR.", "Configure and validate the WAL destination before enabling PITR.", "ALTER SYSTEM SET archive_command = '/usr/local/bin/wal-g wal-push %p';\nSELECT pg_reload_conf();");
                        Add("archiver_health", await Query("SELECT (archived_count > 0 AND (last_failed_time IS NULL OR last_archived_time > last_failed_time))::text FROM pg_stat_archiver") == "true", "WAL / pg_stat_archiver",
                            "Arquivamento WAL sem evidência de sucesso ou com falha recente. Valide WAL-G e destino no host.", "WAL archiving has no success evidence or a recent failure. Validate WAL-G and destination on the host.",
                            "SELECT pg_switch_wal();\nSELECT archived_count, last_archived_time, failed_count, last_failed_time FROM pg_stat_archiver;");
                        break;
                    case DatabaseEngine.Mysql:
                    case DatabaseEngine.Mariadb:
                        Add("log_bin", await Query("SELECT @@GLOBAL.log_bin") == "1", "Binlog", "Binlog desativado. Edite my.cnf e reinicie o serviço.", "Binlog disabled. Edit my.cnf and restart the service.", "# my.cnf\n[mysqld]\nlog_bin=binlog\nserver_id=1");
                        Add("binlog_format", await Query("SELECT @@GLOBAL.binlog_format") == "ROW", "binlog_format", "Binlog deve usar ROW. Persista em my.cnf e reconecte as sessões.", "Binlog must use ROW. Persist in my.cnf and reconnect sessions.", "SET GLOBAL binlog_format = 'ROW';\n# my.cnf [mysqld]: binlog_format=ROW");
                        Add("binlog_row_image", await Query("SELECT @@GLOBAL.binlog_row_image") == "FULL", "binlog_row_image", "Use imagem FULL para recuperação consistente.", "Use FULL row image for consistent recovery.", "SET GLOBAL binlog_row_image = 'FULL';\n# my.cnf [mysqld]: binlog_row_image=FULL");
                        Add("server_id", ulong.TryParse(await Query("SELECT @@GLOBAL.server_id"), out var id) && id > 0, "server_id", "Defina server_id único e positivo em my.cnf.", "Set a unique positive server_id in my.cnf.", "# my.cnf\n[mysqld]\nserver_id=1");
                        var maria = instance.Engine == DatabaseEngine.Mariadb;
                        var nativeVersion = System.Text.RegularExpressions.Regex.Match(await Query("SELECT VERSION()") ?? "", @"^\d+\.\d+\.\d+").Value;
                        Add("version", nativeVersion.Length > 0, $"{(maria ? "MariaDB" : "MySQL")} {nativeVersion}", "Versão não confirmada.", "Version not confirmed.", "SELECT VERSION();", "info");
                        if (maria)
                            Add("gtid", await Query("SELECT @@GLOBAL.gtid_strict_mode") == "1", "GTID", "GTID não confirmado. Planeje alteração com administrador.", "GTID not confirmed. Plan the change with your administrator.", "# my.cnf [mysqld]\ngtid_strict_mode=ON", "warning");
                        else
                            Add("gtid", await Query("SELECT @@GLOBAL.gtid_mode") == "OFF", "gtid_mode",
                                "O perfil atual de recuperação por posição exige gtid_mode=OFF. Planeje a alteração com o administrador antes de coletar binlog.",
                                "The current position-based recovery profile requires gtid_mode=OFF. Plan the change with your administrator before collecting binlog.",
                                "# my.cnf [mysqld]\nenforce_gtid_consistency=ON\ngtid_mode=OFF", "warning");
                        // SHOW GRANTS returns multiple rows; inspect all, without returning account identifiers.
                        var grants = new List<string>();
                        try
                        {
                            await using var cmd = connection.CreateCommand(); cmd.CommandText = "SHOW GRANTS FOR CURRENT_USER"; cmd.CommandTimeout = 3;
                            await using var reader = await cmd.ExecuteReaderAsync(ct);
                            while (await reader.ReadAsync(ct)) grants.Add(reader.GetString(0).ToUpperInvariant());
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                        bool Grant(string privilege) => grants.Any(g => g.Contains(" ON *.* ") && (g.Contains("ALL PRIVILEGES") || g.Contains(privilege)));
                        Add("backup_privileges", Grant("RELOAD") && Grant("PROCESS") && Grant("LOCK TABLES") &&
                            (maria ? Grant("BINLOG MONITOR") || Grant("REPLICATION CLIENT") : Grant("REPLICATION CLIENT") && (nativeVersion.StartsWith("5.") || Grant("BACKUP_ADMIN"))), maria ? "Mariabackup" : "XtraBackup",
                            "Privilégios de backup não confirmados. Conceda permissões na conta correta.", "Backup privileges not confirmed. Grant permissions to the correct account.", maria ? "GRANT RELOAD, PROCESS, LOCK TABLES, BINLOG MONITOR ON *.* TO '<user>'@'<host>';" : nativeVersion.StartsWith("5.") ? "GRANT RELOAD, PROCESS, LOCK TABLES, REPLICATION CLIENT ON *.* TO '<user>'@'<host>';" : "GRANT RELOAD, PROCESS, LOCK TABLES, REPLICATION CLIENT, BACKUP_ADMIN ON *.* TO '<user>'@'<host>';");
                        break;
                }
            }
            return new(true, null, L("Conexão autenticada. Consulte os pré-requisitos abaixo.", "Authenticated connection. Review prerequisites below."), checks);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { cancellationToken.ThrowIfCancellationRequested(); throw; }
        catch (Exception ex)
        {
            if (authenticated)
            {
                checks.Add(new($"{engine}.preflight_unknown", "blocking", false,
                    L("Pré-requisitos desconhecidos", "Unknown prerequisites"),
                    L("Conexão autenticada, mas diagnóstico incompleto. Repita o teste antes de habilitar PITR.", "Connection authenticated, but diagnostics incomplete. Repeat the test before enabling PITR."), ""));
                return new(true, null, L("Conexão autenticada; pré-requisitos não confirmados.", "Connection authenticated; prerequisites not confirmed."), checks);
            }
            var code = ex switch
            {
                PostgresException p when p.SqlState is "28P01" or "28000" => "connection.authentication_failed",
                MySqlException m when m.Number is 1044 or 1045 or 1698 => "connection.authentication_failed",
                _ when HasAuthenticationFailure(ex) => "connection.authentication_failed",
                OperationCanceledException or TimeoutException => "connection.timeout",
                _ => "connection.failed"
            };
            return new(false, code, code == "connection.authentication_failed"
                ? L("Autenticação recusada. Confira usuário, senha e acesso ao banco ou serviço.", "Authentication refused. Check username, password and database or service access.")
                : L("Não foi possível autenticar e validar a conexão. Confira credenciais, serviço, TLS e acesso à rede.", "Unable to authenticate and validate the connection. Check credentials, service, TLS and network access."),
                [new($"{engine}.preflight_unknown", "blocking", false, L("Pré-requisitos desconhecidos", "Unknown prerequisites"), L("PITR não confirmado. Corrija a conexão e repita o diagnóstico.", "PITR not confirmed. Fix the connection and repeat diagnostics."), "")]);
        }
    }

    private static bool HasAuthenticationFailure(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
            if (current is MongoAuthenticationException) return true;
        if (CassandraCql.IsAuthenticationFailure(exception)) return true;
        return false;
    }

    private static bool ValidateCertificate(X509Certificate? certificate, X509Chain? presentedChain,
        SslPolicyErrors errors, string hostname)
    {
        if (certificate is not X509Certificate2 cert || !cert.MatchesHostname(hostname)
            || (errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) != SslPolicyErrors.None) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        if (presentedChain != null)
            foreach (var element in presentedChain.ChainElements) chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        return chain.Build(cert);
    }
}
