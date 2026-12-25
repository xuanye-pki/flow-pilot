#!/usr/bin/env bash
set -euo pipefail

usage() {
    cat <<'EOF'
Usage: scripts/start-develop-host.sh [options]

Starts the Flow Pilot development stack on Linux/POSIX systems.
Builds FlowPilot.sln once, then runs the .NET processes with --no-build so
parallel runs do not contend for shared build outputs. Press Ctrl+C to stop
all processes gracefully; leftovers are force-stopped after 15 s.
Supply PGPASSWORD through the environment and start PostgreSQL separately.

Options:
  --simulator               Also start the calibrated Lambda 35 simulator and
                            enable DeviceHost simulator sample-name forwarding.
  --simulator-port <port>   TCP port (1-65535, default 7000) shared by the
                            simulator. Requires --simulator.
  --frontend-port <port>    Loopback TCP port (1-65535, default 5273) used by
                            Vite and passed to Wails via FRONTEND_DEVSERVER_URL.
  --desktop                 Also start the Wails desktop host after Vite is
                            ready. Requires Go and desktop platform libraries.
  -h, --help                Show this help message and exit.

Examples:
  ./scripts/start-develop-host.sh --simulator
  ./scripts/start-develop-host.sh --simulator --simulator-port 17000
  ./scripts/start-develop-host.sh --desktop --simulator
EOF
}

fail() {
    printf 'Error: %s\n' "$*" >&2
    exit 1
}

warn() {
    printf 'Warning: %s\n' "$*" >&2
}

info() {
    printf '%s\n' "$*"
}

simulator=false
simulator_port=7000
simulator_port_set=false
frontend_port=5273
frontend_port_set=false
desktop=false

while (($# > 0)); do
    case "$1" in
        --simulator)
            simulator=true
            shift
            ;;
        --simulator-port)
            (($# >= 2)) || fail '--simulator-port requires a port value.'
            simulator_port="$2"
            simulator_port_set=true
            shift 2
            ;;
        --simulator-port=*)
            simulator_port="${1#*=}"
            simulator_port_set=true
            shift
            ;;
        --frontend-port)
            (($# >= 2)) || fail '--frontend-port requires a port value.'
            frontend_port="$2"
            frontend_port_set=true
            shift 2
            ;;
        --frontend-port=*)
            frontend_port="${1#*=}"
            frontend_port_set=true
            shift
            ;;
        --desktop)
            desktop=true
            shift
            ;;
        -h | --help)
            usage
            exit 0
            ;;
        *)
            fail "Unknown argument: $1 (use --help for usage)."
            ;;
    esac
done

if [[ "$simulator_port_set" == true && "$simulator" != true ]]; then
    fail '--simulator-port requires --simulator.'
fi

if [[ ! "$simulator_port" =~ ^[0-9]+$ ]] || ((simulator_port < 1 || simulator_port > 65535)); then
    fail "Invalid --simulator-port value '$simulator_port': expected integer 1-65535."
fi

if [[ ! "$frontend_port" =~ ^[0-9]+$ ]] || ((frontend_port < 1 || frontend_port > 65535)); then
    fail "Invalid --frontend-port value '$frontend_port': expected integer 1-65535."
fi

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$script_dir/.." && pwd)"
frontend_root="$root/web/flow-pilot-web"
frontend_url="http://127.0.0.1:${frontend_port}/"
desktop_root="$frontend_root/desktop"

command -v dotnet >/dev/null 2>&1 || fail 'dotnet is required but was not found on PATH.'

if command -v pnpm >/dev/null 2>&1; then
    frontend_cmd=(pnpm)
elif command -v corepack >/dev/null 2>&1; then
    frontend_cmd=(corepack pnpm)
else
    fail 'pnpm or corepack is required but neither was found on PATH.'
fi

if [[ ! -d "$frontend_root/node_modules" ]]; then
    fail "Frontend dependencies are missing. From web/flow-pilot-web, run: ${frontend_cmd[*]} install --frozen-lockfile"
fi

if [[ "$desktop" == true ]]; then
    command -v go >/dev/null 2>&1 || fail 'go is required for --desktop but was not found on PATH.'
    command -v curl >/dev/null 2>&1 || fail 'curl is required for --desktop readiness checks but was not found on PATH.'
    if [[ ! -f "$desktop_root/go.mod" ]]; then
        fail 'The Wails desktop project is missing from web/flow-pilot-web/desktop.'
    fi
fi

use_setsid=false
if command -v setsid >/dev/null 2>&1; then
    use_setsid=true
fi

# Environment variables override appsettings*.json for this script and its child processes.
export DOTNET_ENVIRONMENT=Development
export ASPNETCORE_ENVIRONMENT=Development
if [[ "$frontend_port_set" == true || -z "${FRONTEND_DEVSERVER_URL:-}" ]]; then
    export FRONTEND_DEVSERVER_URL="http://127.0.0.1:${frontend_port}"
fi

names=()
pids=()
reported=()
stopping=false
shutting_down=false
stop_exit_code=0

signal_entry() {
    local sig="$1"
    local pid="$2"
    if [[ "$use_setsid" == true ]]; then
        kill "-$sig" -- "-$pid" 2>/dev/null || kill "-$sig" "$pid" 2>/dev/null || true
    else
        kill "-$sig" "$pid" 2>/dev/null || true
    fi
}

is_alive() {
    local pid="$1"
    kill -0 "$pid" 2>/dev/null || return 1
    if [[ -r "/proc/$pid/stat" ]]; then
        local stat
        IFS= read -r stat <"/proc/$pid/stat" || return 1
        # Field 3 (after the last ') ') is the process state; 'Z' means exited/zombie awaiting wait.
        stat="${stat##*) }"
        [[ "${stat%% *}" != Z* ]]
    fi
}

start_process() {
    local name="$1"
    local workdir="$2"
    shift 2
    local pid

    if [[ "$use_setsid" == true ]]; then
        (
            cd "$workdir"
            exec setsid "$@"
        ) &
    else
        (
            cd "$workdir"
            exec "$@"
        ) &
    fi
    pid=$!
    names+=("$name")
    pids+=("$pid")
    reported+=(false)
    info "[$name] started (PID $pid)"
}

shutdown_processes() {
    if [[ "$shutting_down" == true ]]; then
        return
    fi
    shutting_down=true
    trap '' INT TERM

    local count=${#pids[@]}
    if ((count == 0)); then
        return
    fi

    local i any_alive
    any_alive=false
    for ((i = 0; i < count; i++)); do
        if [[ "${reported[$i]}" == false ]] && is_alive "${pids[$i]}"; then
            any_alive=true
            signal_entry TERM "${pids[$i]}"
        fi
    done

    if [[ "$any_alive" == true ]]; then
        local deadline=$((SECONDS + 15))
        while ((SECONDS < deadline)); do
            local remaining=false
            for ((i = 0; i < count; i++)); do
                if [[ "${reported[$i]}" == false ]]; then
                    if is_alive "${pids[$i]}"; then
                        remaining=true
                    else
                        reported[$i]=true
                        wait "${pids[$i]}" 2>/dev/null || true
                    fi
                fi
            done
            if [[ "$remaining" == false ]]; then
                break
            fi
            sleep 0.25
        done
    fi

    for ((i = 0; i < count; i++)); do
        if [[ "${reported[$i]}" == false ]]; then
            if is_alive "${pids[$i]}"; then
                signal_entry KILL "${pids[$i]}"
                warn "[${names[$i]}] did not stop within 15 s and was force-stopped."
            fi
            reported[$i]=true
            wait "${pids[$i]}" 2>/dev/null || true
        fi
    done
}

on_int() {
    stopping=true
    stop_exit_code=130
}

on_term() {
    stopping=true
    stop_exit_code=143
}

trap on_int INT
trap on_term TERM
trap shutdown_processes EXIT

if ! (
    cd "$root"
    dotnet build FlowPilot.sln --nologo -v q
); then
    if [[ "$stopping" == true ]]; then
        exit "$stop_exit_code"
    fi
    fail 'dotnet build failed.'
fi

if [[ "$simulator" == true ]]; then
    start_process 'Simulator' "$root" \
        dotnet run --no-build --no-launch-profile --project tools/FlowPilot.InstrumentSimulator.Cli \
        -- --bind 127.0.0.1 --port "$simulator_port" --profile lambda35-0.4.5.18 --pre-calibrated \
        --sample-spectra-dir tests/fixtures/simulator/samples
fi

start_process 'Server' "$root" \
    dotnet run --no-build --no-launch-profile --project src/Hosts/FlowPilot.Server \
    -- --urls=http://127.0.0.1:5100

start_process 'DeviceHost' "$root" \
    dotnet run --no-build --no-launch-profile --project src/Hosts/FlowPilot.DeviceHost

start_process 'Frontend' "$frontend_root" \
    "${frontend_cmd[@]}" dev --host 127.0.0.1 --port "$frontend_port" --strictPort
frontend_index=$((${#pids[@]} - 1))
frontend_pid="${pids[$frontend_index]}"

if [[ "$desktop" == true ]]; then
    info '[Desktop] Waiting for Vite before opening the desktop window.'
    deadline=$((SECONDS + 30))
    ready=false
    while [[ "$stopping" != true ]] && is_alive "$frontend_pid" && ((SECONDS < deadline)); do
        http_code="$(curl -sS --max-time 2 -o /dev/null -w '%{http_code}' "$frontend_url" 2>/dev/null || true)"
        if [[ "$http_code" == "200" ]]; then
            ready=true
            break
        fi
        sleep 0.25 &
        wait $! 2>/dev/null || true
    done

    if [[ "$stopping" != true && "$ready" == true ]] && is_alive "$frontend_pid"; then
        start_process 'Desktop' "$desktop_root" go run -mod=readonly .
    elif [[ "$stopping" != true ]]; then
        warn '[Desktop] Not started: Vite did not become ready or its process exited.'
    fi
fi

info "Browser: $frontend_url once ready. Press Ctrl+C to stop."

while [[ "$stopping" != true ]]; do
    any_alive=false
    for ((i = 0; i < ${#pids[@]}; i++)); do
        if [[ "${reported[$i]}" == true ]]; then
            continue
        fi
        if is_alive "${pids[$i]}"; then
            any_alive=true
        else
            rc=0
            wait "${pids[$i]}" 2>/dev/null || rc=$?
            reported[$i]=true
            warn "[${names[$i]}] exited (code $rc). Others keep running; press Ctrl+C to stop all."
        fi
    done

    if [[ "$any_alive" == false ]]; then
        break
    fi

    sleep 0.5 &
    wait $! 2>/dev/null || true
done

if [[ "$stopping" == true && "$stop_exit_code" -ne 0 ]]; then
    exit "$stop_exit_code"
fi
