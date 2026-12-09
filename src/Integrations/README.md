# Integration boundaries

Add adapters when their first vertical slice needs them. These directories are not independent assemblies or approved interfaces.

- `ProductSecurity/`: existing authorization, electronic signature and audit capabilities.
- Scientific expressions use [`NCalc.Parser`](https://www.nuget.org/packages/NCalc.Parser) for syntax and AST only. The Scientific Processing module owns numeric semantics and the trusted function registry; it does not call the NCalc evaluator or built-ins.
- `InstrumentSdk/`: communication used only by DeviceHost, never Server or domain modules.
- `ReportTemplates/`: existing templates and rendering dependencies.

DeviceHost IPC and shared technical code will receive projects only when concrete contracts require them.

The initial expression boundary accepts invariant-culture formulas with finite `double` bindings, numeric literals, unary signs, `+`, `-`, `*`, `/`, and explicitly registered, versioned pure functions. Division by zero, non-finite intermediate values, unbound identifiers, and unsupported syntax fail explicitly. The boundary reports the actual parser version and its own semantics revision for future calculation snapshots. It does not yet wire expressions into workflow calculation, independent reprocessing, conditions, or QC.

## Local reference implementations

The sibling UV-Touch checkout is a reference, not a build dependency:

- `~/workspaces/pe/UV-Touch/ServiceTools/`: TCP/serial sessions, connection initialization, grating calibration and scan handling.
- `~/workspaces/pe/UV-Touch/InstrumentControl/Simulator/`: Phoenix protocol simulator and scan/cancel handlers.

For the MVP, the instrument imposes no OS, .NET-version or process-bitness restrictions (confirmed by the product owner). Simulator startup portability and actual device recovery guarantees still require verification. Its in-memory, socket-scoped scan buffer does not establish recovery after reconnect.
