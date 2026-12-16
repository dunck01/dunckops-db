#!/bin/sh
set -e

WAL_FILE="$1"
WAL_BASENAME=$(basename "$WAL_FILE")

# Convert relative path to absolute if needed
if [ "${WAL_FILE#/}" = "$WAL_FILE" ]; then
    WAL_FILE="/var/lib/postgresql/data/${WAL_FILE}"
fi

REQUEST_BODY="{
  \"sourceContainer\": \"dunckops-postgres-demo\",
  \"walFile\": \"${WAL_FILE}\",
  \"environment\": {
    \"WALG_S3_PREFIX\": \"s3://pitr-local/demo/dunckops-postgres-demo\",
    \"AWS_ACCESS_KEY_ID\": \"minioadmin\",
    \"AWS_SECRET_ACCESS_KEY\": \"minioadmin123\",
    \"AWS_REGION\": \"us-east-1\",
    \"AWS_ENDPOINT\": \"http://minio:9000\",
    \"AWS_S3_FORCE_PATH_STYLE\": \"true\"
  }
}"

wget -q -O /tmp/wal-push.log \
  --header="X-Agent-Key: default-local-key" \
  --header="Content-Type: application/json" \
  --post-data="$REQUEST_BODY" \
  "http://host.docker.internal:8095/api/wal/archive" 2>&1

exit $?
