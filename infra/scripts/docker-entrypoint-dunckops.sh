#!/bin/sh
set -e

echo "Running database migrations..."
npx prisma migrate deploy --schema packages/database/prisma/schema.prisma

echo "Starting DunckOps server..."
exec node apps/api/src/server.js
