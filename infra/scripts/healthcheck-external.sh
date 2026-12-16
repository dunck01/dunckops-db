#!/usr/bin/env sh
set -eu

URL="${1:-http://localhost:9000/health}"

curl -fsS "$URL" >/dev/null
printf 'OK %s\n' "$URL"
