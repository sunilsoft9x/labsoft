#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v docker >/dev/null 2>&1; then
  echo "Error: docker CLI is not installed or not in PATH." >&2
  exit 1
fi

if ! docker info >/dev/null 2>&1; then
  echo "Error: Docker daemon is not running or not reachable." >&2
  exit 1
fi

echo "==> Starting local dev services (Postgres 18 and Mailpit)..."
docker compose -f "$ROOT_DIR/compose.dev.yaml" up -d --wait

echo "==> Dev services are healthy:"
docker compose -f "$ROOT_DIR/compose.dev.yaml" ps
echo ""
echo "PostgreSQL 18 : localhost:5432 (db: labsoft, user: labsoft_owner)"
echo "Mailpit SMTP  : localhost:1025"
echo "Mailpit UI    : http://localhost:8025"
