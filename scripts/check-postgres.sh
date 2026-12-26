#!/usr/bin/env bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"

fail() { printf 'PostgreSQL acceptance: %s\n' "$*" >&2; exit 1; }

# The tests reset schemas and start local processes. Refuse inherited app configuration
# (case-insensitive in .NET), including the environment provider's connection-string aliases.
shopt -s nocasematch
while IFS= read -r variable; do
    case "$variable" in
        FLOWPILOT_TEST_POSTGRES* | FLOWPILOT_TEST_DEVICEHOST_DLL | FLOWPILOT_LOCK_DIR | \
        FLOWPILOT_DEVICEHOST_* | *FlowPilot__* | *ConnectionStrings__FlowPilot | *CONNSTR_FlowPilot)
            [[ -z "${!variable}" ]] || fail 'unset external test/development database and DeviceHost overrides before running this lane'
            ;;
    esac
done < <(compgen -e)
shopt -u nocasematch
[[ -z "${DOCKER_HOST:-}" ]] || fail 'DOCKER_HOST overrides are not supported; use a local Docker context'
for tool in docker dotnet python3; do
    command -v "$tool" >/dev/null || fail "$tool is required"
done
context="$(docker context show)" || fail 'cannot select a Docker context'
endpoint="$(docker context inspect "$context" --format '{{.Endpoints.docker.Host}}')" ||
    fail 'cannot inspect the Docker context'
case "$endpoint" in
    unix:///* | npipe:////./pipe/*) ;;
    *) fail 'Docker context must use a local Unix socket or Windows named pipe' ;;
esac
docker --context "$context" info --format '{{.ServerVersion}}' >/dev/null || fail 'the local Docker daemon is unavailable'

scratch="$(mktemp -d)"
results="$(mktemp -d)"
printf 'PostgreSQL TRX: %s\n' "$results"
project="fp-accept-$(python3 -c 'import secrets; print(secrets.token_hex(12))')"
export POSTGRES_DB="${project//-/_}"
export POSTGRES_USER="$POSTGRES_DB"
export POSTGRES_PASSWORD="$(python3 -c 'import secrets; print(secrets.token_hex(24))')"
export POSTGRES_PORT=0
unset COMPOSE_ENV_FILES COMPOSE_PROFILES COMPOSE_COMPATIBILITY
: >"$scratch/empty.env"
compose=(docker --context "$context" compose --env-file "$scratch/empty.env" --project-name "$project" -f "$repo/compose.yaml")
started=false
cleanup() {
    local status=$?
    trap - EXIT INT TERM
    if "$started" && ! "${compose[@]}" down --volumes; then
        printf 'Could not clean up disposable Compose project %s. No other project was targeted.\n' "$project" >&2
        status=1
    fi
    rm -rf -- "$scratch"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

existing="$("${compose[@]}" ps -aq)" || fail 'cannot inspect the new Compose project'
[[ -z "$existing" ]] || fail 'refusing to reuse an existing Compose container'
if docker --context "$context" volume inspect "${project}_postgres-data" >/dev/null 2>&1; then
    fail 'refusing to reuse an existing PostgreSQL volume'
fi
started=true
"${compose[@]}" up --wait --wait-timeout 90 postgres
address="$("${compose[@]}" port postgres 5432)" || fail 'cannot determine the disposable PostgreSQL port'
[[ "$address" =~ ^127\.0\.0\.1:([1-9][0-9]{0,4})$ ]] || fail 'PostgreSQL was not published on a single IPv4 loopback port'
port="${BASH_REMATCH[1]}"
(( port > 1024 && port <= 65535 && port != 55432 )) || fail 'invalid or development PostgreSQL port'

# pg_isready alone accepts bad credentials. Authenticate over TCP and verify that this is the fresh test DB.
actual="$("${compose[@]}" exec -T postgres sh -ec '
    export PGPASSWORD="$POSTGRES_PASSWORD"
    psql -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -X -At -v ON_ERROR_STOP=1 \
        -c "SELECT current_database(), current_user, to_regclass('\''public.schema_migrations'\'') IS NULL"
')" || fail 'could not authenticate against the disposable PostgreSQL instance'
[[ "$actual" == "$POSTGRES_DB|$POSTGRES_USER|t" ]] || fail 'PostgreSQL identity or empty database check failed'

# The server sees the container interface behind Docker's loopback port mapping.
cluster_id="$("${compose[@]}" exec -T postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -X -At -v ON_ERROR_STOP=1 \
    -c 'SELECT system_identifier FROM pg_control_system()')" || fail 'cannot identify disposable cluster'
[[ "$cluster_id" =~ ^[0-9]+$ ]] || fail 'invalid cluster identifier'
export FLOWPILOT_TEST_POSTGRES_CLUSTER_ID="$cluster_id"

# B4 and spectral preview each require their own fresh database. Neither resets schemas.
second_db="${POSTGRES_DB}_second"
spectral_preview_db="${POSTGRES_DB}_spectral_preview"
"${compose[@]}" exec -T postgres sh -ec '
    export PGPASSWORD="$POSTGRES_PASSWORD"
    for database in "$@"; do
        createdb -h 127.0.0.1 -U "$POSTGRES_USER" -T template0 "$database"
    done
' sh "$second_db" "$spectral_preview_db" || fail 'could not create the dedicated B4 and spectral preview databases'

printf '%s\n' 'Verifying the disposable PostgreSQL connection and real Server startup before running schema-reset fixtures.'
dotnet build FlowPilot.sln --no-restore
export FLOWPILOT_TEST_POSTGRES="Host=127.0.0.1;Port=$port;Database=$POSTGRES_DB;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SECOND="Host=127.0.0.1;Port=$port;Database=$second_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW="Host=127.0.0.1;Port=$port;Database=$spectral_preview_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_POSTGRES_ACCEPTANCE=1
startup_test="FlowPilot.Tests.Host.ProductionProgramSmokeTests.PersistsWorkflowDraftAcrossProductionProgramRestart"
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
    --filter "FullyQualifiedName=$startup_test" --logger trx --results-directory "$results/startup"
python3 scripts/check_postgres_results.py "$results/startup" --startup-only

printf '%s\n' 'Running remaining PostgreSQL tests. Run the complementary non-database suite on Windows.'
dotnet test FlowPilot.sln --no-build --no-restore -m:1 --filter "RequiresPostgres=true&FullyQualifiedName!=$startup_test" \
    --logger trx --results-directory "$results/remaining"
python3 scripts/check_postgres_results.py "$results"
