#!/usr/bin/env bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"

fail() { printf 'PostgreSQL acceptance: %s\n' "$*" >&2; exit 1; }

skip_build=false
for arg in "$@"; do
    case "$arg" in
        --no-build) skip_build=true ;;
        *) fail "unknown argument: $arg" ;;
    esac
done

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
if [[ -n "${FLOWPILOT_TEST_RESULTS_DIR:-}" ]]; then
    mkdir -p "$FLOWPILOT_TEST_RESULTS_DIR"
    results="$FLOWPILOT_TEST_RESULTS_DIR"
else
    results="$(mktemp -d)"
fi
printf 'PostgreSQL TRX: %s\n' "$results"
phase_start() { date +%s; }
phase_log() { printf 'PostgreSQL acceptance phase [%s]: %ds\n' "$1" "$(( $(date +%s) - $2 ))"; }
project="fp-accept-$(python3 -c 'import secrets; print(secrets.token_hex(12))')"
export POSTGRES_DB="${project//-/_}"
export POSTGRES_USER="$POSTGRES_DB"
export POSTGRES_PASSWORD="$(python3 -c 'import secrets; print(secrets.token_hex(24))')"
export POSTGRES_PORT=0
unset COMPOSE_ENV_FILES COMPOSE_PROFILES COMPOSE_COMPATIBILITY
: >"$scratch/empty.env"
compose=(docker --context "$context" compose --env-file "$scratch/empty.env" --project-name "$project" -f "$repo/compose.yaml")
started=false
compose_pid=""
cleanup() {
    local status=$?
    trap - EXIT INT TERM
    if [[ -n "$compose_pid" ]]; then
        wait "$compose_pid" || true
    fi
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
compose_started="$(phase_start)"
# Overlap disposable PostgreSQL startup with solution compilation (the build does not touch the DB).
"${compose[@]}" up --wait --wait-timeout 90 postgres &
compose_pid=$!

if ! "$skip_build"; then
    build_started="$(phase_start)"
    printf '%s\n' 'Building FlowPilot.sln once for PostgreSQL acceptance (in parallel with PostgreSQL startup).'
    dotnet build FlowPilot.sln --no-restore
    phase_log 'build' "$build_started"
fi

wait "$compose_pid" || fail 'disposable PostgreSQL container failed to become healthy'
compose_pid=""
phase_log 'postgres-healthy' "$compose_started"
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

# B4, spectral preview, and ScientificData.Tests each require their own fresh database so
# schema-resetting Host.FunctionalTests fixtures never collide with parallel ScientificData.Tests runs.
second_db="${POSTGRES_DB}_second"
spectral_preview_db="${POSTGRES_DB}_spectral_preview"
scidata_db="${POSTGRES_DB}_scidata"
"${compose[@]}" exec -T postgres sh -ec '
    export PGPASSWORD="$POSTGRES_PASSWORD"
    for database in "$@"; do
        createdb -h 127.0.0.1 -U "$POSTGRES_USER" -T template0 "$database"
    done
' sh "$second_db" "$spectral_preview_db" "$scidata_db" || fail 'could not create dedicated test databases'

printf '%s\n' 'Verifying the disposable PostgreSQL connection and real Server startup before running schema-reset fixtures.'
export FLOWPILOT_TEST_POSTGRES="Host=127.0.0.1;Port=$port;Database=$POSTGRES_DB;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SECOND="Host=127.0.0.1;Port=$port;Database=$second_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW="Host=127.0.0.1;Port=$port;Database=$spectral_preview_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_POSTGRES_ACCEPTANCE=1
scidata_postgres="Host=127.0.0.1;Port=$port;Database=$scidata_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
startup_test="FlowPilot.Tests.Host.ProductionProgramSmokeTests.PersistsWorkflowDraftAcrossProductionProgramRestart"
startup_started="$(phase_start)"
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
    --filter "FullyQualifiedName=$startup_test" --logger trx --results-directory "$results/startup"
python3 scripts/check_postgres_results.py "$results/startup" --startup-only
phase_log 'startup-smoke' "$startup_started"

# Intra-project tests stay serial (-m:1) because Host.FunctionalTests resets schemas and starts
# local host processes against FLOWPILOT_TEST_POSTGRES. ScientificData.Tests uses its own fresh
# database ($scidata_db), unique temp storage roots, and no TCP ports or lock directories, so the
# two projects can run concurrently without targeting unrelated solution projects.
printf '%s\n' 'Running remaining PostgreSQL tests across Host.FunctionalTests and ScientificData.Tests in parallel.'
remaining_started="$(phase_start)"
(
    host_started="$(phase_start)"
    dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
        --filter "RequiresPostgres=true&FullyQualifiedName!=$startup_test" \
        --logger trx --results-directory "$results/remaining/host"
    host_rc=$?
    phase_log 'remaining-host' "$host_started"
    exit "$host_rc"
) &
host_pid=$!
(
    scidata_started="$(phase_start)"
    FLOWPILOT_TEST_POSTGRES="$scidata_postgres" \
        dotnet test tests/ScientificData.Tests/ScientificData.Tests.csproj --no-build --no-restore -m:1 \
        --filter "RequiresPostgres=true" \
        --logger trx --results-directory "$results/remaining/scidata"
    scidata_rc=$?
    phase_log 'remaining-scidata' "$scidata_started"
    exit "$scidata_rc"
) &
scidata_pid=$!
test_status=0
wait "$host_pid" || test_status=1
wait "$scidata_pid" || test_status=1
phase_log 'remaining-total' "$remaining_started"
(( test_status == 0 )) || fail 'one or more PostgreSQL test projects failed'
python3 scripts/check_postgres_results.py "$results"
