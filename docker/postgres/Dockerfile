# Builder stage to compile native C su-exec as drop-in replacement for gosu
FROM debian:trixie-slim@sha256:faa19aad47c2bab02ff384beff2e98af8a452d6a089015a639b502e123d48979 AS builder

RUN apt-get -o Acquire::ForceIPv4=true -o Acquire::Retries=5 -o Acquire::http::Timeout=15 -o Acquire::http::Pipeline-Depth=0 update \
    && apt-get -o Acquire::ForceIPv4=true -o Acquire::Retries=5 -o Acquire::http::Timeout=15 -o Acquire::http::Pipeline-Depth=0 upgrade -y \
    && apt-get -o Acquire::ForceIPv4=true -o Acquire::Retries=5 -o Acquire::http::Timeout=15 -o Acquire::http::Pipeline-Depth=0 install -y --no-install-recommends gcc libc6-dev \
    && rm -rf /var/lib/apt/lists/*
COPY su-exec.c /tmp/su-exec.c
RUN gcc -Wall -O2 /tmp/su-exec.c -o /tmp/gosu && strip /tmp/gosu

# Stage 1: Hardened PostgreSQL 19.0 (pinned) on Debian 13 (Trixie)
FROM postgres:19.0-trixie@sha256:4ea94de574c17f0372722806c949757050fbb1cd7648410fe45d6bba275cc00e AS stage-1

ENV PG_MAJOR=19 \
    PGDATA=/var/lib/postgresql/19/docker \
    LANG=en_US.utf8

# Apply security updates, including PostgreSQL patches within major version 19.
RUN apt-get -o Acquire::ForceIPv4=true -o Acquire::Retries=5 -o Acquire::http::Timeout=15 -o Acquire::http::Pipeline-Depth=0 update \
    && apt-get -o Acquire::ForceIPv4=true -o Acquire::Retries=5 -o Acquire::http::Timeout=15 -o Acquire::http::Pipeline-Depth=0 upgrade -y \
    && apt-get clean \
    && rm -rf /var/lib/apt/lists/*

# 2. Replace Go-based gosu with native C su-exec binary (eliminates Go stdlib CVEs)
COPY --from=builder /tmp/gosu /usr/local/bin/gosu
RUN chmod +x /usr/local/bin/gosu

# 3. Ensure new databases accept TCP connections over port mappings and prepare versioned PGDATA parent volume
RUN sed -ri "s!^#?(listen_addresses)\s*=\s*\S+.*!\1 = '*'!" "/usr/share/postgresql/${PG_MAJOR}/postgresql.conf.sample" \
    && grep -F "listen_addresses = '*'" "/usr/share/postgresql/${PG_MAJOR}/postgresql.conf.sample" \
    && mkdir -p /var/lib/postgresql /var/lib/postgresql/19/docker /docker-entrypoint-initdb.d /var/run/postgresql \
    && chown -R postgres:postgres /var/lib/postgresql /var/run/postgresql

# Stage 2: Squash rootfs so shadowed upstream Go gosu layer is absent from final OCI layers
FROM scratch

COPY --from=stage-1 / /

LABEL org.opencontainers.image.base.name="docker.io/library/postgres:19.0-trixie" \
      org.opencontainers.image.title="logonexus-postgres" \
      org.opencontainers.image.description="Hardened PostgreSQL 19.0 (pinned) on Debian 13 (Trixie)" \
      org.opencontainers.image.version="19.0-trixie"

ENV PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/usr/lib/postgresql/19/bin \
    PG_MAJOR=19 \
    PGDATA=/var/lib/postgresql/19/docker \
    LANG=en_US.utf8

STOPSIGNAL SIGINT
VOLUME /var/lib/postgresql

ENTRYPOINT ["docker-entrypoint.sh"]
EXPOSE 5432
CMD ["postgres"]
