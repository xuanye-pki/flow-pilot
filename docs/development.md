# Flow Pilot Development Guide

S1 starts a single Phoenix wavelength Passive Scan. DeviceHost preserves command evidence and spectrum chunks in SQLite Journal/Spool. Server commits managed `.sp` spectra and PostgreSQL metadata. SignalR provides previews, and HTTP resynchronizes the console with persisted state.

## Prerequisites

- .NET SDK 10.0.300 (see [global.json](../global.json)).
- Node.js 24 and pnpm 11.5.0.
- Python 3.10+ for the existing wine-analysis fixture check.
- PostgreSQL for S1 persistence; Docker with Compose can provide a local development instance.
- Linux or Windows for Server/DeviceHost single-instance locking. Checked-in host configuration uses Windows paths and local UDS.
- Windows PowerShell 5.1+ or PowerShell 7 for the development launcher, or VS Code with the C# extension for the debug launch configurations.

## Structure

```text
FlowPilot.sln
src/
  Hosts/
    FlowPilot.Server/           # ASP.NET Core composition root
    FlowPilot.DeviceHost/       # Sole instrument access; SQLite Journal/Spool and local CLI
    FlowPilot.DeviceHost.Protocol/ # Versioned gRPC/Protobuf wire contracts
    FlowPilot.Server.DeviceHostAdapter/ # Server-side device transport adapter
    FlowPilot.Server.Integration/ # Public module contract adapters
  Modules/
    FlowPilot.Modules.Workflow/
    FlowPilot.Modules.Samples/
    FlowPilot.Modules.Methods/
    FlowPilot.Modules.Measurement/
    FlowPilot.Modules.Instruments/
    FlowPilot.Modules.ScientificProcessing/
    FlowPilot.Modules.ScientificData/
    FlowPilot.Modules.Reporting/
  Integrations/                # Phoenix protocol and integration boundaries
tools/                         # Instrument simulator and S0 hardware probe
web/flow-pilot-web/             # React + TypeScript + Vite
tests/
  ArchitectureTests/
  Host.FunctionalTests/
  fixtures/wine-analysis/
scripts/check.sh
compose.yaml
```

Each business module has `Contracts`, `Domain`, `Application` and `Infrastructure` directories. All eight modules retain zero direct project references to each other. S1 uses Measurement, Instruments and ScientificData through public contracts and dedicated adapters. The Chianti replay adds Samples, Workflow and ScientificProcessing. Methods and Reporting remain scaffolds.

## Restore dependencies

From the repository root:

```sh
dotnet restore FlowPilot.sln
pnpm --dir web/flow-pilot-web install --frozen-lockfile
```

## Run S1 locally (Windows, UDS)

Run commands from the repository root. These examples use one local OS account and a persistent development data directory. They are not a cross-user service deployment recipe. Keep the same Journal, storage and lock paths across restarts; do not remove locks or unacknowledged data to bypass recovery gates.

### 1. Start PostgreSQL

Provide `POSTGRES_PASSWORD` through your environment, or copy `.env.example` to an uncommitted `.env` and set it there. Start the development database:

```sh
docker compose up -d postgres
```

The default endpoint is `127.0.0.1:55432`, database/user `flowpilot`. Data persists in a Docker named volume. Server's `ConnectionStrings:FlowPilot` in `appsettings.json` contains these non-secret local defaults. Supply the database password as `PGPASSWORD` in the Server terminal through your environment. A full `ConnectionStrings__FlowPilot` environment variable overrides JSON; remove an obsolete override when using file configuration. Do not paste credentials into committed configuration or logs. Compose's `.env` is not automatically loaded by `dotnet run`.

Server applies embedded, versioned SQL migrations after acquiring its single-instance lock. Without a database connection string, Server can expose liveness but acquisition APIs return `503 Persistence not configured`.

### 2. Configure local development

The two host `appsettings.json` files use `C:\ProgramData\FlowPilot` as the data root. UDS remains supported on Windows; TCP/mTLS is not required for local development.

Machine-specific overrides belong beside each host's base file in `appsettings.Development.json`. These files are ignored by Git; the copies created for this workstation are not distributed by cloning the repository. Configuration loads base JSON, development JSON, environment variables, then command-line overrides. JSON does not expand environment variables. DeviceHost copies development JSON to its build output, but not its publish output; after editing it, run with a build (do not use `--no-build`).

The local Server file can override `ConnectionStrings:FlowPilot`, `FlowPilot:Storage:RootPath`, `FlowPilot:DeviceHost:UdsSocketPath` and instrument registration. The local DeviceHost file can override `JournalPath`, `LocalAdminUdsPath`, the matching Server UDS path and `FlowPilot:Instrument` address/identity. Keep both UDS paths identical and use absolute Windows paths. Do not store passwords in either JSON file.

The DeviceHost development file created on this workstation sets instrument `Port` to `0`: without an explicit simulator override or verified hardware configuration it does not connect to an instrument. On a fresh clone, create that local override before using the launcher without `--simulator`; the base file retains the previous simulator connection defaults.

Prepare the data root with controlled NTFS permissions for the current development account. Do not grant broad write access to the UDS/Journal directories or use a network share. Applications create their child directories; permission failures must be resolved explicitly. This is a single-account development setup, not a Windows Service installation.

### 3. Launch the development processes

Start PostgreSQL separately as above and supply `PGPASSWORD` through the environment. Server exits at startup if it cannot reach the database.

**PowerShell launcher.** From the repository root:

```powershell
# Server, DeviceHost and frontend; use local JSON hardware settings.
.\scripts\start-develop-host.ps1

# Also start the calibrated simulator and point both hosts at it.
.\scripts\start-develop-host.ps1 -Simulator

# Optional simulator port; DeviceHost receives the same port.
.\scripts\start-develop-host.ps1 -Simulator -SimulatorPort 17000
```

The script builds `FlowPilot.sln` once, then runs every process with `--no-build` in the current console, sets both hosts to `Development`, and binds Server to `127.0.0.1:5100` and Vite to `127.0.0.1:5173`. Simulator overrides are passed as `FlowPilot__...` environment variables of the child processes only; your session's variables are restored on exit. It does not start Docker, install dependencies, rewrite JSON, clear Journal/Spool, or open a browser. If execution policy blocks the script, run it with `powershell -ExecutionPolicy Bypass -File scripts\start-develop-host.ps1`.

Press **Ctrl+C once** to stop: every process in the console receives it and shuts down gracefully, and the script force-stops only process trees still running after 15 s. If one process exits on its own, the others keep running and a warning is printed. Do not force-terminate during acquisition; process exit does not prove the physical operation stopped.

**VS Code.** `.vscode/launch.json` provides two compounds in *Run and Debug*:

- `Flow Pilot: Dev` — Server, DeviceHost and Vite.
- `Flow Pilot: Dev + Simulator` — the simulator on port 7000 plus Server/DeviceHost with simulator overrides, and Vite.

Each compound first runs the `build: solution` task and stops all members together. The individual entries (for example `DeviceHost`) do not build, to avoid concurrent builds; run the build task first when launching them alone. VS Code inherits `PGPASSWORD` only if it was set before VS Code started.

Simulator mode overrides both processes' instrument model/serial to `GA` / `SIM-PHOENIX-0001`, and DeviceHost's instrument address to `127.0.0.1` with the selected port. It does not change Server–DeviceHost UDS transport, database, storage, Journal or registered Host identity. Use separate persistent data directories and databases for simulator and physical validation; do not repurpose existing instrument registrations or discard recovery evidence when switching.

For physical hardware, leave the simulator disabled and set DeviceHost's `Host`, `Port`, `ExpectedModel` and `ExpectedSerialNumber` in its local JSON, with Server's `DefaultModel` and `DefaultSerialNumber` matching the actual registered instrument. No hardware address or serial number is guessed by the launcher.

### 4. Manual startup and simulator spectrum selection

For development, start the calibrated Lambda 35 Peak behavior profile in a separate terminal:

```sh
dotnet run --project tools/FlowPilot.InstrumentSimulator.Cli -- \
  --profile lambda35-0.4.5.18 --pre-calibrated
```

The simulator defaults to a flat `0.25 A` spectrum. For a varying curve, select a CSV as the default spectrum:

```sh
dotnet run --project tools/FlowPilot.InstrumentSimulator.Cli -- \
  --profile lambda35-0.4.5.18 --pre-calibrated \
  --spectrum-file "$PWD/tests/fixtures/wine-analysis/samples/chianti-1.csv"
```

This repository fixture is synthetic absorbance data covering 380–780 nm, suitable for the console's default 600→400 nm scan. It is not a real-device reference. `--fixtures-dir` only registers named spectra; it does not select the default spectrum. The Web sample label does not select an instrument spectrum. Use a new acquisition after changing the simulator source; existing spectra remain historical facts.

For physical validation, omit the simulator and use the hardware configuration described in [step 3](#3-launch-the-development-processes). The S0 verified hardware is Lambda 35 Peak, protocol model `GA`, firmware `0.4.5.18`, instrument TCP port `7000`. Close other instrument clients, including UV-Touch and S0Probe, before DeviceHost takes control. Confirm calibration and safe instrument conditions before scanning. Simulator results do not establish real-device guarantees.

### Chianti single-sample replay

Use a separate PostgreSQL database and dedicated storage, Journal and socket paths.
The replay uses the fixed Chianti 1 `absorbance_reconstructed` fixture and registers
the instrument as `SIM-CHIANTI-0001`. On Windows development setups without a
verified durability probe, enable the development storage override described
under [transport and platform boundaries](#transport-and-platform-boundaries).

```powershell
.\scripts\start-develop-host.ps1 -ChiantiReplay
```

Once the independent acquisition console reports an open gate, open **Chianti
single-sample analysis**. Review and publish the four-step definition, add or
select a sample, then start the analysis. Confirm sample preparation with an
operator name. After the scan and calculation settle, open the entry in **Result
history** and download its original `.sp`. With the recorded 2 mm path length,
sum the saved absorbance at 420, 520 and 620 nm and multiply by 5. The registered
value, recomputation and their difference must meet the absolute tolerance of
`1e-5` against the expected value of `7.7` and each other.

The Server enables these API routes only in Development with PostgreSQL and the
dedicated replay simulator configured. For a manual simulator launch, pass
`--chianti-replay` to the simulator CLI. Give DeviceHost and Server the same
`SIM-CHIANTI-0001` expected serial number and set
`FlowPilot__ChiantiReplay__Enabled=true` on Server.

Set `FLOWPILOT_TEST_POSTGRES` to a disposable database before running the focused
HTTP regression with the real DeviceHost and simulator:

```powershell
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore --filter FullyQualifiedName~ChiantiReplayPublishesRunsAndRegistersOneResultFromTheDownloadedSpectrum --logger 'console;verbosity=detailed'
```

See the [Chianti replay acceptance record](verification/chianti-replay-acceptance.md).

For manual startup from PowerShell, set the development environment in each host terminal and supply the Server database credentials through the environment:

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project src\Hosts\FlowPilot.Server --launch-profile http
```

In another PowerShell terminal, use the same environment settings and start DeviceHost. For the simulator, explicitly override the disabled local instrument port:

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project src\Hosts\FlowPilot.DeviceHost -- --FlowPilot:Instrument:Port=7000
```

### 5. Open the console

Start Vite in another terminal:

```powershell
pnpm --dir web\flow-pilot-web dev
```

Open <http://127.0.0.1:5173>. Vite proxies `/api`, `/health` and `/hubs` (including WebSockets) to Server on port 5100. Both HTTP development servers bind to loopback. `/health/live` reports Server liveness. In the console, check Server, SignalR, DeviceHost and hardware identity, then wait for `CanAcceptNewWork: Open (Ready)`.

Recovery first verifies the registered instrument identity, exclusive control, Idle state, invalidated old permits, absence of unsettled physical commands, and reliable handoff of recovery data. A Server/DeviceHost restart, Host generation change, gRPC reconnect or Spool backlog alone does not require an operator confirmation. After automatic verification, new independent scans can be accepted without creating a technical confirmation record. `PreSecurityTechnicalConfirmation` remains required for original operations or field problems that need operator action, including unconfirmed `Unknown` operations, local CLI interventions and storage faults. Historical `Unknown` results remain unchanged; automatic continuation and rescanning remain prohibited. Target-machine recovery acceptance is still separate from automated verification.

### Linux development

The Windows launcher is not a Linux/WSL launcher. On Linux, set matching absolute Linux paths in both local development JSON files (Server UDS/storage and DeviceHost UDS/Journal/admin), set `FlowPilot:Runtime:LockDirectory` to a controlled local directory for each process, and set the development environment explicitly. Create the UDS/Journal directories with owner-only permissions before startup. Use the manual `dotnet run` / `pnpm dev` commands with Linux path separators. Keep existing Journal/Spool and storage paths when recovering an earlier run; changing configuration is not a data migration.

### Transport and platform boundaries

UDS endpoints must be in controlled directories with suitable OS permissions. Keep socket paths short enough for the platform. Production single-instance locks must use a common machine-wide controlled directory across service accounts and installations (`FlowPilot__Runtime__LockDirectory`); do not configure separate lock directories to run competing instances.

To use TCP instead, set `FlowPilot__DeviceHost__Transport=tcp` on both processes and configure `TcpHost`/`TcpPort`. Server requires `ServerCertificatePath` and `ClientCaCertificatePath`; DeviceHost requires `ClientCertificatePath` and `ServerCaCertificatePath` (and an appropriate `ExpectedServerTargetHost`). Register the allowed client certificate identity on Server via `AllowedClientCertThumbprint` or `AllowedClientCertSubject`. Certificate passwords use the named environment variables configured by `ServerCertificatePasswordEnvVar` / `ClientCertificatePasswordEnvVar`. mTLS is mandatory; invalid configuration fails without silently falling back to UDS.

Windows uses a machine-wide `Global\` mutex and controlled NTFS directories. Per the ADR-0005 2026-12-01 revision, Server enables formal `.sp` publication on Windows once the storage root (`FlowPilot:Storage:RootPath`) is writable: chunks are staged in local `chunks.bin` files and published with a write-through no-replace rename. Directory-metadata durability is not flushed or power-loss verified, so a power cut can still lose a just-created staging file or a just-published `.sp` directory entry; this is an accepted first-release risk, not target-machine durability evidence. If the storage root is not writable, Server reports `BlockedStoragePublication` and rejects new scans; fix the directory permissions rather than relying on overrides. `FlowPilot:Storage:AllowDevelopmentUnverifiedWindowsPublication=true` remains a Development-only switch that is refused in other environments. Windows services, cross-session permissions and NTFS durability still require the target-machine evidence in #25.

### Local query and stop

The CLI talks only to the already running DeviceHost through its local UDS endpoint, including when Server is unavailable:

```powershell
dotnet run --project src\Hosts\FlowPilot.DeviceHost -- cli query `
  --socket "C:\ProgramData\FlowPilot\run\admin.sock"
```

To stop a known current operation, replace `<operation-id>` with the original identity returned by query:

```powershell
dotnet run --project src\Hosts\FlowPilot.DeviceHost -- cli stop `
  --socket "C:\ProgramData\FlowPilot\run\admin.sock" `
  --target-operation-id '<operation-id>' --reason 'Operator requested stop'
```

The CLI cannot start scans, clear Unknown, access SQLite directly or open a second instrument connection. A stop request alone does not prove physical termination.

## Verify

Run individual checks from the repository root after [restoring dependencies](#restore-dependencies).

| Scope | Command |
| --- | --- |
| Build all .NET projects | `dotnet build FlowPilot.sln --no-restore` |
| Module boundaries | `dotnet test tests/ArchitectureTests/ArchitectureTests.csproj --no-restore` |
| Server host behavior | `dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore` |
| All .NET tests after building the current source | `dotnet test FlowPilot.sln --no-build --no-restore` |
| Frontend types | `pnpm --dir web/flow-pilot-web check` |
| Frontend types and production build | `pnpm --dir web/flow-pilot-web build` |
| Synthetic wine-analysis fixtures | `python3 tests/fixtures/wine-analysis/verify.py` |

For the combined check, set `FLOWPILOT_TEST_POSTGRES` in your environment to point to a dedicated disposable test database, then run:

```sh
bash scripts/check.sh
```

The script builds .NET, runs .NET tests, type-checks/builds the web client, runs Vitest, and checks synthetic wine-analysis fixtures. S1 PostgreSQL-dependent tests require `FLOWPILOT_TEST_POSTGRES`; a run without it does not establish database or end-to-end coverage. Automated tests cover simulator acquisition, protocol/storage behavior, recovery and module boundaries; they do not prove physical-device behavior, target-storage durability or production readiness.

For physical-device and target-platform acceptance, follow the separate [S1 manual acceptance guide](verification/s1-manual-acceptance.md).

## Implementation entry points

- [Documentation index](README.md)
- [First-release baseline](architecture/00-first-release-baseline.md)
- [System and module architecture](architecture/01-system-and-modules.md)
- [S0-S6 slices and verification gates](architecture/04-verification-and-release.md)
- [Existing integration references](../src/Integrations/README.md)
- [S0 physical Lambda 35 Peak evidence](adr/0004-s0-real-hardware-verification-lambda35-peak.md)
- [S1 boundaries, persistence and `.sp` storage](adr/0005-s1-module-boundaries-persistence-and-sp-storage.md)
