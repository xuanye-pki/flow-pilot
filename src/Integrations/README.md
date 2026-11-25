# Integration boundaries

Add adapters when their first vertical slice needs them. These directories are not independent assemblies or approved interfaces.

- `ProductSecurity/`: existing authorization, electronic signature and audit capabilities.
- `ExpressionEngine/`: existing scientific expressions and functions.
- `InstrumentSdk/`: communication used only by DeviceHost, never Server or domain modules.
- `ReportTemplates/`: existing templates and rendering dependencies.

DeviceHost IPC and shared technical code will receive projects only when concrete contracts require them.

## Local reference implementations

The sibling UV-Touch checkout is a reference, not a build dependency:

- `~/workspaces/pe/UV-Touch/ServiceTools/`: TCP/serial sessions, connection initialization, grating calibration and scan handling.
- `~/workspaces/pe/UV-Touch/InstrumentControl/Simulator/`: Phoenix protocol simulator and scan/cancel handlers.

For the MVP, the instrument imposes no OS, .NET-version or process-bitness restrictions (confirmed by the product owner). Simulator startup portability and actual device recovery guarantees still require verification. Its in-memory, socket-scoped scan buffer does not establish recovery after reconnect.
