# Logical backups (external and cloud-managed databases)

For databases registered by connection string without an SSH-prepared server (`DatabaseProvider.External`, `ServerId == null`, marked `logical_backup_only` at registration; managed databases created inside a DunckOps PostgreSQL keep WAL-G and are not affected):
RDS, Aurora, Cloud SQL, Azure Database, Atlas and similar, where disk, WAL/binlog/oplog and `nodetool` are out of reach.

- Engines: PostgreSQL (`pg_dump -Fc`, client 17), MySQL (`mysqldump --single-transaction`), MariaDB (`mariadb-dump`), MongoDB (`mongodump --archive --gzip`). Cassandra-as-a-service (Astra, Keyspaces) is not supported.
- Flow: `LogicalBackupService` (worker) → agent `/api/logical-backups/{dump|verify|restore-into}` (runtime container per operation, secrets only in container env) → files in the shared backups volume `logical/<company>/<backup>/` → worker encrypts (`EngineArtifactCrypto.TransferLogicalAsync`, per-backup data key), uploads write-once to the project storage (any provider, `Docs/storage-destinations.md`), reads it back to confirm, deletes the local copy.
- Schedule and retention: the database's backup policy (cron, days/count/hours/GFS); recurring job `logical-backup-scheduler` every 5 min. The PostgreSQL WAL-G scheduler skips these databases.
- Proof: once a week the newest backup is restored into a throwaway server (no network) and every table/collection recorded at dump time must come back; row counts are reported (a live source may change between dump and count, so counts are informative).
- Restore: always into a NEW managed database (same engine; MySQL 8.4, MariaDB 11.4, MongoDB 8.0, PostgreSQL of the source major), which then gets native protection. The new database is kept even when loading fails.
- TLS: taken from the connection string (`sslmode`/`SslMode`); unspecified = prefer. `verify-full` needs the provider CA in the tool image's trust store.
- No PITR: the panel says the provider keeps point-in-time recovery.
