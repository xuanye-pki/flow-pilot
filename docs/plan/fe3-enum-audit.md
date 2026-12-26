# FE-3 String Enum & OpenAPI SignalR Audit

Ticket: #6 (`ticket/6`, based on `9095bc6`)
Date: 2026-12-25

## 1. Persisted JSON Audit

Scope: all `JsonSerializer` / `JsonSerializerOptions` call sites and persisted DTO definitions across `src/Modules/**`, `src/Hosts/**`, and `tools/**`.

### Key Architectural Isolation
- ASP.NET Core Minimal API HTTP JSON (`OpenApiSetup.cs`: `ConfigureHttpJsonOptions`) and SignalR JSON (`Program.cs`: `AddSignalR().AddJsonProtocol(...)`) are **completely separate** from every module's private `new JsonSerializerOptions(JsonSerializerDefaults.Web)` instance.
- Enabling `JsonStringEnumConverter` on HTTP and SignalR does **not** alter how modules serialize/deserialize database JSON columns.

### Per-Module Persisted JSON Findings

| Module / Area | Persisted JSON Columns / Files | DTO Types | Enum Properties | Existing Converter / Format | Risk |
| --- | --- | --- | --- | --- | --- |
| `Measurement` | `method_snapshot_json`, `device_evidence_json` | `PassiveScanMethodSnapshot`, `MethodPublicationSnapshot`, `OpticalVerificationEvidence` | **None** | Primitives/strings/Guids/DateTimeOffset only; `state` and `coverage_state` DB columns are `TEXT` parsed via `Enum.Parse<...>(row.State, ignoreCase: false)` | Safe (zero impact) |
| `ScientificData` | `.sp` CustomFields (`AcquisitionMetadataJson`, `MethodSnapshotJson`) | `SpAcquisitionMetadata`, `PassiveScanMethodSnapshot` | **None** | Primitives/strings/DateTimeOffset only | Safe (zero impact) |
| `ScientificProcessing` | Calculation basis, execution, result artifact, recovery JSON | `CalculationExecution`, `CalculationInput`, `ProcessingConfigSnapshot`, `CalculationResult`, `CalculationProvenance`, `CalculationRecovery`, `CalculationDiagnostic`, `CalculationResultManifest` | `CalculationArtifactState` | **Already has** `[JsonConverter(typeof(JsonStringEnumConverter<CalculationArtifactState>))]` | Safe (already string) |
| `Workflow` | Definition, positions, execution plan, scan/calculation/registration/result JSON | `WorkflowDefinition`, `WorkflowExecutionPlan`, `WorkflowScanExecution`, `WorkflowCalculationExecution`, `WorkflowRegistrationExecution`, `WorkflowResultExecution`, `WorkflowPreparationReceipt` | `WorkflowRunStatus`, `WorkflowScanPhase`, `WorkflowMethodLookupStatus` | **All three already have** `[JsonConverter(typeof(JsonStringEnumConverter<...>))]`; `WorkflowPreparationStatus` is HTTP/service return-only, never persisted | Safe (already string) |
| `Methods` | Draft/revision JSON, write receipts, idempotent replay payloads | `MethodConfiguration` hierarchy, `MethodSampleTemplate`, `MethodProcessingConfiguration`, `WavelengthScanMethodDetail`, `ScanRevisionPublication` | **None** serialized | `MethodPreparationSupport` is `[JsonIgnore]`; `MethodLibraryError` is mapped to string error codes in `MethodEndpoints.cs` | Safe (zero impact) |
| `Samples` | `fields` JSON | `AnalysisSampleValue` | **None** | `(string Name, string? Unit, double Value)` | Safe (zero impact) |
| `DeviceHost` | Optical verification evidence JSON; LocalAdmin UDS JSON | `OpticalVerificationEvidenceSnapshot`, `LocalAdminRequest`, `LocalAdminResponse` | **None** | Strings/primitives/DateTimeOffset only | Safe (zero impact) |
| `Server.Endpoints` | `MethodEquationPreviewEndpoints.CalculateSpectrumAsync` & `InstrumentEndpoints.AutoZeroAsync` | `EquationSpectrumPreviewRequest`, `AutoZeroInstrumentHttpRequest` | **None** (string properties) | Uses `IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>.Value.SerializerOptions` (fallback `DefaultAutoZeroJsonOptions` only when DI options absent) | Safe |

### Audit 1 Conclusion
**GO.** Zero persisted JSON columns store numeric enums, and zero deserialization incompatibilities exist.

## 2. Non-Web Caller Audit

Scope: `web/flow-pilot-web/desktop/`, `tools/`, and `tests/`.

| Caller | Findings | Risk / Action |
| --- | --- | --- |
| `web/flow-pilot-web/desktop/` (Wails Go wrapper) | Pure reverse proxy for `/api`, `/health`, `/hubs` + `/__flowpilot_desktop__/config.json`. Zero DTOs, zero SignalR event types, zero enum numbers. | None |
| `tools/FlowPilot.InstrumentSimulator/` | Only serializes internal state snapshots (`AutoSamplerSnapshot`, `StateSnapshot`) to disk. Never calls Server HTTP or SignalR. | None |
| `tools/FlowPilot.S0Probe/` | Already configures `new JsonStringEnumConverter()` in both `S0EvidenceReportWriter.cs` and `ProbeTraceLogger.cs`. Never calls Server HTTP or SignalR. | None |
| `tests/FlowPilot.S0Probe.Tests/` | `GetInt64()` only inspects `seq`. No Server HTTP/SignalR enum assertions. | None |
| `tests/Host.FunctionalTests/` | No hardcoded numeric enum assertions (`GetInt32()` only reads `port` and `receivedPointCount`; `GetInt64()` only reads `runtimeVersion`). `SignalRHubIntegrationTests.cs` creates a `WebApplication` with `AddSignalR()` and a `HubConnectionBuilder` + local `JsonSerializerOptions(JsonSerializerDefaults.Web)` — updated to use `AddFlowPilotSignalR()`, `AddFlowPilotOpenApi()`, client `.AddJsonProtocol(...)`, and `JsonStringEnumConverter` on `JsonOptions`. `S1FaultGatesAndMultiProcessTests.cs` spawns the real `FlowPilot.Server` child process and also needed `JsonStringEnumConverter` on its `JsonOptions` (fixed in the review-fixes follow-up). `MethodAcquisitionEndToEndTests`, `S1EndToEndAcquisitionTests`, and `WorkflowEndToEndTests` construct `CreateSlimBuilder()` hosts without `AddFlowPilotOpenApi()`. | Update `SignalRHubIntegrationTests.cs` and `S1FaultGatesAndMultiProcessTests.cs` + dedicated HTTP & SignalR string-enum contract test class (non-Postgres) |

### Audit 2 Conclusion
**GO.** No external or non-Web callers hardcode numeric enum assertions.

## 3. OpenAPI Diff Audit

Exported with `pnpm --dir web/flow-pilot-web api:export` and regenerated with `pnpm --dir web/flow-pilot-web api:generate`.

Every single changed item in `web/flow-pilot-web/contracts/openapi.json` and `web/flow-pilot-web/src/infrastructure/http/generated/schema.d.ts` (6 items total; zero unintended changes elsewhere):

| # | Schema Item | Change | Generated TypeScript | Review |
| --- | --- | --- | --- | --- |
| 1 | `AcquisitionState` | `"type": "integer"` -> `"enum": ["Accepted", "Armed", "Running", "Completing", "Completed", "Interrupted", "Failed", "Unknown", "Rejected"]` | `"Accepted" \| "Armed" \| "Running" \| "Completing" \| "Completed" \| "Interrupted" \| "Failed" \| "Unknown" \| "Rejected"` | Matches C# `AcquisitionState` exactly; consistent with existing .NET 10 `WorkflowRunStatus`/`WorkflowScanPhase` JSON Schema shape |
| 2 | `SpectrumCoverageState` | `"type": "integer"` -> `"enum": ["None", "Partial", "Full"]` | `"None" \| "Partial" \| "Full"` | Matches C# `SpectrumCoverageState` exactly |
| 3 | `AcquisitionUpdatedHubEvent` | Added (linked `state` -> `$ref AcquisitionState`, `coverageState` -> `$ref SpectrumCoverageState`) | Object with typed `state: components["schemas"]["AcquisitionState"]`, `coverageState: components["schemas"]["SpectrumCoverageState"]` | Matches C# record (`stateName`/`coverageStateName` retained for compatibility; FE uses `evt.state` directly) |
| 4 | `InstrumentTelemetryUpdatedHubEvent` | Added (linked `telemetry` -> `oneOf: [null, $ref InstrumentTelemetryDto]`) | `{ instrumentId: string; telemetry: null \| components["schemas"]["InstrumentTelemetryDto"]; timestampUtc: string }` | Preserves nullable `telemetry` and reuses existing `InstrumentTelemetryDto` schema |
| 5 | `SpectrumChunkStagedHubEvent` | Added (linked `points.items` -> `$ref SpectrumPointJsonDto`) | `{ acquisitionId: string; startIndex: number; points: components["schemas"]["SpectrumPointJsonDto"][]; totalReceivedPoints: number; yUnit?: null \| string }` | Matches C# record and reuses `SpectrumPointJsonDto` |
| 6 | `SystemStatusChangedHubEvent` | Added | `{ instrumentId: string; gateState: string; reason: null \| string; timestampUtc: string }` | Matches C# record exactly |

### Notable Catch During OpenAPI Review
Calling `context.GetOrCreateSchemaAsync(...)` inside `AddDocumentTransformer` ran after ASP.NET Core OpenAPI's reference-hoisting pass, so the initial export inlined nested schemas and dropped nullability on `InstrumentTelemetryUpdatedHubEvent.telemetry`. Fixed in `OpenApiSetup.cs` by wiring `OpenApiSchemaReference` entries to the existing component schemas and restoring `oneOf: [null, $ref InstrumentTelemetryDto]`.

### Audit 3 Conclusion
**GO.** All 6 diff items verified; zero unintended changes to existing HTTP schemas.
