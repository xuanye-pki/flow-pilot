# Business modules

Each bounded context has one assembly. Server is the composition root and calls each module's explicit registration method.

- `Contracts/`: intentionally public commands, queries and data contracts.
- `Domain/`: internal business models and invariants.
- `Application/`: internal use cases and coordination.
- `Infrastructure/`: module registration and technical implementations.

Only module registration is public in this scaffold. Add business contracts with their first slice. Cross-module project references are disallowed initially; document and test specific exceptions when real contracts require them. Never write another module's repositories. DeviceHost is the only process allowed to access instrument SDKs.

## Lightweight CQRS and intra-module layering (Methods)

Modules that adopt explicit layered architecture (starting with `Methods`) enforce inward dependencies:

- `Contracts/` (`public`): narrow interfaces, cross-module reader ports, DTOs, and result/error records. Must not depend on `Domain`, `Application`, or `Infrastructure`.
- `Domain/` (`internal`): pure business models, state machines, invariants, and validation rules. Must not depend on `Application`, `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
- `Application/` (`internal`): use case handlers, internal ports (`Ports/`), and transaction/lock/idempotency orchestration. Must not depend on `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
  - Write and orchestration use cases use aggregate-scoped repositories and a module-local `UnitOfWork` (no generic `IRepository<T>`, no cross-module `IUnitOfWork`).
  - Standalone read/browse/query operations use a dedicated read-query port (`IMethodReadQueries`) returning read-only DTOs without opening a `UnitOfWork`.
  - In-transaction reads (lock-dependent checks, idempotency replay, and pre-commit response construction inside an existing write transaction) must use repositories bound to that transaction.
- `Infrastructure/` (`internal`): module registration, `UnitOfWork`, repositories, read queries, SQL, row mappings, and DB exception translation.

See `docs/architecture/00-first-release-baseline.md` and `01-system-and-modules.md` for scope and ownership. Registration currently adds no business behavior.
