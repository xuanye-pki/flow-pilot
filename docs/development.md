# Flow Pilot Development Guide

S1 starts a single Phoenix wavelength Passive Scan. DeviceHost preserves command evidence and spectrum chunks in SQLite Journal/Spool. Server commits managed `.sp` spectra and PostgreSQL metadata. SignalR provides previews, and HTTP resynchronizes the console with persisted state.

## Prerequisites

- .NET SDK 10.0.300 (see [global.json](../global.json)).
- Node.js 24 and pnpm 11.5.0.
- Python 3.10+ for the PostgreSQL acceptance scripts.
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

Each business module has `Contracts`, `Domain`, `Application` and `Infrastructure` directories. All eight modules retain zero direct project references to each other. S1 uses Measurement, Instruments and ScientificData through public contracts and dedicated adapters. Samples, Methods, Workflow, ScientificProcessing and Reporting remain scaffolds.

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

Use a fresh PostgreSQL 17 database for the [Server baseline](adr/0007-server-database-baseline.md).
The Server refuses legacy migration history and untracked nonempty databases before installing the baseline.
There is no in-place upgrade. Reconcile outstanding instrument operations and scientific file handoffs
in the original environment before switching. Keep DeviceHost Journal, Spool and managed spectra intact.

| Script | Schema and responsibility |
| --- | --- |
| 0001_server.sql | instruments, measurement and scientific_data including sessions, acquisition evidence and durable storage |
| 0002_methods.sql | methods, optional drafts, immutable revisions, folders, personal favorites and command receipts |
| 0003_workflow.sql | workflow definitions, revisions, runs and waits |
| 0004_samples.sql | samples and confirmed inputs referencing workflow runs and waits |
| 0005_processing.sql | scientific_processing executions and recovery index |

Server applies embedded, versioned SQL migrations after acquiring its single-instance lock. Without a database connection string, Server can expose liveness but acquisition APIs return `503 Persistence not configured`.

### 2. Configure local development

The two host `appsettings.json` files use `C:\ProgramData\FlowPilot` as the data root. UDS remains supported on Windows; TCP/mTLS is not required for local development.

Machine-specific overrides belong beside each host's base file in `appsettings.Development.json`. These files are ignored by Git; the copies created for this workstation are not distributed by cloning the repository. Configuration loads base JSON, development JSON, environment variables, then command-line overrides. JSON does not expand environment variables. DeviceHost copies development JSON to its build output, but not its publish output; after editing it, run with a build (do not use `--no-build`).

The local Server file can override `ConnectionStrings:FlowPilot`, `FlowPilot:Storage:RootPath` and `FlowPilot:DeviceHost:UdsSocketPath`. The local DeviceHost file can override `JournalPath`, `LocalAdminUdsPath` and the matching Server UDS path. Keep both UDS paths identical and use absolute Windows paths. Supply passwords through environment variables.

Select **Lambda 35 Peak** and enter its TCP address in the workbench's **仪器管理** workspace. Check **模拟器** when the endpoint is a simulator. Disconnect the current instrument before using **测试连接** to read the serial number. A new registration saved without a test remains unverified until its identity is read. On upgrade, use **补充登记** to retain the existing instrument ID and historical acquisitions. The default instrument is a saved preference. Use the same Server and DeviceHost release for the v1.3 control protocol.

Prepare the data root with controlled NTFS permissions for the current development account. Do not grant broad write access to the UDS/Journal directories or use a network share. Applications create their child directories; permission failures must be resolved explicitly. This is a single-account development setup, not a Windows Service installation.

### 3. Launch the development processes

Start PostgreSQL separately as above and supply `PGPASSWORD` through the environment. Server exits at startup if it cannot reach the database.

**PowerShell launcher.** From the repository root:

```powershell
# Start Server, DeviceHost and the frontend.
.\scripts\start-develop-host.ps1

# Also start the calibrated simulator.
.\scripts\start-develop-host.ps1 -Simulator

# Set a custom port to enter in the simulator's instrument registration.
.\scripts\start-develop-host.ps1 -Simulator -SimulatorPort 17000

# Also open the Windows desktop window after Vite is ready.
.\scripts\start-develop-host.ps1 -Desktop

# Desktop window with simulator.
.\scripts\start-develop-host.ps1 -Desktop -Simulator
```

The script builds `FlowPilot.sln` once, then runs the .NET processes with `--no-build` in the current console, sets both hosts to `Development`, and binds Server to `127.0.0.1:5100` and Vite to `127.0.0.1:5273` (override with `-FrontendPort` / `--frontend-port`, or `FLOWPILOT_FRONTEND_PORT` when running `pnpm dev` directly). Use a running PostgreSQL instance and installed frontend dependencies. If execution policy blocks the script, run it with `powershell -ExecutionPolicy Bypass -File scripts\start-develop-host.ps1`.

Until EXT-01 supplies object-level authorization, the formal calculation HTTP routes (submit, query and download, including the Chianti result projection) only accept loopback requests in `Development`. Do not expose these listeners through a reverse proxy, tunnel, or port forward. This is a development boundary, not operator authentication or authorization to deploy the formal calculation API in production.

`-Desktop` requires Go and WebView2 Runtime. It starts Wails only after the same Vite server responds; it does not start a second frontend. If Vite exits or takes more than 30 seconds to become ready, the launcher warns and does not open Wails. Closing the desktop window does not stop the other processes. If the stack is already running, start only the desktop window using `corepack pnpm desktop:dev` from `web/flow-pilot-web`.

Press **Ctrl+C once** to stop: every process in the console receives it and shuts down gracefully, and the script force-stops only process trees still running after 15 s. If one process exits on its own, the others keep running and a warning is printed. Do not force-terminate during acquisition; process exit does not prove the physical operation stopped.

When starting with `-Simulator` / `--simulator`, register model `GA`, serial `SIM-PHOENIX-0001`, host `127.0.0.1`, and the simulator's TCP port (default `7000`). Select that registration and click **连接仪器**. On an idle restart, the last successful selection is preselected for you to connect. Use separate persistent data directories and databases for simulator and physical validation.

For physical hardware, leave the simulator disabled and register the verified model, serial number, address and port in **仪器管理**. Use **断开仪器** before editing the current endpoint or disabling the registration. A switch waits for the original physical operation and spectrum handoff to settle.

### 4. Manual startup and simulator spectrum selection

On Windows, start only the calibrated Lambda 35 Peak simulator from the repository root:

```powershell
.\scripts\start-simulator.ps1
.\scripts\start-simulator.ps1 -Port 17000
```

The simulator listens on `127.0.0.1:7000` by default. It runs in the current terminal; press Ctrl+C to stop it. This script does not start Server, DeviceHost, Vite, Wails, or PostgreSQL. If using it alongside the development stack, omit `-Simulator` from the stack launch to avoid starting a second simulator.

To invoke the simulator CLI directly:

```sh
dotnet run --project tools/FlowPilot.InstrumentSimulator.Cli -- \
  --profile lambda35-0.4.5.18 --pre-calibrated
```

The simulator defaults to a flat `0.25 A` spectrum. For a varying curve, select a CSV as the default spectrum:

```sh
dotnet run --project tools/FlowPilot.InstrumentSimulator.Cli -- \
  --profile lambda35-0.4.5.18 --pre-calibrated \
  --spectrum-file "$PWD/tests/fixtures/wine-analysis/samples/pinot-nero.csv"
```

This repository fixture is synthetic absorbance data covering 380–780 nm, suitable for the console's default 600→400 nm scan. It is not a real-device reference. Unless DeviceHost forwards sample names (see [Sample spectra directory](#sample-spectra-directory)), the Web sample label does not select an instrument spectrum. Use a new acquisition after changing the simulator source; existing spectra remain historical facts.

#### Sample spectra directory

To serve different spectra per sample, pass a sample spectra directory at startup:

```sh
dotnet run --project tools/FlowPilot.InstrumentSimulator.Cli -- \
  --profile lambda35-0.4.5.18 --pre-calibrated \
  --sample-spectra-dir "$PWD/tests/fixtures/simulator/samples"
```

On Windows, `.\scripts\start-simulator.ps1` and `.\scripts\start-develop-host.ps1 -Simulator` load `tests\fixtures\simulator\samples` by default. With `start-simulator.ps1`, use `-SampleSpectraDir <dir>` to select another directory, or `-SampleSpectraDir ''` to disable sample spectra. `--fixtures-dir` is an alias for the CLI option.

- The simulator reads top-level `.csv` files (first column wavelength in nm, second column absorbance) and Flow Pilot `.sp` files (`Spectrum` DSet; X in nm or cm⁻¹, Y in A or %T). It ignores other files. Add formats by implementing `ISampleSpectrumFileReader`.
- The sample name is the file name without its extension, matched case-insensitively. Names must be unique across formats: `wine.csv` and `wine.sp` together stop startup with an error. A missing directory or an unreadable file also stops startup.
- Select a sample with the simulator-only command `0xFE/0x01` (`SimulatorCommandIds.SetScanSampleName`) before starting a scan. The payload is the UTF-8 sample name, at most 255 bytes; an empty payload clears the selection. The command requires login and is rejected with `SystemBusy` during a scan, so the selection binds at the next scan start. The response data byte is `1` when a matching file exists and `0` otherwise. A name without a matching file is not an error and is not kept: the scan uses the normal sample resolution (cell changer, autosampler or registered sample, then the default spectrum). A matched selection applies only to the next wavelength or time scan started on the same connection; `ReadPoint`, later scans and other connections are unaffected. Disconnecting or rebooting the simulator also clears it. Real instruments do not implement command group `0xFE`.
- To select samples from the Web measurement form, mark the registered instrument as a simulator (`deviceSource: "simulator"`). DeviceHost receives `is_simulator` with the selected instrument target and sends `0xFE/0x01` before each scan with the sample label, or an empty name when the acquisition has none. Physical or legacy instruments without `deviceSource: "simulator"` never receive command group `0xFE`. If this command times out or the connection drops, DeviceHost marks the operation `NotExecuted` before any scan command is sent; a timeout also enters the polling-timeout hold, which requires a session rebuild. A non-`Success` response only means no sample spectrum is selected, and the scan continues. The label is not part of the scan's semantic digest.
- Within the file's wavelength range, the simulator interpolates the file values. Outside that range, it continues the linear trend of the nearest 10 edge points and adds pseudo-random variation derived from `--seed`, the sample name and the wavelength. The same wavelength therefore yields the same value on every scan, and the variation does not consume the `--jitter` random sequence. The result stays within the file's value range widened by its span; extrapolated %T is also limited to 0 through the larger of 100 % and the file's maximum. These extrapolated points are synthetic.

For physical validation, omit the simulator and use the hardware configuration described in [step 3](#3-launch-the-development-processes). The S0 verified hardware is Lambda 35 Peak, protocol model `GA`, firmware `0.4.5.18`, instrument TCP port `7000`. Close other instrument clients, including UV-Touch and S0Probe, before DeviceHost takes control. Confirm calibration and safe instrument conditions before scanning. Simulator results do not establish real-device guarantees.

For manual startup from PowerShell, set the development environment in each host terminal and supply the Server database credentials through the environment:

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project src\Hosts\FlowPilot.Server --launch-profile http
```

In another PowerShell terminal, use the same environment settings and start DeviceHost:

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project src\Hosts\FlowPilot.DeviceHost
```

For the Chianti V1 workflow acceptance run, use `--spectrum-file "$PWD/tests/fixtures/wine-analysis/samples/chianti-1.csv"` with the calibrated simulator. Its first two columns supply wavelength and reconstructed absorbance. Set `FlowPilot__Workflows__Chianti__SimulatorSerialNumber` in the Server environment to the exact serial number registered for that simulator. The workflow records the simulation source with the selected instrument at scan admission.

### 5. Open the workbench

Start Vite in another terminal:

```powershell
pnpm --dir web\flow-pilot-web dev
```

Open <http://127.0.0.1:5273>. Vite proxies `/api`, `/health` and `/hubs` (including WebSockets) to Server on port 5100. Both HTTP development servers bind to loopback. `/health/live` reports Server liveness. In **仪器管理**, connect an instrument and verify its displayed name and serial. Wait for **允许新采集** in the status bar. Open **状态与恢复** for the detailed Server and DeviceHost gates.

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

## Read-only workflow formula trace

These `GET` routes under `/api/workflows/chianti` use separate D7 response DTOs in the
[OpenAPI snapshot](../web/flow-pilot-web/contracts/openapi.json), available as generated TypeScript schemas:

| Route suffix | DTO | Evidence |
| --- | --- | --- |
| `/revisions/{revisionId}/nodes/{nodeId}/formula-trace` | `WorkflowFormulaTrace` | Published node snapshot only. |
| `/runs/{runId}/nodes/{nodeId}/formula-trace` | `WorkflowExecutionFormulaTrace` | The run's published snapshot and status. `actualInputs` is omitted before acceptance; `executedVersions` is omitted until execution evidence is recorded. |
| `/runs/{runId}/results/{calculationId}/steps/{stepNumber}/formula-trace` | `WorkflowExecutionFormulaTrace` | The node selected by the run's persisted registration for that calculation and one-based step. The entire ordered formula is returned, not the result value. |

`nodeId`, `spectrum` (including source node, port and ordinate unit), `sampleFields`
(name, type, unit and same-name sample row source), and ordered `steps` (name, original
expression, nullable unit and registration flag) identify the frozen formula.
`formulaRevision`, `formatVersion`, `numericPolicy` and `frozenVersion` record its
versions. `actualInputs` contains only the accepted field names, units and values;
`executedVersions` aligns with the equations and identifies each step's Processor,
parser, semantics and used function versions. No trace DTO includes raw spectra,
step or result values, sample row identity/revision, operator details or artifact links.

Unknown nodes or registrations return 404. Missing or inconsistent required evidence
(including an existing compatibility workflow without an inline snapshot) returns
409 instead of reconstructing history from the current configuration catalog.
The trace routes are environment-independent; full `/result` and `/results` responses,
the independent calculation and config APIs, and calculation artifact downloads
remain restricted to loopback clients in Development.

In the workbench, open **查看公式追溯** from a run and select a processing node or a
registered step. The run's registration metadata supplies the step choices even when
`/results` is forbidden. When full results are available, the corresponding registered
result also opens its trace directly. Neither entry displays formal result values in the trace.

## Verify

Run individual checks from the repository root after [restoring dependencies](#restore-dependencies).

Start with the smallest relevant command. Expand to the module after integration.

- For a known rule use `pnpm --dir web/flow-pilot-web test numberDraft.test.ts` first. For a logic change use `pnpm --dir web/flow-pilot-web test:logic:related src/features/methods/processing/equationSpectrumCsv.ts`. Use `test:related` to include dependent components. Shared utilities can pull in entire workspaces. Static import selection can miss dynamic imports, global setup and configuration changes. Run the affected project or the full suite for these.
- Run `pnpm --dir web/flow-pilot-web test --project logic` for Node tests or `pnpm --dir web/flow-pilot-web test src/features/methods` for the whole methods module including components.
- For .NET use `dotnet test tests/Methods.Tests --no-restore --filter FullyQualifiedName~Scan` then remove the name filter for the module. For projects with database tests keep `--filter 'RequiresPostgres!=true'` locally and run the isolated PostgreSQL lane separately.
### Intermittent test failures

- [Run 51917128548](https://github.com/xuanye-pki/flow-pilot/actions/runs/51917128548) failed the abandoned Windows mutex assertion in `HostRuntimeLockTests.WindowsLockRejectsContentionAndDetectsAbandonedMutexTakeover`. Runs 51917643338, 51922072690 and 51922448632 passed. Check the TRX for the exact assertion, then run `dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore -m:1 --filter "FullyQualifiedName~HostRuntimeLockTests"` on Windows. Compare isolated and concurrent runs. The test uses a unique mutex name and a worker thread that exits while holding it.
- On Windows under high load, the third `test:related` run for `processingChains.ts` timed out in three tests across two files after two 495-test passes. Record CPU load and the failing files. Repeat `pnpm --dir web/flow-pilot-web test:related src/features/methods/processing/processingChains.ts` with other builds stopped. Use `test:logic:related` for pure rule iteration and retain the full regression check.

### CI test lanes

- The Windows backend builds once and runs up to three test projects concurrently. Each project must produce passing TRX with zero skips.
- Managed spectra tests use a fixed `scientific_data` schema. Initialization checks `scientific_data.artifacts` and reuses an existing schema. Each shard has its own disposable database and keeps `[Collection("Postgres")]`. Host xUnit enables parallel test collections. Isolated classes use separate collections, while the Postgres collection disables parallel execution.

- Before merge require all [Validation jobs](../.github/workflows/validation.yml): `web-test`, `web-build`, `desktop`, `backend`, `postgres-exclusive`, `postgres-parallel`, and `linux-reconnect`. Windows runs desktop Go tests and regular .NET tests (`RequiresPostgres!=true`) including native Windows file publication. Linux runs web tests and web build in parallel, Python checks, the sharded `RequiresPostgres=true` lanes (`postgres-exclusive` for startup smoke plus schema-resetting/multi-process/simulator fixtures; `postgres-parallel` for `wfrun_a`, `wfrun_b`, `isolated`, and `scidata` in parallel on dedicated databases), and `linux-reconnect` (three `PlatformSensitive=true` socket teardown/exclusive login checks). All .NET CI jobs upload TRX artifacts (`if: always()`). Neither .NET lane alone constitutes full regression.

| Scope | Command |
| --- | --- |
| Build all .NET projects | `dotnet build FlowPilot.sln --no-restore` |
| Module boundaries | `dotnet test tests/ArchitectureTests/ArchitectureTests.csproj --no-restore` |
| Regular frontend and backend checks (no PostgreSQL/S1 acceptance) | `bash scripts/check.sh` |
| PostgreSQL/S1 acceptance with simulated instruments | `bash scripts/check-postgres.sh` |
| Frontend types | `pnpm --dir web/flow-pilot-web check` |
| Frontend types and production build | `pnpm --dir web/flow-pilot-web build` |
| Windows desktop | `go -C web/flow-pilot-web/desktop test -count=1 ./...` |

The regular lane builds .NET, runs .NET and Vitest tests, and checks and builds
the web client. It deliberately
unsets the test database configuration and excludes tests marked
`RequiresPostgres=true` instead of counting their early returns as passes.
Mark new tests that require a live database with the same trait.
Quick results are **not** PostgreSQL or end-to-end evidence.

Run the acceptance lane in Bash (WSL/Linux recommended) with a local Docker daemon
and Compose v2 (`up --wait` support). If running the tests on Windows, first stop
any development Server and DeviceHost: the actual startup tests take the same
machine-wide mutexes as the running application.

```sh
# Default local run executes 2 stages: Exclusive serially first, then wfrun_a/wfrun_b/isolated/scidata in parallel.
bash scripts/check-postgres.sh

# Run a single lane (used by CI sharding) or retain TRX in a specific directory for analysis:
FLOWPILOT_TEST_RESULTS_DIR=/tmp/fp-trx bash scripts/check-postgres.sh --lane exclusive
FLOWPILOT_TEST_RESULTS_DIR=/tmp/fp-trx bash scripts/check-postgres.sh --lane parallel
python3 scripts/summarize_trx.py /tmp/fp-trx
```

Do **not** supply a connection string, development database, or DeviceHost binary.
The lane prints and retains its TRX results directory (defaulting to a temporary directory unless `FLOWPILOT_TEST_RESULTS_DIR` is set). `scripts/summarize_trx.py` prints per-class counts, cumulative durations, and the slowest 30 tests from any TRX directory. The script starts a separate Compose project using the existing PostgreSQL service
definition. Its volume, database, role, password and loopback port are separate
from the persistent development database. It verifies the disposable identity
inside the database container and then from the .NET test process, before tests run
that reset schemas. On exit it removes only that project's resources.
Acceptance requires passing TRX results with zero skipped or duplicate tests across the required groups for the migration, startup, workflow
publication and simulator, DeviceHost recovery, and managed spectrum storage
coverage markers. Missing or skipped markers fail the lane.

The tests can reset schemas, so do not run the raw database-dependent suites
against a development database, an instrument workstation, or production.
Automated acceptance does not establish physical-device behavior, target-storage
durability, or production readiness.

### Form controls

Storybook has been removed; perform visual acceptance in the full workbench. Start the stack with `.\scripts\start-develop-host.ps1` (or `pnpm --dir web/flow-pilot-web dev` for frontend-only checks) and open <http://127.0.0.1:5273>. In the top-right workbench toolbar, toggle **Standard/Compact** density (`Standard density` / `Compact density`) and **Light/Dark** theme (`Switch to dark theme` / `Switch to light theme`). Record the viewport size, theme, density, data state, and screenshots.

The reusable entry points are [form layout](../web/flow-pilot-web/src/shared/ui/forms/index.ts), [inputs](../web/flow-pilot-web/src/shared/ui/inputs/index.ts), [React Hook Form adapters](../web/flow-pilot-web/src/shared/ui/form-adapters/rhf/index.ts), and [scientific controls](../web/flow-pilot-web/src/shared/scientific-ui/index.ts). Keep numeric drafts as strings through UI validation. At the API boundary, convert according to the target contract. Provide a conversion function for the allowed unit set when consumers can change units.

For physical-device and target-platform acceptance, use the [DP-01 acquisition acceptance criteria](architecture/04-verification-and-release.md#dp-01-独立采集现场门禁). Record applicable evidence in the [MVP acceptance checklist](product/mvp-quick-checklist.md).

### Workflow formula publication

**Merge Danger — one-way persistence change.** When moving from pre-format-2 Workflow storage, use a fresh, isolated database and apply the full migration chain. Startup rejects databases containing unsupported workflow draft or revision formats, including plans referenced by runs. It does not migrate formula content, discard records, or bypass outstanding instrument responsibilities. Reconcile those responsibilities in the original environment before switching databases.

Published revision plans identify format 2. Custom processing executes from `processing.processingConfigSnapshot`, which freezes the declarations, ordered equations and trusted versions. Starting a revision whose snapshot cannot be executed with the available frozen versions returns `WorkflowFormulaExecutionUnavailable` without creating a run. Unsupported stored plan formats are rejected separately as `UnsupportedWorkflowFormat`. For an already accepted inline calculation, recovery can settle a matching committed artifact without rerunning the formula; if no artifact exists and a frozen execution version is unavailable, the calculation remains blocked. Format-2 legacy catalog nodes are still readable for inspection but cannot be newly published or started; use inline processing steps instead. Standalone wine v1 catalog processing by `configId` and its `"1"` unit compatibility are unchanged.

`plan.sampleFields` is the de-duplicated set for sample preparation, and each snapshot lists the subset needed by that node. Neither contains a sample row or its values. The default Chianti draft uses inline steps and confirms the actual `PathLength` in mm during sample preparation. Publication records `publishedAtUtc`, and records `publishedBy` only when the host supplies an authenticated identity. Production publication authorization remains out of scope.

### Workflow sample preparation

The first preparation wait exposes `sampleRow` with `analysisScopeId` (`runId`), `rowId` and the frozen field declarations. Its confirmation accepts `sampleInput: { rowId, fields: [{ name, unit, value }] }`; no unit is `null`, and names and units match the declarations exactly. Confirmation locks the Workflow run first. The Server adapter enlists the Samples input store in the same durable transaction as the Workflow wait receipt and run transition, before any device submission. Samples owns the input revision and does not change the physical sample master. The same confirmation key, operator and equivalent field values replay the original receipt.

The stable read contract for calculation admission, replay and registration is `IWorkflowRuns.GetRunAsync(...).Waits` → the preparation `Receipt.SampleInput` (`rowId`, `inputRevisionId`, `fields`). Each node's required subset, including row and revision, is frozen into `CalculationInput` and checked against the receipt before reuse or registration. Confirmation alone does not admit a calculation. Storage for confirmed sample inputs is part of the Server database baseline (`0003_workflow.sql` and `0004_samples.sql`); it does not backfill older records.

`YVal` reads an exact point from the bound formal spectrum. For a managed Phoenix spectrum marked with native binary32 wavelength encoding, a coordinate exactly on the frozen decimal method grid is encoded as binary32 before comparison. Recorded coordinates and signal values are unchanged. Phoenix scan publication supports Abs and %T only; the scientific reader can identify Energy in a saved intensity spectrum, but this does not enable Energy acquisition.

## Implementation entry points

- [Documentation index](README.md)
- [First-release baseline](architecture/00-first-release-baseline.md)
- [System and module architecture](architecture/01-system-and-modules.md)
- [S0-S6 slices and verification gates](architecture/04-verification-and-release.md)
- [Existing integration references](../src/Integrations/README.md)
- [S0 physical Lambda 35 Peak evidence](adr/0004-s0-real-hardware-verification-lambda35-peak.md)
- [S1 boundaries, persistence and `.sp` storage](adr/0005-s1-module-boundaries-persistence-and-sp-storage.md)
