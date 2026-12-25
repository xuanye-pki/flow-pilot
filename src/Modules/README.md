# Business modules

Each bounded context has one assembly. Server is the composition root and calls each module's explicit registration method.

- `Contracts/`: intentionally public commands, queries and data contracts.
- `Domain/`: internal business models and invariants.
- `Application/`: internal use cases and coordination.
- `Infrastructure/`: module registration and technical implementations.

Only module registration is public in this scaffold. Add business contracts with their first slice. Cross-module project references are disallowed initially; document and test specific exceptions when real contracts require them. Never write another module's repositories. DeviceHost is the only process allowed to access instrument SDKs.

## Lightweight CQRS and intra-module layering

Repository-wide layering rules apply to all modules as they are onboarded or newly implemented (enforced via the `LayeredModules` whitelist in `tests/ArchitectureTests/ModuleBoundaryTests.cs`):

- `Contracts/` (`public`): narrow interfaces, cross-module reader ports, DTOs, pure constants/value helpers, and result/error records. Must not depend on `Domain`, `Application`, `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`. Do **not** place inward-pointing static or concrete facades in `Contracts/`; register implementations through `<Module>Module` (add an explicit factory method on `<Module>Module` only when non-DI tools or tests require direct instantiation).
- `Domain/` (`internal`): pure business models, state machines, invariants, and validation rules. Must not depend on `Application`, `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
- `Application/` (`internal`): use case handlers, internal ports (`Ports/`), and transaction/lock/idempotency orchestration. Must not depend on `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
- `Infrastructure/` (`internal`): module registration, persistence (`UnitOfWork`, repositories, read queries, SQL, row mappings, DB exception translation), storage engines, and technical implementations.

### Module DI registration convention

All 7 implemented business modules (`Instruments`, `Measurement`, `Methods`, `Samples`, `ScientificData`, `ScientificProcessing`, `Workflow`; `Reporting` remains an unregistered stub) follow a two-phase registration contract:

- **Phase 1 — DB-free registration (`Add<Module>Module(IServiceCollection)`)**: validates `services` is non-null, uses `TryAddSingleton` for pure/idempotent services, registers no hosted services, and requires no database. Both `Program.cs` (DB-free startup and `/health/live`) and `OpenApiSetup.BuildOpenApiDocumentApp()` (`--export-openapi`) invoke all 7 `Add<Module>Module()` calls.
- **Phase 2 — Options-based persistence registration (`Add<Module>Persistence(IServiceCollection, <Module>PersistenceOptions)`)**: validates `services`, `options`, `options.ConnectionString`, and schema defaults (where applicable), calls `Add<Module>Module()`, and registers PostgreSQL persistence/runtime services.
  - Modules using `SearchPath` (`Methods`, `Samples`, `ScientificProcessing`, `Workflow`, and `ScientificData`'s calculation artifact storage) expose `DefaultSchema` on their options record preserving each module's default schema.
  - Modules using schema-qualified SQL (`Instruments`, `Measurement`, and `ScientificData`'s managed spectrum storage) do not force `SearchPath`.
  - `ScientificData` keeps `AddCalculationArtifactStorage(CalculationArtifactStorageOptions)` and `AddScientificDataManagedStorage(ManagedStorageOptions, bool)` separately composable because consumers independently depend on managed spectrum storage vs calculation artifact storage.
  - `ScientificProcessing` retains the narrow test seam `AddScientificCalculationsWithoutProcessors(string)` so functional tests can exercise unavailable-processor behavior without `InternalsVisibleTo`.

### Tactical scoping and special boundaries

- **Lightweight CQRS (`UnitOfWork` + Repositories + `I*ReadQueries`)**: apply to modules with non-trivial write workflows and browse/query surfaces (`Methods`, `Workflow`, `Instruments`, `Measurement`, future `Reporting`):
  - Write and orchestration use cases use aggregate-scoped repositories and a module-local `UnitOfWork` (no generic `IRepository<T>`, no cross-module `IUnitOfWork`).
  - Standalone read/browse/query operations use a dedicated read-query port returning read-only DTOs without opening a `UnitOfWork`.
  - In-transaction reads (lock-dependent checks, idempotency replay, and pre-commit response construction inside an existing write transaction) must use repositories bound to that transaction.
  - Do not force this pattern onto minimal modules (`Samples`) or low-level crash-safe storage engines (`ScientificData`'s `ManagedSpectrumStorage`).
- **Expression-engine adapter placement (`ScientificProcessing`)**: `FormulaValidationService` and `CalculationEvidenceVerifier` intentionally stay in `ScientificProcessing/Infrastructure/` because they directly wrap the third-party `NCalc.Parser`-based `ExpressionEngine`, `FormulaValidator`, and `SequentialPipeline` types. Moving them into `Application/` would violate the inward `Application -> Infrastructure` rule, and introducing extra internal ports around them would add indirection without a second implementation.
- **Controlled cross-module local transactions**: where fixed row-lock ordering and atomicity require sharing a PostgreSQL `DbTransaction` (e.g., `Measurement <-> Instruments` per ADR-0005 / FT-07, `Workflow <-> Samples`), preserve that shared transaction; never split it solely for layering purity.
- **Short DB transactions around external I/O**: never hold or expand database transactions across DeviceHost communication, filesystem publication/fsync, or long-running calculations.
- **Stateful coordinators and background workers**: keep singleton runtime/coordination shells (e.g., `WorkstationInstrumentService`, `AcquisitionAdvancementWorker`) intact while moving pure rules into `Domain/` and persistence details into `Infrastructure/`.

See `docs/architecture/00-first-release-baseline.md` and `01-system-and-modules.md` for scope and ownership. Registration currently adds no business behavior.
