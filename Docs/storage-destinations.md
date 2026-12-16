# Backup destinations

Every destination goes through one object layer (`DunckOps.Infrastructure/Storage`: `IObjectStore`, `ObjectStoreFactory`): native engine artifacts, PostgreSQL integrity checks, PITR gap scans, replication, usage, deletion and the remote PostgreSQL archive. WAL-G (inside the PostgreSQL containers) gets its own variables from `WalGStorageEnvironment` (Azure/SFTP) or the existing S3/file builders.

| Provider | Bucket field | Access key | Secret | Endpoint | WAL-G |
|---|---|---|---|---|---|
| R2, S3, MinIO, custom S3 | bucket | access key id | secret key | S3 URL | `WALG_S3_PREFIX` |
| Azure Blob (`azure`) | container | account name | account key | empty = public cloud; sovereign `https://<account>.blob.<suffix>` | `WALG_AZ_PREFIX`, `AZURE_STORAGE_ACCOUNT`, `AZURE_STORAGE_ACCESS_KEY`, `AZURE_ENDPOINT_SUFFIX` |
| SFTP (`sftp`) | absolute base directory | user | password or OpenSSH private key | `host[:port]` + pinned host key (`host_key_fingerprint`) | `WALG_SSH_PREFIX`, `SSH_PORT`, `SSH_USERNAME`, `SSH_PASSWORD` |
| Local disk / NAS (`local`) | — | — | — | — | `WALG_FILE_PREFIX=/backups/...` |

## Rules and limits
- Writes are write-once where the format needs it (native artifacts, commit receipts, remote PostgreSQL archives): S3 `If-None-Match`, Azure `IfNoneMatch=*`, SFTP temporary file + rename (never overwrites), local temporary file + move.
- SFTP: the host key is read with "Read host key" (only for hosts listed in `SSH_ONBOARDING_ALLOWED_HOSTS`; otherwise paste the fingerprint) and must be confirmed against the server (`ssh-keygen -lf`); any other key is refused. PostgreSQL on SFTP needs password auth: WAL-G does not take an inline private key. WAL-G's SSH storage does not pin the host key itself; prefer SFTP for native engines or on a trusted network.
- Azure: WAL-G only addresses accounts as `<account>.blob.<suffix>`; Azurite-style endpoints work for native engines but not for PostgreSQL.
- Remote PostgreSQL protection accepts HTTPS S3, Azure (public or HTTPS endpoint) or SFTP with a pinned key; never the local disk, never a destination on the source host.
- Local disk / NAS: API and worker run as uid 1001; the `backups-init` compose service gives them the volume root on every `docker compose up`. A root-squashed NFS export must allow writes for uid 1001.
- NAS: install with `DUNCKOPS_BACKUP_NFS=host:/export[,nfs-options]` to create the `dunckops-local-backups` volume over NFS (the installer checks it can write). Only applies when the volume does not exist yet; moving an existing install means migrating the volume by hand. Offline installs create the volume the same way before `docker compose up`.
