# Task: Refactor `FlowPilot.Modules.Methods` to Explicit Layered Architecture (Dapper + Repository + UnitOfWork)

## Objective
Refactor `src/Modules/FlowPilot.Modules.Methods` (and its direct call sites in `src/Hosts/FlowPilot.Server` and `tests/`) so that:
- `Contracts/`, `Domain/`, `Application/`, and `Infrastructure/` have clear responsibilities and enforced structural dependency direction.
- Write/orchestration use cases live in `Application/` using aggregate-scoped Repositories + an explicit `IMethodsUnitOfWork` (no EF Core, no MediatR/third-party CQRS library).
- Standalone read/browse/query operations use a dedicated read-query port (`IMethodReadQueries`) returning read-only DTOs, bypassing aggregates and `UnitOfWork`.
- Pure business rules currently inside `Infrastructure/` or `MethodEndpoints.cs` move into `Domain/` (or `Application/` for cross-source checks).
- The `IWavelengthScanMethods` god interface and `PostgresWavelengthScanMethods` partial god class are split by capability.
- All HTTP routes, status codes, headers, error codes, response shapes, PostgreSQL schema, lock semantics, idempotency behavior, and SQL constraints remain **behaviorally unchanged**.

## Agreed Architecture Decisions
- Stay on **Dapper + Npgsql + hand-written SQL migrations** (do not introduce EF Core).
- Do not introduce third-party CQRS/Mediator/mapping/validation/architecture libraries.
- Use **Modular Monolith + Lightweight CQRS**: narrow write handlers with aggregate-scoped Repositories and explicit `IMethodsUnitOfWork`, plus a dedicated read-query path (`IMethodReadQueries`).
- Single-delivery refactor (not split into multi-PR phases). Keep steps compilable as you progress so regressions are easy to localize.

## Pre-flight Rules
1. Run `git status --short` first and preserve any pre-existing user changes.
2. **Capture a pre-edit baseline** before modifying code: run `dotnet build FlowPilot.sln --no-restore`, `dotnet test tests/ArchitectureTests/ArchitectureTests.csproj`, `dotnet test tests/Methods.Tests/Methods.Tests.csproj`, and check whether `bash scripts/check-postgres.sh` can run in this environment. Record any pre-existing failures or missing Docker/PostgreSQL prerequisites.
3. Read every target file you modify before editing, including:
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresMethodReceipts.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresPreparedSampleSaveAs.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresPreparedWorkingCopySettings.cs`
   - `src/Modules/FlowPilot.Modules.Methods/Contracts/WavelengthScanMethodContracts.cs`
   - `src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs`
   - `src/Hosts/FlowPilot.Server/Endpoints/AcquisitionEndpoints.cs`
   - `src/Hosts/FlowPilot.Server/WorkflowDependencyLookupAdapter.cs`
   - `src/Hosts/FlowPilot.Server/MethodRevisionLookupPortAdapter.cs`
   - Search `IWavelengthScanMethods`, `ValidateDraft(`, and `TryResolveSlitPositionIndex` across `src/` and `tests/` before removing or renaming them.
4. Follow `AGENTS.md` and `src/Modules/README.md`.

## Hard Constraints & Non-Goals
- **DO NOT** add any NuGet package (no EF Core, no MediatR/Wolverine, no AutoMapper, no FluentValidation, no NetArchTest).
- **DO NOT** modify `Directory.Packages.props`, `*.sql` migrations, or database schema.
- **DO NOT** create a generic `IRepository<T>` or a global/cross-module `BuildingBlocks.IUnitOfWork`.
- **DO NOT** add cross-module `ProjectReference`s. Cross-module calls remain via narrow public ports in `Contracts/` adapted in `FlowPilot.Server`.
- **DO NOT** make any module type outside `Contracts` and `MethodsModule` public (`ModuleBoundaryTests.OnlyRegistrationAndExplicitContractsArePublic` enforces this).
- **DO NOT** refactor or enforce new intra-module layering tests on the other 7 modules in this task. Known pre-existing violations exist outside `Methods` (follow-up debt, do not touch here):
  - `ScientificData`: `ISpSpectrumCodec.cs` (`SpSpectrumCodec.Encode`/`Decode`) calls `Infrastructure.SpFormat.SpBinaryWriter`/`SpBinaryReader`.
  - `ScientificProcessing`: `FormulaValidation.cs` (`RequireSupportedSnapshot`/`Analyze`) calls `Infrastructure.SequentialPipeline`/`FormulaValidator`/`ExpressionProcessor`/`ExpressionEngine`.
- **DO NOT** expand archive transaction scope or add cross-module binding locks.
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
- `Domain` (`internal`): pure business models, state machines, invariants, validation rules. May reuse existing value types/DTOs from `Contracts/`. Must NOT reference `Application`, `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore.*`.
- `Application` (`internal`): use case handlers, internal ports (`Ports/`), transaction/lock/idempotency orchestration. Must NOT reference `Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore.*`.
- `Infrastructure` (`internal`): `PostgresMethodsUnitOfWork`, repositories, read queries, SQL, row mappings, DB exception translation, DI registration in `MethodsModule`. Contains no business rules or multi-step use case branching.
- `FlowPilot.Server` (`MethodEndpoints`): HTTP routing, header/body parsing, extracting verified principal/actor, mapping typed results to HTTP status codes/errors. No business validation and no cross-module orchestration.

### Read-Side vs In-Transaction Read Rule (Critical)
- **Standalone queries** (library browse, search, method detail, folder list, published revisions, lifecycle events, standalone receipt reads, archive check) use `IMethodReadQueries` without opening a `UnitOfWork`.
- **In-transaction reads** (reads performed within an existing transaction, including lock-dependent decisions, idempotency replay, and pre-commit response construction) **MUST** use repositories bound to that transaction.
  - Concrete examples to preserve:
    - `PostgresWavelengthScanMethods.cs:757` reads method revision summaries inside the save transaction before commit.
    - `PostgresMethodLifecycle.cs:84,91` reads the method row and revision summaries inside the idempotent-replay transaction.
- **Explicit pre-transaction / post-commit reads** required by a use case (specifically the archive flow's `RepeatableRead` snapshot read, `Workflow` reference lookup outside the `Methods` write transaction, and post-commit re-read after CAS failure) remain outside the write transaction. Do not expand transaction boundaries solely to satisfy the in-transaction rule.

### Repository Boundary Rules
- Repository loads, locks, and persists business state.
- Application decides operation order, transaction boundaries, lock acquisition order, and use-case branching.
- Domain decides state transitions and business validity.
- Infrastructure owns SQL, row mapping, and DB exception translation.
- Repository interfaces in `Application/Ports/` MUST NOT expose `NpgsqlConnection`, `NpgsqlTransaction`, Dapper types, or database row records.
- Do not mechanically create one repository method per table or per SQL statement; keep methods aligned with business operations and explicit CAS versions.

## Target Structure (`src/Modules/FlowPilot.Modules.Methods/`)
```text
Contracts/
  IMethodQueries.cs                  # DB-backed standalone reads: ListAsync, GetMethodAsync, BrowseLibraryAsync, ListFoldersAsync, ListPublishedRevisionsAsync, GetRevisionAsync, GetProcessingRevisionAsync, ListLifecycleEventsAsync, ReadCreateReceiptAsync, ReadPublishReceiptAsync, IsMethodArchivedAsync
  IMethodCapabilities.cs             # Pure/static capabilities: GetLambda35PeakCapabilities, GetReferenceScanProfile, TryResolveSlitPositionIndex
  IMethodValidation.cs               # Direct config validation: ValidateDraft(ValidateMethodDraftRequest, MethodPreparationSupport, bool)
  IMethodDrafts.cs                   # CreateAsync, SaveDraftAsync, PublishAsync, EditRevisionAsync, DiscardDraftAsync, ValidateMethodDraftAsync
  IMethodLifecycle.cs                # TransitionLifecycleAsync
  IMethodArchive.cs                  # PreviewArchiveAsync, ArchiveMethodAsync (accepts expected version + reviewed workflow references), RestoreAsync, DeleteUnpublishedAsync
  IMethodLibrary.cs                  # CreateFolderAsync, RenameFolderAsync, MoveFolderAsync, GetFolderDeleteImpactAsync, DeleteFolderAsync, MoveMethodAsync, MoveManyAsync, SetFavoriteAsync
  IWorkflowMethodReferenceReader.cs  # Narrow public port for archive reference lookup (implemented by FlowPilot.Server adapting IWorkflowRevisions)
  (Keep existing DTO / contract records in Contracts/)

Domain/
  (Keep existing *Rules.cs, *DecimalWire.cs, and MethodLifecycle.cs)
  MethodCopyRules.cs                 # Move ClonePreparation, IsManualConcentrationCopy, IsCleanManualConcentrationCopy, and related pure helpers from PostgresMethodCopy.cs
  MethodFolderRules.cs               # Move IsValidFolderName (and pure folder validation) from PostgresMethodCopy.cs
  MethodArchiveRules.cs              # Move pure restore name / archive eligibility validation from PostgresMethodArchive.cs

Application/
  Ports/
    IMethodsUnitOfWork.cs            # BeginAsync(IsolationLevel = ReadCommitted, CancellationToken = default) -> Task<IMethodsTransaction>
                                     # IMethodsTransaction : IAsyncDisposable { IMethodRepository Methods; IMethodFolderRepository Folders; IMethodReceiptRepository Receipts; Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default); Task CommitAsync(CancellationToken ct = default); Task RollbackAsync(CancellationToken ct = default); }
    IMethodRepository.cs             # Aggregate/row reads, locks, writes with explicit expected versions (CAS), including in-transaction revision summary reads
    IMethodFolderRepository.cs       # Folder tree locks & writes
    IMethodReceiptRepository.cs      # Create/publish/lifecycle idempotency receipts (in-transaction)
    IMethodReadQueries.cs            # Standalone read-only SQL query port returning DTOs (no UnitOfWork required)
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
    PostgresMethodReadQueries.cs       # Standalone read-only Dapper queries
    MethodRowMappings.cs               # Row records + DTO mapping helpers
  MethodsModule.cs                     # Explicit DI registration for all narrow Contracts interfaces, Handlers, UnitOfWork, ReadQueries
```

Notes on contract mapping:
- Preserve every existing **business capability and HTTP contract**. Internal-facing operations may be consolidated or moved behind internal ports when required by the new application boundary:
  - `GetArchiveSourceAsync` becomes an internal read operation (used by `PreviewMethodArchiveHandler` and `ArchiveMethodHandler`, not a public `Contracts` method).
  - The public `IMethodArchive.ArchiveMethodAsync` **must** accept the reviewed workflow references (and expected version/actor) and **must not** expose an unchecked archive-write entry point that bypasses workflow reference verification.
  - Existing direct test callers to update: `MethodApiTests.cs:71,73` and `MethodBaselineTests.cs:88-89,299-300,466-467`.
- Known callers of the two previously easy-to-miss public methods:
  - `ValidateDraft`: `MethodEndpoints.cs:121`, `AcquisitionEndpoints.cs:1179`, `AcquisitionEndpoints.cs:1340`
  - `TryResolveSlitPositionIndex`: `MethodRevisionLookupPortAdapter.cs:23`
- Remove `Application/.gitkeep` once files exist in `Application/`.
- Delete `IWavelengthScanMethods` and the monolithic `PostgresWavelengthScanMethods` partial files once every caller and test is migrated.

## Concrete Work Checklist
1. **Update `src/Modules/README.md`**: document lightweight CQRS (write/orchestration via `Application` + `Repository`/`UnitOfWork`, standalone reads via `IMethodReadQueries`, in-transaction reads via repositories) and intra-module dependency rules.
2. **Add intra-module structural dependency tests** in `tests/ArchitectureTests/ModuleBoundaryTests.cs` scoped to **`"Methods"` only** (existing `ModulesDoNotReferenceOtherModulesOrHosts` and `OnlyRegistrationAndExplicitContractsArePublic` remain across all 8 `ModuleNames`):
   - Check type-level structural/signature dependencies (`FieldInfo`, `PropertyInfo`, `MethodBase` parameters/return/locals/attributes, `BaseType`, interfaces) over `Assembly.Load("FlowPilot.Modules.Methods")`:
     - Types in `.Domain` do not depend on `.Application`, `.Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
     - Types in `.Application` do not depend on `.Infrastructure`, `Dapper`, `Npgsql`, or `Microsoft.AspNetCore`.
     - Types in `.Contracts` do not depend on `.Domain`, `.Application`, or `.Infrastructure`.
   - **Explicit limitation (by design)**: signature/structural reflection does NOT catch direct static/instance calls solely inside method bodies (e.g., calling an `Infrastructure` static helper without exposing its type in a field, local, parameter, or return type). Do not add a custom IL scanner or third-party package in this task; verify method bodies during code review.
3. **Extract pure domain rules** out of `Infrastructure/` (`PostgresMethodCopy.cs`, `PostgresMethodArchive.cs`, and any other `Postgres*.cs` pure helpers) into `Domain/`.
4. **Implement `IMethodsUnitOfWork` and `PostgresMethodsUnitOfWork`**:
   - Ensure `BeginAsync` opens the `NpgsqlConnection` and starts `NpgsqlTransaction` with the requested `IsolationLevel`.
   - `AcquireAdvisoryLockAsync` executes `SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0));`.
   - Uncommitted `DisposeAsync()` safely rolls back (ignoring already-completed state) and disposes transaction and connection.
   - Repositories exposed by `IMethodsTransaction` strictly share that connection and transaction.
5. **Implement narrow Repositories & ReadQueries** in `Infrastructure/Persistence/`, moving all SQL out of the old `partial` files without altering SQL semantics, lock keys, or CAS conditions. Keep in-transaction reads on repositories, standalone queries on `IMethodReadQueries`.
6. **Implement `Application/` handlers** for all write/orchestration use cases:
   - **`PreviewMethodArchiveHandler`**: performs only step 1 (`RepeatableRead` archive source snapshot read) and step 3 (`Contracts.IWorkflowMethodReferenceReader` lookup), returning the preview DTO.
   - **`ArchiveMethodHandler`**: preserves the exact multi-step write flow (do NOT claim or introduce cross-module atomicity — there is no new-binding fence across `Methods` and `Workflow`, per `MethodEndpoints.cs:478-486`):
     1. Read archive source in a `RepeatableRead` snapshot (`MethodNotFound` / `MethodArchived` / `MethodReadOnly`).
     2. Compare client `expected` preview version against current version (`MethodArchiveVersionChanged`).
     3. Query current workflow references via `Contracts.IWorkflowMethodReferenceReader` (outside the `Methods` write transaction).
     4. Compare reviewed reference sets (`PublishedWorkflowRevisionIds` and `Drafts`); reject with `MethodArchiveReferencesChanged` if changed.
     5. Open a `Methods` write transaction, acquire `pg_advisory_xact_lock(hashtextextended('methods.binding', 0))`, and execute the CAS update.
     6. Commit; if CAS updated 0 rows, re-read current archive source (outside the committed write transaction) to classify the exact error (`MethodNotFound` / `MethodArchived` / `MethodReadOnly` / `MethodArchiveVersionChanged`), matching `PostgresMethodArchive.cs:67-68`.
   - **`TransitionMethodLifecycleHandler`**: preserve exact advisory lock -> receipt replay/digest conflict (in-transaction read of method + revisions) -> `FOR UPDATE` -> archived check -> version check -> domain transition -> persist event + update -> commit order.
   - **`CreateMethodHandler`, `SaveMethodDraftHandler`, `PublishMethodHandler`, `EditMethodRevisionHandler`, `DiscardMethodDraftHandler`, `ManageMethodFoldersHandler`, `MoveMethodsHandler`, `RestoreMethodHandler`, `DeleteUnpublishedMethodHandler`, and `SetMethodFavoriteHandler`**: preserve all existing behavior (including prepared-sample save-as, manual dormant copy, in-transaction revision reads before commit, and command receipts).
7. **Split `IWavelengthScanMethods`** into the narrow `Contracts/` interfaces (including `IMethodValidation` and `IMethodCapabilities`) and register them explicitly in `MethodsModule.cs` (keep `MethodsModule.AddMethodsPersistence` signature compatible, or update all callers cleanly).
8. **Update `FlowPilot.Server`**:
   - Add a thin adapter in `src/Hosts/FlowPilot.Server/` implementing `FlowPilot.Modules.Methods.Contracts.IWorkflowMethodReferenceReader` over `IWorkflowRevisions` and register it in DI. Do NOT make `Application/` types public.
   - Verify `ModuleBoundaryTests.OnlyRegistrationAndExplicitContractsArePublic` passes.
   - Update `MethodEndpoints.cs`:
     - `MapArchive` injects only `IMethodArchive` and maps results to HTTP responses (remove `IWorkflowRevisions` injection and reviewed-set comparison from `MethodEndpoints.cs`).
     - Move `CreateMethod` instrument-tier/model validation out of `MethodEndpoints.cs` into `Application`/`Domain` (passing catalog/valid pairs via parameter or narrow public `Contracts` port — do NOT reference `Instruments` from `Methods`).
     - Update all other routes in `MethodEndpoints.cs` to inject the matching narrow interface (`IMethodQueries`, `IMethodCapabilities`, `IMethodValidation`, `IMethodDrafts`, `IMethodLifecycle`, `IMethodArchive`, `IMethodLibrary`).
   - Update `AcquisitionEndpoints.cs` (`ValidateDraft`), `WorkflowDependencyLookupAdapter.cs`, and `MethodRevisionLookupPortAdapter.cs` (`TryResolveSlitPositionIndex`) to inject the narrow interfaces they actually need.
9. **Remove dead files**: delete `IWavelengthScanMethods`, old `PostgresWavelengthScanMethods*.cs` partial files, and `Application/.gitkeep`.
10. **Tests**:
    - Update existing tests referencing `IWavelengthScanMethods` to use the new narrow interfaces.
    - Add pure unit tests in `tests/Methods.Tests/` for extracted `Domain/` rules (`MethodCopyRules`, `MethodFolderRules`, `MethodArchiveRules`).
    - Add `Application/` handler unit tests in `tests/Methods.Tests/` using in-memory fake `IMethodsUnitOfWork`/repositories/ports covering:
      - `ArchiveMethodHandler`: not found, archived, read-only, preview version mismatch, workflow reference mismatch, CAS failure re-read error classification (not found / archived / read-only / version changed), success.
      - `TransitionMethodLifecycleHandler`: idempotent replay (including in-transaction method/revision read), request digest conflict, not found, archived, version conflict, invalid transition, success.

## Verification Commands
Run after implementation (report exact outputs and distinguish build, unit tests, and PostgreSQL acceptance):
```powershell
dotnet build FlowPilot.sln --no-restore
dotnet test tests/ArchitectureTests/ArchitectureTests.csproj
dotnet test tests/Methods.Tests/Methods.Tests.csproj
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --filter "RequiresPostgres!=true"
rg -n 'IWavelengthScanMethods|PostgresWavelengthScanMethods' src tests -g '*.cs'
git diff --check
```
Note: `--filter "RequiresPostgres!=true"` exercises non-DB Host regressions (such as `StandaloneAcquisitionGuardTests`) even when Docker/PostgreSQL is unavailable, but does **not** count as PostgreSQL acceptance.
### PostgreSQL Integration Acceptance (Required — Do Not Treat Silent Return as Pass)
`tests/Methods.Tests/` contains pure rule unit tests only. Database integration tests live in `tests/Host.FunctionalTests/`, where several tests (e.g., `MethodApiTests.cs:286-287`) return early and report green if `FLOWPILOT_TEST_POSTGRES` is unset.

Therefore, run the repository's disposable PostgreSQL acceptance lane (requires local Docker, `dotnet`, and `python3`; sets `FLOWPILOT_TEST_POSTGRES`, `FLOWPILOT_TEST_POSTGRES_SECOND`, `FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW`, `FLOWPILOT_POSTGRES_ACCEPTANCE=1`, retains TRX logs, and runs `scripts/check_postgres_results.py`):
```bash
bash scripts/check-postgres.sh
```
- Retain and report the printed `PostgreSQL TRX:` directory path.
- If `scripts/check-postgres.sh` cannot run in this environment (e.g., Docker unavailable), explicitly mark status as **`PostgreSQL 验收未完成`** with the exact blocker — do **NOT** report `Host.FunctionalTests` passing without `FLOWPILOT_TEST_POSTGRES` as PostgreSQL verification.

## Acceptance Criteria
- `src/Modules/FlowPilot.Modules.Methods/Application/` contains all write/orchestration handlers and ports; `.gitkeep` is removed.
- `rg -n 'IWavelengthScanMethods|PostgresWavelengthScanMethods' src tests -g '*.cs'` returns **zero matches**, and the old monolithic files are deleted.
- Every existing business capability and HTTP contract from the former `IWavelengthScanMethods` (including `ValidateDraft` and `TryResolveSlitPositionIndex`) is preserved. `GetArchiveSourceAsync` is internal only, and `IMethodArchive.ArchiveMethodAsync` requires reviewed workflow references (no unchecked public archive-write entry point).
- `MethodEndpoints.MapArchive` no longer injects `IWorkflowRevisions` or compares workflow reference sets; `PreviewMethodArchiveHandler` runs only the snapshot read + workflow reference lookup; `ArchiveMethodHandler` preserves `RepeatableRead` snapshot read, `methods.binding` advisory lock, CAS update, and post-commit re-read error classification without expanding transaction scope.
- Standalone reads use `IMethodReadQueries`; reads inside an existing write transaction use transaction-bound repositories; explicitly required pre-transaction/post-commit reads (archive snapshot, workflow reference lookup, post-CAS error re-read) stay outside the write transaction.
- `Domain/` contains the extracted pure rules (`IsValidFolderName`, `ClonePreparation`, manual concentration copy checks, restore name check).
- No new NuGet packages added; no SQL migrations changed; no cross-module `ProjectReference`s added; no other module's production code modified.
- `dotnet build FlowPilot.sln --no-restore`, `ArchitectureTests` (with new structural dependency assertions scoped to `Methods`), `Methods.Tests` (domain + handler unit tests), non-DB `Host.FunctionalTests --filter "RequiresPostgres!=true"`, and `git diff --check` all pass.
- `bash scripts/check-postgres.sh` passes (or the task is explicitly reported as **`PostgreSQL 验收未完成`** pending an environment with Docker/PostgreSQL).

## Stop Conditions
- If Docker/PostgreSQL is unavailable, complete build, `ArchitectureTests`, `Methods.Tests`, and `Host.FunctionalTests --filter "RequiresPostgres!=true"`, then stop PostgreSQL acceptance and report **`PostgreSQL 验收未完成`** with the exact missing prerequisite.
- If a signature or constraint conflict cannot be resolved without changing HTTP contracts, DB schema, or another module's production code, stop and report the exact conflict before altering contracts.
