#!/bin/sh
set -e

# PostgreSQL archive_command wrapper
# If WAL-G S3 storage is configured, push to remote.
# Otherwise, keep WAL locally for later manual archive.

WAL_FILE="$1"

if [ -n "$WALG_S3_PREFIX" ] || [ -n "$WALG_FILE_PREFIX" ] || [ -n "$WALG_AZ_PREFIX" ] || [ -n "$WALG_SSH_PREFIX" ]; then
    umask 0002
    wal-g wal-push "$WAL_FILE"
else
    WAL_BASENAME=$(basename "$WAL_FILE")
    if [ ! -f "/var/lib/postgresql/wal_archive/$WAL_BASENAME" ]; then
        cp "$WAL_FILE" "/var/lib/postgresql/wal_archive/$WAL_BASENAME"
    fi
fi
