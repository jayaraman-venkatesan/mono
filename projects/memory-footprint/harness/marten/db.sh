#!/usr/bin/env bash
# PostgreSQL for the Marten harness: a pinned image, a fixed port, fixed settings.
# Usage: db.sh start | stop | image | info
set -euo pipefail

IMAGE="postgres:17.12-alpine@sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73"
NAME="mf-marten-pg"
PORT=54329
# fsync and synchronous_commit are off: the harness measures client memory, and
# durable commits would only add disk noise to the timings.
SETTINGS=(
  -c shared_buffers=128MB
  -c max_connections=60
  -c fsync=off
  -c synchronous_commit=off
  -c full_page_writes=off
  -c max_wal_size=2GB
  -c checkpoint_timeout=30min
)
LIMITS=(--memory 1g --cpus 2 --shm-size 256m)
CONFIG="$IMAGE port=$PORT ${LIMITS[*]} ${SETTINGS[*]}"

running_config() {
  docker inspect -f '{{.State.Running}} {{index .Config.Labels "mf.config"}}' "$NAME" 2>/dev/null || true
}

wait_ready() {
  for _ in $(seq 1 60); do
    # The image's init phase runs a temporary server on a socket only, so a TCP probe
    # succeeds only once the final server is up.
    if docker exec "$NAME" pg_isready -q -h 127.0.0.1 -p 5432 -U postgres -d marten; then
      return 0
    fi
    sleep 1
  done
  echo "PostgreSQL did not become ready" >&2
  docker logs --tail 30 "$NAME" >&2
  return 1
}

start() {
  if [ "$(running_config)" = "true $CONFIG" ]; then
    wait_ready
    return 0
  fi
  docker rm -f "$NAME" >/dev/null 2>&1 || true
  docker run -d --name "$NAME" --label "mf.config=$CONFIG" \
    -p "127.0.0.1:$PORT:5432" "${LIMITS[@]}" \
    -e POSTGRES_HOST_AUTH_METHOD=trust -e POSTGRES_DB=marten \
    "$IMAGE" "${SETTINGS[@]}" >/dev/null
  wait_ready
}

stop() {
  docker rm -f "$NAME" >/dev/null 2>&1 || true
}

# What the running container is, as opposed to what this script asks for.
info() {
  local id
  id="$(docker inspect -f '{{.Image}}' "$NAME")"
  echo "image pinned: $IMAGE"
  echo "image id: $id"
  echo "image repo digests: $(docker image inspect -f '{{join .RepoDigests " "}}' "$id")"
  echo "server: $(docker exec "$NAME" psql -U postgres -d marten -Atc 'select version()')"
  echo "container config: $(running_config)"
}

case "${1:-}" in
  start) start ;;
  stop) stop ;;
  image) echo "$IMAGE" ;;
  info) info ;;
  *) echo "usage: $0 start | stop | image | info" >&2; exit 2 ;;
esac
