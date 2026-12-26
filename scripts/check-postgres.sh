#!/usr/bin/env bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"

fail() { printf 'PostgreSQL acceptance: %s\n' "$*" >&2; exit 1; }

skip_build=false
lane="all"
while (( $# > 0 )); do
    case "$1" in
        --no-build) skip_build=true ;;
        --lane)
            shift
            (( $# > 0 )) || fail '--lane requires one of: all, exclusive, parallel'
            lane="$1"
            ;;
        --lane=*) lane="${1#--lane=}" ;;
        *) fail "unknown argument: $1" ;;
    esac
    shift
done
case "$lane" in
    all | exclusive | parallel) ;;
    *) fail "invalid --lane value: $lane (expected all, exclusive, or parallel)" ;;
esac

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

# B4, spectral preview, WorkflowManagedSpectra, Isolated Host tests, and ScientificData.Tests each
# require their own fresh database so schema-resetting fixtures never collide in parallel runs.
second_db="${POSTGRES_DB}_second"
spectral_preview_db="${POSTGRES_DB}_spectral_preview"
scidata_db="${POSTGRES_DB}_scidata"
isolated_db="${POSTGRES_DB}_isolated"
wfrun_a_db="${POSTGRES_DB}_wfrun_a"
wfrun_b_db="${POSTGRES_DB}_wfrun_b"
dbs_to_create=()
if [[ "$lane" == "all" || "$lane" == "exclusive" ]]; then
    dbs_to_create+=("$second_db" "$spectral_preview_db")
fi
if [[ "$lane" == "all" || "$lane" == "parallel" ]]; then
    dbs_to_create+=("$scidata_db" "$isolated_db" "$wfrun_a_db" "$wfrun_b_db")
fi
"${compose[@]}" exec -T postgres sh -ec '
    export PGPASSWORD="$POSTGRES_PASSWORD"
    for database in "$@"; do
        createdb -h 127.0.0.1 -U "$POSTGRES_USER" -T template0 "$database"
    done
' sh "${dbs_to_create[@]}" || fail 'could not create dedicated test databases'

export FLOWPILOT_TEST_POSTGRES="Host=127.0.0.1;Port=$port;Database=$POSTGRES_DB;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SECOND="Host=127.0.0.1;Port=$port;Database=$second_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW="Host=127.0.0.1;Port=$port;Database=$spectral_preview_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
export FLOWPILOT_POSTGRES_ACCEPTANCE=1
scidata_postgres="Host=127.0.0.1;Port=$port;Database=$scidata_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
isolated_postgres="Host=127.0.0.1;Port=$port;Database=$isolated_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
wfrun_a_postgres="Host=127.0.0.1;Port=$port;Database=$wfrun_a_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
wfrun_b_postgres="Host=127.0.0.1;Port=$port;Database=$wfrun_b_db;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD;Timeout=5"
startup_test="FlowPilot.Tests.Host.ProductionProgramSmokeTests.PersistsWorkflowDraftAcrossProductionProgramRestart"

if [[ "$lane" == "all" || "$lane" == "exclusive" ]]; then
    printf '%s\n' 'Verifying the disposable PostgreSQL connection and real Server startup before running schema-reset fixtures.'
    startup_started="$(phase_start)"
    dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
        --filter "FullyQualifiedName=$startup_test" --logger trx --results-directory "$results/startup"
    python3 scripts/check_postgres_results.py "$results/startup" --startup-only
    phase_log 'startup-smoke' "$startup_started"

    # Exclusive runs alone with -m:1 + [Collection("Postgres")] because it resets fixed schemas,
    # launches real child Server/DeviceHost processes, and runs tight-timeout instrument tests.
    printf '%s\n' 'Running Exclusive PostgreSQL tests serially without parallel CPU contention.'
    excl_started="$(phase_start)"
    dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
        --filter "RequiresPostgres=true&PostgresIsolation=Exclusive&FullyQualifiedName!=$startup_test" \
        --logger trx --results-directory "$results/remaining/exclusive"
    phase_log 'remaining-exclusive' "$excl_started"
fi

if [[ "$lane" == "all" || "$lane" == "parallel" ]]; then
    # WorkflowManagedSpectraA/B keep [Collection("Postgres")] on separate databases (fixed scientific_data schema, no ports/simulators).
    # Isolated runs class-level parallel collections (tests/Host.FunctionalTests/xunit.runner.json, default maxParallelThreads:
    # 2 timed out at 171s on 1 runner; 4 sharded took 160s/165s; default sharded took 161s/155s and won) on $isolated_db.
    # ScientificData.Tests runs on $scidata_db.
    printf '%s\n' 'Running parallel PostgreSQL test groups: wfrun_a, wfrun_b, isolated, scidata.'
    remaining_started="$(phase_start)"
    run_wfrun() {
        local shard="$1" connection="$2" started rc=0
        started="$(phase_start)"
        FLOWPILOT_TEST_POSTGRES="$connection" \
            dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
            --filter "RequiresPostgres=true&PostgresIsolation=WorkflowManagedSpectra${shard^^}" \
            --logger trx --results-directory "$results/remaining/wfrun_$shard" || rc=$?
        phase_log "remaining-wfrun_$shard" "$started"
        return "$rc"
    }
    run_wfrun a "$wfrun_a_postgres" &
    wfrun_a_pid=$!
    run_wfrun b "$wfrun_b_postgres" &
    wfrun_b_pid=$!
    (
        s="$(phase_start)"
        FLOWPILOT_TEST_POSTGRES="$isolated_postgres" \
            dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore -m:1 \
            --filter "RequiresPostgres=true&PostgresIsolation=Isolated" \
            --logger trx --results-directory "$results/remaining/isolated"
        rc=$?
        phase_log 'remaining-isolated' "$s"
        exit "$rc"
    ) &
    iso_pid=$!
    (
        s="$(phase_start)"
        FLOWPILOT_TEST_POSTGRES="$scidata_postgres" \
            dotnet test tests/ScientificData.Tests/ScientificData.Tests.csproj --no-build --no-restore -m:1 \
            --filter "RequiresPostgres=true" \
            --logger trx --results-directory "$results/remaining/scidata"
        rc=$?
        phase_log 'remaining-scidata' "$s"
        exit "$rc"
    ) &
    scidata_pid=$!
    test_status=0
    wait "$wfrun_a_pid" || test_status=1
    wait "$wfrun_b_pid" || test_status=1
    wait "$iso_pid" || test_status=1
    wait "$scidata_pid" || test_status=1
    phase_log 'remaining-parallel-total' "$remaining_started"
    (( test_status == 0 )) || fail 'one or more parallel PostgreSQL test groups failed'
fi

python3 scripts/check_postgres_results.py "$results" --lane "$lane" --require-groups
