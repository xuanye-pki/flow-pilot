# Flow Pilot agent instructions

Apply these rules throughout the repository. Follow applicable child `AGENTS.md` files within these safety and completion requirements.

## Working agreements

- State each command and its purpose before running it. Check `git status --short` and preserve existing work. Before editing, inspect the relevant files, name the files to change and give a 3–6 bullet plan. Keep review-only tasks read-only.
- Keep diffs scoped to the requested slice. Verify APIs, configuration and public contracts in source before using or changing them. Add infrastructure only for a concrete requirement. For speculative cases outside the baseline, explain the failure, likelihood and implementation cost and obtain approval before adding complexity.
- Follow the checked-in SDK, project and package configuration. Use pnpm and central .NET package versions. Adding another lockfile or upgrading a major version requires an explicit request.
- Validate external inputs once at trust boundaries, pass typed values inward and handle failures explicitly. Extract helpers for reuse, complex logic or a clear domain concept. Write code comments in English for non-obvious constraints.
- Supply credentials through environment variables. Keep secrets and sensitive data out of code, fixtures, logs and commits. Add telemetry, analytics or network calls only when requested.
- Avoid destructive Git commands and force pushes. Before cleanup that deletes, moves or restores files, list the paths and obtain explicit approval. Retain verification artifacts and report their paths unless cleanup is authorized.

## Architecture and data integrity

- Server owns business validation, permissions, execution and formal results. Only DeviceHost accesses the instrument SDK. DeviceHost must never write the Server business database directly.
- Keep business models independent of UI, SDK and infrastructure. Keep module internals `internal`. Modules collaborate through public contracts, and only the owner writes its state. Cross-module project references require a documented, tested exception.
- Enforce exclusive instrument control at the device boundary. Verify protocol and SDK behavior against their contracts and device evidence. Real instrument writes require an isolated environment and explicit control ownership.
- After a timeout, disconnect, cancellation request or process exit, preserve the operation ID and reconcile the physical outcome before retrying. Never automatically replay an uncertain physical command. On restart, reconcile outstanding responsibilities. Continuation of the original measurement requires operator confirmation under the baseline.
- Preserve measured values, units, precision, coordinates, partial spectra and file formats. Keep display formatting, downsampling and previews separate from authoritative data. Never silently fill missing measurements.
- Freeze acquisition and processing inputs and versions. Formal scientific content is append-only in the first release. Record recalculations as new results. Clean up temporary files only after the baseline's handoff and submission-closure conditions are met. Track acquisition completeness, content integrity, scientific validity, business completion and delivery separately.

## Read by task

| Before you | Read or check |
| --- | --- |
| Explore the codebase | [Domain conventions](docs/agents/domain.md) for terminology and ADRs. |
| Implement a slice | [Project overview](README.md) and applicable [first-release baseline](docs/architecture/00-first-release-baseline.md) sections. Confirm implemented behavior in source and tests. |
| Change module boundaries or composition | [System architecture](docs/architecture/01-system-and-modules.md) and [module rules](src/Modules/README.md). |
| Add an integration or reuse a sibling implementation | [Integration rules](src/Integrations/README.md) and the actual external contract. |
| Change device execution, stopping or recovery | [Trusted DeviceHost](docs/architecture/07-trusted-devicehost.md). |
| Change scientific data or results | [Scientific data model](docs/architecture/02-domain-and-scientific-data.md) and [invariants](docs/architecture/12-invariants.md). |
| Set up, run or test locally | [Development guide](docs/development.md). |
| Assess acceptance or release readiness | [Verification and release](docs/architecture/04-verification-and-release.md) and the relevant acceptance evidence. |
| Work with issues or specs | [GitHub Issues conventions](docs/agents/issue-tracker.md) for `xuanye-pki/flow-pilot`. For triage, use the [five default labels](docs/agents/triage-labels.md). |


## Testing & Validation

- Search existing coverage first. Reuse, extend or merge tests. Add automation only for new behavior, a specific regression risk or an important boundary. Existing coverage can be sufficient.
- Assert observable outcomes and business contracts against real implementations. Keep expected values independent of the code under test, review changed expectations separately and limit doubles to external boundaries.
- Choose the cheapest sufficient layer. Use Vitest/xUnit for pure rules, algorithms, units, conversions and state. Use component or integration tests for interactions, module/API contracts, permissions, audit and transactions. Exercise persistence against a real database. Explain the distinct risk of any cross-layer repetition.
- In frontend tests, use `paste` or `fireEvent.change` when typing only sets up test data; reserve `userEvent.type` for interactions under test (per-character validation, auto-formatting, IME composition, or focus changes).
- Reserve browser E2E for critical journeys such as access control, save/reopen and recovery. Review visual-only changes in a real browser or manually, recording viewport, theme, data state and screenshots. Automate interaction risks such as obscured controls, keyboard focus and touch, not CSS tokens or pixel values.
- Simulators cannot certify physical instruments, actual permissions or electronic signatures. Use the required environment for acceptance.
- During development run affected tests, then module regression after integration and complete CI before merge. Do not run the whole suite for each edit. For frontend development, choose the narrowest relevant command in this order.
  1. For pure domain rules and algorithms (`.ts`), start with `pnpm --dir web/flow-pilot-web test:logic:related <file>`.
  2. For components or hooks, use `pnpm --dir web/flow-pilot-web test:related <file>`. Shared editor files may pull in the full `<Workbench>` suites. During iteration, target the affected test files directly with `pnpm --dir web/flow-pilot-web test <test-file>`, then run related tests for integration.
  3. Before merge, run the complete Vitest suite with `pnpm --dir web/flow-pilot-web test` and require all CI jobs.
- Typical backend commands include `dotnet test tests/<Module>.Tests/<Module>.Tests.csproj --no-restore -m:1` for module unit tests, and `dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore -m:1 --filter "FullyQualifiedName~<TestClass>"` for a single API test class (non-DB classes run directly; DB classes require an isolated disposable database, never a dev DB). Refactoring or merging tests must preserve business, precision, integrity, permission, security, signature and audit coverage without skipping cases or weakening assertions.

## Verification and delivery

- Fix failures at the cause and preserve tests, lockfiles, type checks and warnings.
- Run the fastest relevant check first. For shared contracts or build configuration, broaden verification to affected consumers. For documentation, check links and run `git diff --check`. Check untracked files for whitespace separately.
- Report completion in Chinese by default. List changed files, exact verification commands and results, skipped checks with reasons, coverage gaps and unresolved risks. Report a check as passed only after a successful run. Distinguish automated coverage from browser, real-device, SDK, persistence, recovery and production-security evidence.
- When blocked, report the evidence and affected scope, continue independent work and ask for the missing decision or resource. After three identical failures, stop repeating the command and report the sanitized error and attempted fixes.
