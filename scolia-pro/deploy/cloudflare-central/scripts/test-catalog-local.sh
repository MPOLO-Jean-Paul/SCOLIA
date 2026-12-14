#!/usr/bin/env bash
# Base jetable sans liaison à un compte Cloudflare.
set -euo pipefail
cd "$(dirname "$0")/.."
sandbox="$(mktemp -d)"
trap 'rm -rf -- "$sandbox"' EXIT
cp -R migrations src "$sandbox/"
cp scripts/catalog-local.mjs "$sandbox/"
cd "$sandbox"
cat > wrangler.toml <<'TOML'
name = "scolia-test-local"
main = "src/index.mjs"
compatibility_date = "2026-05-01"
workers_dev = false
[[d1_databases]]
binding = "DB"
database_name = "scolia-local"
database_id = "00000000-0000-4000-8000-000000000001"
TOML
export WRANGLER_SEND_METRICS=false
npm install --no-fund --no-audit --no-save wrangler@4.173.1
node_modules/.bin/wrangler d1 migrations apply scolia-local --local
SCOLIA_TEMP_D1="$sandbox" node catalog-local.mjs
