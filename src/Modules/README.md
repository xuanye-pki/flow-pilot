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

### Tactical scoping and special boundaries

- **Lightweight CQRS (`UnitOfWork` + Repositories + `I*ReadQueries`)**: apply to modules with non-trivial write workflows and browse/query surfaces (`Methods`, `Workflow`, `Instruments`, `Measurement`, future `Reporting`):
  - Write and orchestration use cases use aggregate-scoped repositories and a module-local `UnitOfWork` (no generic `IRepository<T>`, no cross-module `IUnitOfWork`).
  - Standalone read/browse/query operations use a dedicated read-query port returning read-only DTOs without opening a `UnitOfWork`.
  - In-transaction reads (lock-dependent checks, idempotency replay, and pre-commit response construction inside an existing write transaction) must use repositories bound to that transaction.
  - Do not force this pattern onto minimal modules (`Samples`) or low-level crash-safe storage engines (`ScientificData`'s `ManagedSpectrumStorage`).
- **Controlled cross-module local transactions**: where fixed row-lock ordering and atomicity require sharing a PostgreSQL `DbTransaction` (e.g., `Measurement <-> Instruments` per ADR-0005 / FT-07, `Workflow <-> Samples`), preserve that shared transaction; never split it solely for layering purity.
- **Short DB transactions around external I/O**: never hold or expand database transactions across DeviceHost communication, filesystem publication/fsync, or long-running calculations.
- **Stateful coordinators and background workers**: keep singleton runtime/coordination shells (e.g., `WorkstationInstrumentService`, `AcquisitionAdvancementWorker`) intact while moving pure rules into `Domain/` and persistence details into `Infrastructure/`.

See `docs/architecture/00-first-release-baseline.md` and `01-system-and-modules.md` for scope and ownership. Registration currently adds no business behavior.
