#!/usr/bin/env bash
# Runs the Playwright tests against the app image and the storefront's: builds them, starts them
# on a new RentalMimicE2E database with the clock in compose.e2e.yaml, and with Mailpit, which the
# app sends its emails to and the tests read them from, runs the tests, and stops them again.
# Needs Docker, Node 24 with pnpm, and Playwright's Chromium (pnpm exec playwright install chromium).
# Arguments go to Playwright, such as --headed or a test file.
set -euo pipefail
cd "$(dirname "$0")/.."

compose=(docker compose -f compose.yaml -f compose.e2e.yaml --profile app)
port="${APP_PORT:-8180}"
storefront_port="${STOREFRONT_PORT:-8280}"

"${compose[@]}" up --detach --wait sqlserver
"${compose[@]}" stop app storefront

# A new database each run; the development and demo databases are not touched.
"${compose[@]}" exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -Q "
  IF DB_ID(N'"'"'RentalMimicE2E'"'"') IS NOT NULL
  BEGIN
    ALTER DATABASE RentalMimicE2E SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE RentalMimicE2E;
  END"'

"${compose[@]}" up --detach --build app storefront
trap '"${compose[@]}" stop app storefront' EXIT

echo "Waiting for the app on http://localhost:$port, which migrates and seeds first..."
for _ in $(seq 1 120); do
  if curl --silent --fail --output /dev/null "http://localhost:$port/api/health"; then
    break
  fi
  sleep 2
done
curl --silent --fail --output /dev/null "http://localhost:$port/api/health"

echo "Waiting for the storefront on http://localhost:$storefront_port..."
for _ in $(seq 1 30); do
  if curl --silent --fail --output /dev/null "http://localhost:$storefront_port/privacy"; then
    break
  fi
  sleep 2
done
curl --silent --fail --output /dev/null "http://localhost:$storefront_port/privacy"

E2E_PASSWORD="$("${compose[@]}" config --format json | jq --raw-output '.services.app.environment.Seed__Password')" \
E2E_BASE_URL="http://localhost:$port" \
E2E_STOREFRONT_URL="http://localhost:$storefront_port" \
E2E_MAILPIT_URL="http://localhost:8025" \
  pnpm --dir frontend exec playwright test "$@"
