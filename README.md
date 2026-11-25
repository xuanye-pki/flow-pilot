# Flow Pilot

A browser-based UV/Vis workstation application. The first release uses a modular .NET Server, PostgreSQL, managed scientific files and a separate DeviceHost.

This repository currently provides an executable project scaffold. Instrument control, persistence, calculations, workflows, reports and product-security integration are not implemented or validated yet. The health endpoint only proves that Server is alive.

## Prerequisites

- .NET SDK 10.0.300 (see `global.json`).
- Node.js 24 and pnpm 11.5.0.
- Python 3.10+ for the existing wine-analysis fixture check.
- Docker with Compose for the optional local PostgreSQL service.

## Structure

```text
FlowPilot.sln
src/
  Hosts/
    FlowPilot.Server/           # ASP.NET Core composition root
    FlowPilot.DeviceHost/       # Separate instrument process; adapter pending
  Modules/
    FlowPilot.Modules.Workflow/
    FlowPilot.Modules.Samples/
    FlowPilot.Modules.Methods/
    FlowPilot.Modules.Measurement/
    FlowPilot.Modules.Instruments/
    FlowPilot.Modules.ScientificProcessing/
    FlowPilot.Modules.ScientificData/
    FlowPilot.Modules.Reporting/
  Integrations/                # Adapter boundaries; no extra assemblies yet
web/flow-pilot-web/             # React + TypeScript + Vite
tests/
  ArchitectureTests/
  Host.FunctionalTests/
  fixtures/wine-analysis/
scripts/check.sh
compose.yaml
```

Each business module has `Contracts`, `Domain`, `Application` and `Infrastructure` directories. Server references their registration entry points; modules do not reference each other initially. Product and scientific behavior is added by vertical slice.

## Restore dependencies

From the repository root:

```sh
dotnet restore FlowPilot.sln
pnpm --dir web/flow-pilot-web install --frozen-lockfile
```

## Run locally

Use separate terminals from the repository root:

```sh
dotnet run --project src/Hosts/FlowPilot.Server --launch-profile http
```

```sh
dotnet run --project src/Hosts/FlowPilot.DeviceHost
```

```sh
pnpm --dir web/flow-pilot-web dev
```

Open <http://127.0.0.1:5173> and use the connection check. Vite forwards `/health` to Server on port 5100. Direct liveness: <http://127.0.0.1:5100/health/live>. Both development servers bind to loopback. DeviceHost currently starts and waits for shutdown; it does not connect to an instrument.

### Optional local database

Server does not require or connect to PostgreSQL yet. To prepare a local database:

1. Copy `.env.example` to `.env` and set your own `POSTGRES_PASSWORD`, or provide the variables in your environment. Never commit the local file or credentials.
2. Run `docker compose up -d postgres`.
3. Connect to `127.0.0.1:55432` using the database and user from your environment.

Data persists in a Docker named volume. `docker compose down` stops the service without removing that volume. The scaffold has no schema or migrations; those belong to S1's actual persistence design. Future Server configuration can use .NET environment variables such as `ConnectionStrings__FlowPilot`.

## Verify

After restoring dependencies:

```sh
bash scripts/check.sh
```

The checks compile all .NET projects, test module visibility/dependencies and Server startup, build and type-check the web client, and verify the existing synthetic wine-analysis fixtures. They do not validate scientific correctness, device behavior or production readiness.

## Implementation entry points

- [Documentation index](docs/README.md)
- [First-release baseline](docs/architecture/00-first-release-baseline.md)
- [System and module architecture](docs/architecture/01-system-and-modules.md)
- [S0–S6 slices and verification gates](docs/architecture/04-verification-and-release.md)
- [Existing integration references](src/Integrations/README.md)

Next: S0 device/storage capability verification and S1's independent acquisition → durable Host staging → managed spectrum and PostgreSQL commit. The first instrument has no OS, .NET or process-bitness constraint, as confirmed by the product owner. SDK exclusivity, stop behavior and recovery still require evidence.
