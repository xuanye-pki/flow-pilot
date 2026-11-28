# Flow Pilot

A browser-based UV/Vis workstation application. The first release uses a modular .NET Server, PostgreSQL, managed scientific files and a separate DeviceHost.

S1 independent acquisition is implemented: the browser starts a single Phoenix wavelength Passive Scan, DeviceHost preserves command evidence and spectrum chunks in SQLite Journal/Spool, and Server commits managed `.sp` spectra and PostgreSQL metadata. The console supports progress, stop, history, spectrum download and recovery confirmation. SignalR previews are non-authoritative; HTTP resynchronizes persisted state.

S1 automated verification is complete; target-platform durability, physical-device end-to-end behavior and Windows deployment gates remain pending in [#25](https://github.com/xuanye-pki/flow-pilot/issues/25), under [#17](https://github.com/xuanye-pki/flow-pilot/issues/17). Calculations, workflows, reports and product-security integration remain outside the implemented slice. `/health/live` proves only Server liveness, not readiness or scientific correctness.

## Prerequisites

- .NET SDK 10.0.300 (see `global.json`).
- Node.js 24 and pnpm 11.5.0.
- Python 3.10+ for the existing wine-analysis fixture check.
- PostgreSQL for S1 persistence; Docker with Compose can provide a local development instance.
- Linux or Windows for Server/DeviceHost single-instance locking. The startup example below uses Linux and local UDS.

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

Each business module has `Contracts`, `Domain`, `Application` and `Infrastructure` directories. All eight modules retain zero direct project references to each other. S1 uses Measurement, Instruments and ScientificData through public contracts and dedicated adapters; the other five modules remain scaffolds.

## Restore dependencies

From the repository root:

```sh
dotnet restore FlowPilot.sln
pnpm --dir web/flow-pilot-web install --frozen-lockfile
```

## Run S1 locally (Linux, UDS)

Run commands from the repository root. These examples use one local OS account and a persistent development data directory. They are not a cross-user service deployment recipe. Keep the same Journal, storage and lock paths across restarts; do not remove locks or unacknowledged data to bypass recovery gates.

### 1. Start PostgreSQL

Provide `POSTGRES_PASSWORD` through your environment, or copy `.env.example` to an uncommitted `.env` and set it there. Start the development database:

```sh
docker compose up -d postgres
```

The default endpoint is `127.0.0.1:55432`, database/user `flowpilot`. Data persists in a Docker named volume. Server's `ConnectionStrings:FlowPilot` in `appsettings.json` contains these non-secret local defaults. Supply the database password as `PGPASSWORD` in the Server terminal through your environment. A full `ConnectionStrings__FlowPilot` environment variable overrides JSON; remove an obsolete override when using file configuration. Do not paste credentials into committed configuration or logs. Compose's `.env` is not automatically loaded by `dotnet run`.

Server applies embedded, versioned SQL migrations after acquiring its single-instance lock. Without a database connection string, Server can expose liveness but acquisition APIs return `503 Persistence not configured`.

### 2. Choose simulator or physical hardware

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

For physical validation, omit the simulator and use the actual instrument address and identity in step 4. The S0 verified hardware is Lambda 35 Peak, protocol model `GA`, firmware `0.4.5.18`, instrument TCP port `7000`. Close other instrument clients, including UV-Touch and S0Probe, before DeviceHost takes control. Confirm calibration and safe instrument conditions before scanning. Simulator results do not establish real-device guarantees.

### 3. Start Server

Server and DeviceHost `appsettings.json` now contain the local UDS endpoints and simulator identity. The configured data root is `/home/xuanye/.local/share/flowpilot-s1`; on another machine, update both files to matching absolute paths (JSON does not expand `$HOME`). Keep the existing Journal/Spool and storage paths when recovering an earlier run.

On first setup, create controlled runtime directories:

```sh
mkdir -p /home/xuanye/.local/share/flowpilot-s1/run /home/xuanye/.local/share/flowpilot-s1/host
chmod 700 /home/xuanye/.local/share/flowpilot-s1 /home/xuanye/.local/share/flowpilot-s1/run /home/xuanye/.local/share/flowpilot-s1/host
```

Start Server in a terminal with its database credentials supplied through the environment:

```sh
dotnet run --project src/Hosts/FlowPilot.Server --launch-profile http
```

For real hardware, update Server's `FlowPilot:Instruments:DefaultModel` and `DefaultSerialNumber` to its actual identity before starting Server. Defaults are `GA` and `SIM-PHOENIX-0001` for the simulator. Use a dedicated database for each validation setup rather than repurposing existing instrument registrations.

### 4. Start DeviceHost

In another terminal, start DeviceHost; its `appsettings.json` already specifies the same UDS endpoint, local Journal/admin paths and simulator connection:

```sh
dotnet run --project src/Hosts/FlowPilot.DeviceHost
```

For real hardware, update DeviceHost's `FlowPilot:Instrument:Host`, `Port`, `ExpectedModel` and `ExpectedSerialNumber` with verified values matching Server's registration. DeviceHost alone opens the instrument connection. Without an instrument port it does not establish an instrument session.

### 5. Open the console

Start Vite in another terminal:

```sh
pnpm --dir web/flow-pilot-web dev
```

Open <http://127.0.0.1:5173>. Vite proxies `/api`, `/health` and `/hubs` (including WebSockets) to Server on port 5100. Both HTTP development servers bind to loopback. Check Server, SignalR, DeviceHost and hardware identity, then wait for `CanAcceptNewWork: Open (Ready)`.

Recovery may require `PreSecurityTechnicalConfirmation`: reconcile the prior operation and verify physical safety before entering operator name and reason. This is a technical confirmation, not an electronic signature. In the current implementation, an unresolved `Unknown` keeps new scans blocked. The [revised S1 design](docs/adr/0005-s1-module-boundaries-persistence-and-sp-storage.md#2026-11-28-决策修订仪器重连及独立扫描恢复) specifies when to reopen independent scans after recovery while preserving the historical `Unknown`. That change is pending implementation and verification. Automatic continuation and rescanning remain prohibited.

### Transport and platform boundaries

UDS endpoints must be in controlled directories with suitable OS permissions. Keep socket paths short enough for the platform. Production single-instance locks must use a common machine-wide controlled directory across service accounts and installations (`FlowPilot__Runtime__LockDirectory`); do not configure separate lock directories to run competing instances.

To use TCP instead, set `FlowPilot__DeviceHost__Transport=tcp` on both processes and configure `TcpHost`/`TcpPort`. Server requires `ServerCertificatePath` and `ClientCaCertificatePath`; DeviceHost requires `ClientCertificatePath` and `ServerCaCertificatePath` (and an appropriate `ExpectedServerTargetHost`). Register the allowed client certificate identity on Server via `AllowedClientCertThumbprint` or `AllowedClientCertSubject`. Certificate passwords use the named environment variables configured by `ServerCertificatePasswordEnvVar` / `ClientCertificatePasswordEnvVar`. mTLS is mandatory; invalid configuration fails without silently falling back to UDS.

Windows uses a machine-wide `Global\` mutex and controlled NTFS directories. The default unverified Windows durability probe keeps database-persisted staging fallback active; it does not establish strong filesystem Durable Commit semantics. Windows services, cross-session permissions and NTFS durability still require the target-machine evidence in #25.

### Local query and stop

The CLI talks only to the already running DeviceHost through its local UDS endpoint, including when Server is unavailable:

```sh
dotnet run --project src/Hosts/FlowPilot.DeviceHost -- cli query \
  --socket "$HOME/.local/share/flowpilot-s1/run/admin.sock"
```

To stop a known current operation, replace `<operation-id>` with the original identity returned by query:

```sh
dotnet run --project src/Hosts/FlowPilot.DeviceHost -- cli stop \
  --socket "$HOME/.local/share/flowpilot-s1/run/admin.sock" \
  --target-operation-id '<operation-id>' --reason 'Operator requested stop'
```

The CLI cannot start scans, clear Unknown, access SQLite directly or open a second instrument connection. A stop request alone does not prove physical termination.

## Verify

After restoring dependencies, supply `FLOWPILOT_TEST_POSTGRES` through your environment, pointing to a dedicated disposable test database, then run:

```sh
bash scripts/check.sh
```

The script builds .NET, runs .NET tests, type-checks/builds the web client, runs Vitest, and checks synthetic wine-analysis fixtures. S1 PostgreSQL-dependent tests require `FLOWPILOT_TEST_POSTGRES`; a run without it does not establish database or end-to-end coverage. Automated tests cover simulator acquisition, protocol/storage behavior, recovery and module boundaries; they do not prove physical-device behavior, target-storage durability or production readiness.

For physical-device and target-platform acceptance, follow the separate [S1 manual acceptance guide](docs/verification/s1-manual-acceptance.md).

## Implementation entry points

- [Documentation index](docs/README.md)
- [First-release baseline](docs/architecture/00-first-release-baseline.md)
- [System and module architecture](docs/architecture/01-system-and-modules.md)
- [S0–S6 slices and verification gates](docs/architecture/04-verification-and-release.md)
- [Existing integration references](src/Integrations/README.md)
- [S0 physical Lambda 35 Peak evidence](docs/adr/0004-s0-real-hardware-verification-lambda35-peak.md)
- [S1 boundaries, persistence and `.sp` storage](docs/adr/0005-s1-module-boundaries-persistence-and-sp-storage.md)

Next: complete S1 target-environment and physical-device acceptance in #25 before claiming production enablement; later slices add calculation, workflow and reporting behavior.
