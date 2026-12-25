# Task: Refactor `FlowPilot.Modules.Methods` to Explicit Layered Architecture (Dapper + Repository + UnitOfWork)

## Objective
Refactor `src/Modules/FlowPilot.Modules.Methods` (and its direct call sites in `src/Hosts/FlowPilot.Server` and `tests/`) so that:
- `Contracts/`, `Domain/`, `Application/`, and `Infrastructure/` have strict, enforced responsibilities and dependency direction.
- Write/orchestration use cases live in `Application/` using aggregate-scoped Repositories + an explicit `IMethodsUnitOfWork` (no EF Core, no MediatR/third-party CQRS library).
- Read/browse/query operations use a dedicated read-query port (`IMethodReadQueries`) returning read-only DTOs, bypassing aggregates and `UnitOfWork`.
- Pure business rules currently inside `Infrastructure/` or `MethodEndpoints.cs` move into `Domain/` (or `Application/` for cross-source checks).
- The `IWavelengthScanMethods` god interface and `PostgresWavelengthScanMethods` partial god class are split by capability.
- All HTTP routes, status codes, headers, error codes, response shapes, PostgreSQL schema, lock semantics, idempotency behavior, and SQL constraints remain **behaviorally unchanged**.

## Agreed Architecture Decisions
- Stay on **Dapper + Npgsql + hand-written SQL migrations** (do not introduce EF Core).
- Do not introduce third-party CQRS/Mediator/mapping/validation/architecture libraries.
- Use **Modular Monolith + Lightweight CQRS**: narrow write handlers with aggregate-scoped Repositories and explicit `IMethodsUnitOfWork`, plus a dedicated read-query path (`IMethodReadQueries`).

## Pre-flight Rules
1. Run `git status --short` first and preserve any pre-existing user changes.
2. Read every target file you modify before editing, including files not detailed here:
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresMethodReceipts.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresPreparedSampleSaveAs.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresPreparedWorkingCopySettings.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Contracts/WavelengthScanMethodContracts.cs`
   - `src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs`
   - `src/Hosts/FlowPilot.Server/Endpoints/AcquisitionEndpoints.cs`
   - `src/Hosts/FlowPilot.Server/WorkflowDependencyLookupAdapter.cs`
   - `src/Hosts/FlowPilot.Server/MethodRevisionLookupPortAdapter.cs`
   - Grep `IWavelengthScanMethods` across the entire repo (including `tests/`) before removing or renaming it.
3. Follow `AGENTS.md` and `src/Modules/README.md`.

## Hard Constraints & Non-Goals
- **DO NOT** add any NuGet package (no EF Core, no MediatR/Wolverine, no AutoMapper, no FluentValidation, no NetArchTest).
- **DO NOT** modify `Directory.Packages.props`, `*.sql` migrations, or database schema.
- **DO NOT** create a generic `IRepository<T>` or a global/cross-module `BuildingBlocks.IUnitOfWork`.
- **DO NOT** add cross-module `ProjectReference`s. Cross-module calls remain via narrow public ports in `Contracts/` adapted in `FlowPilot.Server`.
- **DO NOT** make any module type outside `Contracts` and `MethodsModule` public (`ModuleBoundaryTests.OnlyRegistrationAndExplicitContractsArePublic` enforces this).
- **DO NOT** refactor the other 7 modules' production code. Only update `FlowPilot.Modules.Methods`, its Server call sites/adapters, `src/Modules/README.md`, and relevant tests (the new intra-module architecture tests in `ModuleBoundaryTests.cs` DO apply to all 8 modules via `ModuleNames`).
- **PRESERVE** all PostgreSQL semantics exactly:
  - `pg_advisory_xact_lock(hashtextextended(...))` keys and acquisition order
  - `FOR UPDATE` / `FOR SHARE` row locking order
  - `IsolationLevel.RepeatableRead` snapshot reads where currently used
  - `IS NOT DISTINCT FROM` null-safe comparisons and CAS `WHERE` predicates checking affected row count
  - `RETURNING`, `WITH RECURSIVE`, `LATERAL`, `jsonb` expressions, and `uq_active_method_name` conflict behavior
  - `request_id` idempotency digest checks and replay semantics

## Architecture & Dependency Rules
Strict inward dependency direction:
- `Contracts` (`public`): narrow interfaces, cross-module reader ports, DTOs, result/error records. Must NOT reference `Domain`, `Application`, or `Infrastructure`.
- `Domain` (`internal`): pure business models, state machines, invariants, validation rules. Must NOT reference `Application`, `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore.*`.
- `Application` (`internal`): use case handlers, internal ports (`Ports/`), transaction/lock/idempotency orchestration. Must NOT reference `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore.*`.
- `Infrastructure` (`internal`): `PostgresMethodsUnitOfWork`, repositories, read queries, SQL, row mappings, DI registration in `MethodsModule`. Contains no business rules or multi-step use case branching.
- `FlowPilot.Server` (`MethodEndpoints`): HTTP routing, header/body parsing, extracting verified principal/actor, mapping typed results to HTTP status codes/errors. No business validation and no cross-module orchestration.

## Target Structure (`src/Modules/FlowPilot.Modules.Methods/`)
```text
Contracts/
  IMethodQueries.cs                  # Read-only: ListAsync, GetMethodAsync, BrowseLibraryAsync, ListFoldersAsync, ListPublishedRevisionsAsync, GetRevisionAsync, GetProcessingRevisionAsync, ListLifecycleEventsAsync, ReadCreateReceiptAsync, ReadPublishReceiptAsync, IsMethodArchivedAsync, GetLambda35PeakCapabilities, GetReferenceScanProfile
  IMethodDrafts.cs                   # CreateAsync, SaveDraftAsync, PublishAsync, EditRevisionAsync, DiscardDraftAsync, ValidateMethodDraftAsync
  IMethodLifecycle.cs                # TransitionLifecycleAsync
  IMethodArchive.cs                  # PreviewArchiveAsync, ArchiveMethodAsync, RestoreAsync, DeleteUnpublishedAsync
  IMethodLibrary.cs                  # CreateFolderAsync, RenameFolderAsync, MoveFolderAsync, GetFolderDeleteImpactAsync, DeleteFolderAsync, MoveMethodAsync, MoveManyAsync, SetFavoriteAsync
  IWorkflowMethodReferenceReader.cs  # Narrow public port for archive reference lookup (implemented by FlowPilot.Server adapting IWorkflowRevisions)
  (Keep existing DTO / contract records in Contracts/)

Domain/
  (Keep existing *Rules.cs and MethodLifecycle.cs)
  MethodCopyRules.cs                 # Move ClonePreparation, IsManualConcentrationCopy, IsCleanManualConcentrationCopy, and related pure helpers from PostgresMethodCopy.cs
  MethodFolderRules.cs               # Move IsValidFolderName (and pure folder validation) from PostgresMethodCopy.cs
  MethodArchiveRules.cs              # Move pure restore name / archive eligibility validation from PostgresMethodArchive.cs

Application/
  Ports/
    IMethodsUnitOfWork.cs            # BeginAsync(IsolationLevel = ReadCommitted, CancellationToken = default) -> Task<IMethodsTransaction>
                                     # IMethodsTransaction : IAsyncDisposable { IMethodRepository Methods; IMethodFolderRepository Folders; IMethodReceiptRepository Receipts; Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default); Task CommitAsync(CancellationToken ct = default); Task RollbackAsync(CancellationToken ct = default); }
    IMethodRepository.cs             # Aggregate/row write & locking operations with explicit expected versions (CAS)
    IMethodFolderRepository.cs       # Folder tree locks & writes
    IMethodReceiptRepository.cs      # Create/publish/lifecycle idempotency receipts
    IMethodReadQueries.cs            # Read-only SQL query port returning DTOs (no UnitOfWork required)
  Archive/
    PreviewMethodArchiveHandler.cs
    ArchiveMethodHandler.cs
    RestoreMethodHandler.cs
    DeleteUnpublishedMethodHandler.cs
  Lifecycle/
    TransitionMethodLifecycleHandler.cs
  Drafts/
    CreateMethodHandler.cs
    SaveMethodDraftHandler.cs
    PublishMethodHandler.cs
    EditMethodRevisionHandler.cs
    DiscardMethodDraftHandler.cs
  Library/
    ManageMethodFoldersHandler.cs
    MoveMethodsHandler.cs
    SetMethodFavoriteHandler.cs

Infrastructure/
  Persistence/
    PostgresMethodsUnitOfWork.cs       # Owns NpgsqlConnection + NpgsqlTransaction; DisposeAsync rolls back if uncommitted
    PostgresMethodRepository.cs        # Pure SQL + row mapping on shared connection/transaction
    PostgresMethodFolderRepository.cs  # Pure SQL + row mapping on shared connection/transaction
    PostgresMethodReceiptRepository.cs # Pure SQL + row mapping on shared connection/transaction
    PostgresMethodReadQueries.cs       # Read-only Dapper queries (List, Browse, Detail, Revisions, Receipts, Folder list, Capabilities/Profiles if applicable)
    MethodRowMappings.cs               # Row records + DTO mapping helpers
  MethodsModule.cs                     # Explicit DI registration for all narrow Contracts interfaces, Handlers, UnitOfWork, ReadQueries
```

Notes on contract flexibility:
- Adjust exact method grouping only where an existing signature in `WavelengthScanMethodContracts.cs` makes a cleaner boundary, keeping all interfaces narrow and cohesive.
- Remove `Application/.gitkeep` once files exist in `Application/`.
- Delete `IWavelengthScanMethods` and the monolithic `PostgresWavelengthScanMethods` partial files once every caller and test is migrated.

## Concrete Work Checklist
1. **Update `src/Modules/README.md`**: document lightweight CQRS (write/orchestration via `Application` + `Repository`/`UnitOfWork`, simple read queries via `IMethodReadQueries`) and intra-module dependency rules.
2. **Add intra-module architecture tests** in `tests/ArchitectureTests/ModuleBoundaryTests.cs` using `[Theory] [MemberData(nameof(ModuleNames))]` (covering **all 8 modules**):
   - Use reflection over `Assembly.Load($"FlowPilot.Modules.{moduleName}")` and type-level dependencies (`FieldInfo`, `PropertyInfo`, `MethodBase` parameters/return/locals/attributes, `BaseType`, interfaces) within each namespace to assert:
     - Types in `.Domain` do not depend on `.Application`, `.Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
     - Types in `.Application` do not depend on `.Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
     - Types in `.Contracts` do not depend on `.Domain`, `.Application`, or `.Infrastructure`.
   - Note: `Dapper`/`Npgsql` are assembly-level references of the project, so check type-level references rather than assembly-level references alone.
   - If another module already has a pre-existing violation (do NOT refactor that module blindly), stop and report the exact violating type/member before changing non-`Methods` production code.
3. **Extract pure domain rules** out of `Infrastructure/` (`PostgresMethodCopy.cs`, `PostgresMethodArchive.cs`, and any other `Postgres*.cs` pure helpers) into `Domain/`.
4. **Implement `IMethodsUnitOfWork` and `PostgresMethodsUnitOfWork`**:
   - Ensure `BeginAsync` opens the `NpgsqlConnection` and starts `NpgsqlTransaction` with the requested `IsolationLevel`.
   - `AcquireAdvisoryLockAsync` executes `SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0));`.
   - Uncommitted `DisposeAsync()` safely rolls back (ignoring already-completed state) and disposes transaction and connection.
   - Repositories exposed by `IMethodsTransaction` strictly share that connection and transaction.
5. **Implement narrow Repositories & ReadQueries** in `Infrastructure/Persistence/`, moving all SQL out of the old `partial` files without altering SQL semantics, lock keys, or CAS conditions.
6. **Implement `Application/` handlers** for all write/orchestration use cases:
   - `ArchiveMethodHandler` and `PreviewMethodArchiveHandler` absorb the orchestration currently inside `MethodEndpoints.MapArchive` (source check, workflow reference lookup via `Contracts.IWorkflowMethodReferenceReader`, reviewed-set equality check, atomic archive commit).
   - `TransitionMethodLifecycleHandler` preserves exact advisory lock -> receipt replay/digest conflict -> `FOR UPDATE` -> archived check -> version check -> domain transition -> persist event + update -> commit order.
   - `CreateMethodHandler`, `SaveMethodDraftHandler`, `PublishMethodHandler`, `EditMethodRevisionHandler`, `DiscardMethodDraftHandler`, `ManageMethodFoldersHandler`, `MoveMethodsHandler`, `RestoreMethodHandler`, `DeleteUnpublishedMethodHandler`, and `SetMethodFavoriteHandler` preserve all existing behavior (including prepared-sample save-as, manual dormant copy, and command receipts).
7. **Split `IWavelengthScanMethods`** into the narrow `Contracts/` interfaces and register them explicitly in `MethodsModule.cs` (keep `MethodsModule.AddMethodsPersistence` signature compatible, or update all callers cleanly).
8. **Update `FlowPilot.Server`**:
   - Add a thin adapter in `src/Hosts/FlowPilot.Server/` implementing `FlowPilot.Modules.Methods.Contracts.IWorkflowMethodReferenceReader` over `IWorkflowRevisions` and register it in DI. Do NOT make `Application/` types public.
   - Verify `ModuleBoundaryTests.OnlyRegistrationAndExplicitContractsArePublic` passes.
   - Update `MethodEndpoints.cs`:
     - `MapArchive` injects only `IMethodArchive` and maps results to HTTP responses (remove `IWorkflowRevisions` injection and reviewed-set comparison from `MethodEndpoints.cs`).
     - Move `CreateMethod` instrument-tier/model validation out of `MethodEndpoints.cs` into `Application`/`Domain` (passing catalog/valid pairs via parameter or narrow public `Contracts` port — do NOT reference `Instruments` from `Methods`).
     - Update all other routes in `MethodEndpoints.cs` to inject the matching narrow interface.
   - Update `AcquisitionEndpoints.cs`, `WorkflowDependencyLookupAdapter.cs`, and `MethodRevisionLookupPortAdapter.cs` to inject the narrow interfaces they actually need.
9. **Remove dead files**: delete `IWavelengthScanMethods`, old `PostgresWavelengthScanMethods*.cs` partial files, and `Application/.gitkeep`.
10. **Tests**:
    - Update existing tests referencing `IWavelengthScanMethods` to use the new narrow interfaces.
    - Add pure unit tests in `tests/Methods.Tests/` for extracted `Domain/` rules (`MethodCopyRules`, `MethodFolderRules`, `MethodArchiveRules`).
    - Add `Application/` handler unit tests in `tests/Methods.Tests/` using in-memory fake `IMethodsUnitOfWork`/repositories/ports covering:
      - `ArchiveMethodHandler`: not found, archived, read-only, version mismatch, workflow reference mismatch, success.
      - `TransitionMethodLifecycleHandler`: idempotent replay, request digest conflict, not found, archived, version conflict, invalid transition, success.
    - Keep all existing PostgreSQL integration tests intact and passing.

## Verification Commands
Run after implementation (report exact outputs):
```powershell
dotnet test tests/ArchitectureTests/ArchitectureTests.csproj
dotnet test tests/Methods.Tests/Methods.Tests.csproj
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj
git diff --check
```
If solution-wide compilation could be affected by interface removals, also run:
```powershell
dotnet build FlowPilot.sln --no-restore
```

## Acceptance Criteria
- `src/Modules/FlowPilot.Modules.Methods/Application/` contains all write/orchestration handlers and ports; `.gitkeep` is removed.
- `IWavelengthScanMethods` and monolithic `PostgresWavelengthScanMethods` partial files no longer exist (zero remaining references in repo).
- `MethodEndpoints.MapArchive` no longer injects `IWorkflowRevisions` or compares workflow reference sets.
- `Domain/` contains the extracted pure rules (`IsValidFolderName`, `ClonePreparation`, manual concentration copy checks, restore name check).
- No new NuGet packages added; no SQL migrations changed; no cross-module `ProjectReference`s added.
- `ArchitectureTests` (including new intra-module dependency assertions across all 8 `ModuleNames`), `Methods.Tests` (unit + PG integration), `Host.FunctionalTests`, and `git diff --check` all pass.

## Stop Conditions
- If any existing PostgreSQL test database/environment is unavailable, report the exact skipped tests and still verify build, `ArchitectureTests`, and unit tests.
- If a signature or constraint conflict cannot be resolved without changing HTTP contracts or DB schema, stop and report the exact conflict before altering contracts.
