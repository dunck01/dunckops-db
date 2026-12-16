ARG POSTGRES_MAJOR=18
FROM docker.io/library/postgres:${POSTGRES_MAJOR}-alpine

# Install curl, ca-certificates, and gcompat (glibc compatibility for Ubuntu WAL-G binary on Alpine)
RUN apk add --no-cache ca-certificates curl gcompat

# Download WAL-G v3.0.5
ARG WALG_VERSION=3.0.5
ARG TARGETARCH
RUN set -eux; \
    arch="${TARGETARCH:-amd64}"; \
    case "$arch" in \
      amd64) walg_asset="wal-g-pg-ubuntu-20.04-amd64" ;; \
      arm64) walg_asset="wal-g-pg-ubuntu20.04-aarch64" ;; \
      *) echo "Unsupported architecture: $arch" >&2; exit 1 ;; \
    esac; \
    curl -fsSL -o /usr/local/bin/wal-g \
      "https://github.com/wal-g/wal-g/releases/download/v${WALG_VERSION}/${walg_asset}"; \
    chmod +x /usr/local/bin/wal-g; \
    wal-g --version

# Copy wrapper script for archive_command fallback
COPY wal-push-wrapper.sh /usr/local/bin/wal-push-wrapper.sh
RUN chmod +x /usr/local/bin/wal-push-wrapper.sh

# Enable query performance collection in each database initialized from this image.
COPY init-query-performance.sql /docker-entrypoint-initdb.d/20-query-performance.sql

# Ensure local WAL archive dir exists (fallback path) and belongs to postgres user
RUN mkdir -p /var/lib/postgresql/wal_archive && chown -R postgres:postgres /var/lib/postgresql/wal_archive

# Enable WAL archiving by default when container starts
CMD ["postgres", "-c", "archive_mode=on", "-c", "archive_command=/usr/local/bin/wal-push-wrapper.sh %p", "-c", "shared_preload_libraries=pg_stat_statements"]
