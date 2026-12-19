# Control database of the DunckOps platform: the official PostgreSQL Alpine image without the LLVM JIT
# (~200 MB). JIT only speeds up very large analytic queries, which the control database never runs; without
# llvmjit.so PostgreSQL plans and runs every query normally (pg_jit_available() returns false).
# The image is flattened so the removed files do not stay behind in a lower layer.
ARG POSTGRES_IMAGE=docker.io/library/postgres:17-alpine
FROM ${POSTGRES_IMAGE} AS source
RUN set -eux; \
    rm -rf /usr/local/lib/postgresql/llvmjit.so /usr/local/lib/postgresql/llvmjit_types.bc \
        /usr/local/lib/postgresql/bitcode /usr/lib/libLLVM* /usr/lib/llvm[0-9]*; \
    ! ldd /usr/local/bin/postgres | grep -qi llvm; \
    postgres --version

FROM scratch
COPY --from=source / /
ENV PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin \
    LANG=en_US.utf8 \
    PG_MAJOR=17 \
    PGDATA=/var/lib/postgresql/data
LABEL org.opencontainers.image.source="https://github.com/dunck01/dunckops-db" \
      org.opencontainers.image.description="DunckOps control database (PostgreSQL 17 without JIT)"
VOLUME /var/lib/postgresql/data
EXPOSE 5432
STOPSIGNAL SIGINT
ENTRYPOINT ["docker-entrypoint.sh"]
CMD ["postgres"]
