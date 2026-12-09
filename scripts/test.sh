#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

echo "==> Building backend solution (-warnaserror)..."
dotnet build "$ROOT_DIR/backend/LabSoft.sln" -warnaserror

echo "==> Running backend tests..."
dotnet test "$ROOT_DIR/backend/LabSoft.sln" --no-build

echo "==> Building frontend..."
npm --prefix "$ROOT_DIR/frontend" run build

echo "==> Running frontend tests..."
npm --prefix "$ROOT_DIR/frontend" run test
