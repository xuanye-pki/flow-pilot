# Flow Pilot

A browser-based UV/Vis workstation application using React and TypeScript, a modular .NET Server, PostgreSQL, managed scientific files and a separate DeviceHost.

## Role and Rule Hierarchy

You are an AI coding agent working in Flow Pilot. This file defines repository-wide rules. Follow applicable child `AGENTS.md` files; their more specific rules must not weaken the safety boundaries or completion criteria here.

## Sources of Truth and Current Scope

- `global.json`, `Directory.Build.props`, `Directory.Packages.props`, project files, and `web/flow-pilot-web/package.json` and `pnpm-lock.yaml` are authoritative for installed tools and versions. Use pnpm for the frontend and keep .NET package versions centrally managed. Do not introduce another lockfile or upgrade major versions without an explicit request.
- Before implementation, read `README.md` and the relevant sections of `docs/architecture/00-first-release-baseline.md`. The baseline defines first-release scope and mechanisms; architecture topics include expansion references that are not first-release prerequisites. Distinguish selected designs, open decisions and verified behavior.
- The current scaffold provides module registration, Server liveness, a waiting DeviceHost process and a web connection check. Instrument control, persistence, calculations, workflows, reports and product-security integration are not implemented or validated. Placeholder directories and plans are not implemented features.
- Verify dependencies, public contracts and integration capabilities for the task at hand. Architecture diagrams describe responsibilities, not an approved project-reference matrix or ready-made APIs.

## Architecture

- `src/Hosts/FlowPilot.Server/`: ASP.NET Core composition root for the business modules.
- `src/Hosts/FlowPilot.DeviceHost/`: separate process and sole instrument SDK access boundary; the adapter is pending.
- `src/Modules/`: eight business modules, each with `Contracts`, `Domain`, `Application` and `Infrastructure` directories. See `src/Modules/README.md` for visibility and dependency rules.
- `src/Integrations/`: intended adapter boundaries for existing capabilities. See `src/Integrations/README.md` before adding integrations or using sibling reference implementations.
- `web/flow-pilot-web/`: React and TypeScript browser client.
- `tests/`: architecture tests, host functional tests and synthetic wine-analysis fixtures.

Keep business models and invariants independent of UI, SDK and concrete infrastructure. Module internals remain `internal`; expose deliberate contracts when a slice needs them. Modules collaborate through public contracts, and only the owning module writes its business state. Cross-module project references are initially disallowed; document and test any specific exception required by a real contract.

Server owns authoritative business validation, permissions, execution and formal scientific results. Browser state and previews are not authoritative. Only DeviceHost may access instrument SDKs; it must not write the Server business database directly.

Implement vertical slices within the first-release baseline. Add layers, shared runtime components or infrastructure when a concrete slice requires them. Reuse existing product-security, expression, instrument and reporting capabilities after verifying their actual contracts.

## Required Reading

- For implementation, read `README.md`, relevant source and tests, and the relevant first-release baseline sections.
- For module boundaries and composition, read `docs/architecture/01-system-and-modules.md` and `src/Modules/README.md`.
- For device execution, stopping or recovery, read the relevant baseline sections and `docs/architecture/07-trusted-devicehost.md`.
- For scientific data or result changes, read the relevant sections of `docs/architecture/02-domain-and-scientific-data.md` and `docs/architecture/12-invariants.md`; follow their topic pointers as needed.
- For acceptance and release scope, read `docs/architecture/04-verification-and-release.md`.
- For issue tracking, triage and domain-document conventions, follow the conditional reading rules under `Agent skills` below.

## Agent Workflow

1. Inspect relevant source, configuration, tests and documentation before editing. Identify the files to change and state a plan in 3–6 bullets.
2. State the exact command and its purpose before running it. Check `git status --short` and preserve existing user work.
3. Prefer small, reviewable changes, existing patterns and existing repo workflows/tools; do not silently expand scope, invent APIs/configuration/paths or silently change public contracts. Do not add complexity for speculative races or edge cases outside the requirements and baseline—unless required by `Product and Data Integrity` or baseline invariants, explain the concrete failure mode, likelihood and code cost for approval first.
4. Validate external inputs once at trust boundaries (HTTP, IPC, device protocol frames, persisted files) and pass strongly typed values inward without redundant defensive checks. Do not extract single-use helper functions prematurely; extract only for reuse, genuinely complex logic or a clear domain concept.
5. Use type safety and explicit error handling. Add or update tests for changed behavior: test real implementations for observable outcomes and user behavior, do not mirror business logic in tests, and minimize mocks (limit test doubles to external boundaries such as hardware, network or processes). Write code comments in English only for non-obvious constraints, invariants or counter-intuitive behavior.
6. Run the fastest relevant check first; broaden verification when changes affect shared contracts or build configuration. Fix failures at their cause rather than weakening tests or suppressing errors.
7. Record conflicts between requirements, contracts and implementation, and ask for clarification when needed.

## Product and Data Integrity

- Verify instrument protocols, SDK behavior and external contracts against actual code, documentation and appropriate device evidence. A simulator does not establish real-device recovery guarantees.
- A timeout, disconnect, cancellation request or process exit does not prove an external operation stopped or failed. Preserve the original operation identity and reconcile unknown results before retrying; do not replay physical commands or claim exactly-once execution without verified support.
- Enforce physical exclusivity through the device boundary; a database lock alone does not establish exclusive SDK control. Restart recovery must reconcile existing responsibilities, and measurement continuation requires operator confirmation under the baseline.
- Preserve confirmed units, precision, numeric values, coordinates, partial spectra and file formats. Display formatting, chart downsampling and previews must not alter authoritative data or silently fill missing measurements.
- Freeze actual acquisition and processing inputs and versions. Recalculation creates a new fact; updating a current result must not overwrite historical evidence. Formal scientific content is append-only in the first release; temporary-file cleanup must follow the baseline's handoff and submission-closure rules.
- Keep acquisition completeness, content integrity, scientific validity, business completion and delivery outcome distinct. Liveness checks and synthetic fixture checks do not prove scientific correctness or production readiness.

## Safety and Workspace Care

- Supply credentials through environment variables. Never put secrets, tokens, `.env` values or sensitive data in code, logs, fixtures or commits.
- Do not add telemetry, analytics tracking or network calls unless requested. Add dependencies or infrastructure only when justified by the task.
- Preserve user changes and avoid destructive Git commands or force pushes. Validate real instrument write operations only in an appropriate isolated environment with explicit control ownership.
- Review-only tasks remain read-only. Do not bulk-format unrelated files. Before cleanup that deletes, moves or restores files, list the affected paths and obtain explicit approval; leave generated verification artifacts in place and report their paths unless cleanup is authorized.
- Do not delete tests or lockfiles to make checks pass, or use `any`, `@ts-ignore` or warning suppressions merely to silence errors without explanation.

## Build and Verification

Run commands from the repository root and select checks appropriate to the change:

- `dotnet restore FlowPilot.sln` — restore .NET dependencies.
- `pnpm --dir web/flow-pilot-web install --frozen-lockfile` — install locked frontend dependencies.
- `dotnet build FlowPilot.sln --no-restore` — build all .NET projects after restore.
- `dotnet test tests/ArchitectureTests/ArchitectureTests.csproj --no-restore` — build and run module-boundary tests.
- `dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore` — build and run Server startup tests.
- `dotnet test FlowPilot.sln --no-build --no-restore` — run all .NET tests after a successful build of the current source.
- `pnpm --dir web/flow-pilot-web check` — check frontend TypeScript types.
- `pnpm --dir web/flow-pilot-web build` — typecheck and build the frontend.
- `python3 tests/fixtures/wine-analysis/verify.py` — verify the synthetic wine-analysis fixtures.
- `bash scripts/check.sh` — run the combined checks after restoring .NET and frontend dependencies.

For local startup, use the commands in `README.md`. For shared contracts or build configuration, run relevant full checks. For documentation-only changes, check references and run `git diff --check`; include untracked files in whitespace verification. Build and tests may be omitted with the reason stated.

Browser, real instrument, SDK, persistence, recovery and production-security validation are separate checks; report whether they were performed and their limitations.

## Definition of Done and Reporting

A task is complete when its acceptance criteria are met, relevant checks pass, and changed behavior has tests or an explicit coverage gap. Report what changed, the files changed, exact verification commands and results, checks not run and why, and any material risks or unresolved questions. Report a command as passed only if it was actually run and exited successfully. Explain results in Chinese by default.

## When Blocked

Report missing contracts, permissions, devices or conflicting requirements with the evidence and affected scope. Continue independent work and ask only for the information needed to resolve the blocker. Do not present assumptions as verified facts. If the same error recurs three times, stop repeating the unchanged command and report the sanitized error and attempted fixes.

<!-- CODEGRAPH_START -->

## CodeGraph

If `.codegraph/` exists at the repository root, use `codegraph_explore` with this repository's `projectPath` before text search or file reads to locate or understand code. The CLI alternative is `codegraph explore "<symbols or question>"`. If no index exists, use normal repository search; indexing is the user's decision.
<!-- CODEGRAPH_END -->

## Agent skills

### Issue tracker

Track issues and specs in GitHub Issues for `xuanye-pki/flow-pilot`.
Before tracker operations, read `docs/agents/issue-tracker.md`.

### Triage labels

Use the five default triage labels.
Before triaging, read `docs/agents/triage-labels.md`.

### Domain docs

Use a single-context layout: root `CONTEXT.md` and `docs/adr/`.
Before exploring the codebase, read `docs/agents/domain.md`.
