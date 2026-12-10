#!/usr/bin/env sh
# Print the Cloudflare Zero Trust entries for LabSoft from ops/cloudflare/access-bypass.json, the same
# file the API's CloudflareAccessMiddleware is built with. Follow docs/runbook.md ("Cloudflare Access").
#   ./ops/cloudflare/print-access-setup.sh [hostname]
set -eu
DIR="$(cd "$(dirname "$0")" && pwd)"
FILE="$DIR/access-bypass.json"
HOST="${1:-${LABSOFT_HOSTNAME:-labsoft.chitkara.edu.in}}"

# The "bypass" array, one path per line (the file is plain JSON written by hand; no jq needed).
bypass="$(sed -n '/"bypass": \[/,/\]/p' "$FILE" | grep -o '"/[^"]*"' | tr -d '"')"
mobile="$(sed -n '/"mobile": {/,/}/p' "$FILE" | grep '"path"' | grep -o '"/[^"]*"' | tr -d '"')"

echo "1) Application \"LabSoft staff\" (self-hosted): destination $HOST (whole hostname, no path)"
echo "   Policy: Allow, include the Access group \"LabSoft staff\". Session duration 8h."
echo
echo "2) Application \"LabSoft public paths\" (self-hosted), Policy: Bypass, include Everyone."
echo "   Add one destination per line (Cloudflare allows several destinations per application;"
echo "   create a second application with the same policy if you run out):"
for p in $bypass; do echo "     $HOST$p"; done
echo
echo "3) Application \"LabSoft mobile app\" (self-hosted), Policy: Bypass, include Everyone."
echo "     $HOST$mobile"
echo "   The API accepts only LabSoft mobile tokens on this path (decision 2026-12-10)."
