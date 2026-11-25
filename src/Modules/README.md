# Business modules

Each bounded context has one assembly. Server is the composition root and calls each module's explicit registration method.

- `Contracts/`: intentionally public commands, queries and data contracts.
- `Domain/`: internal business models and invariants.
- `Application/`: internal use cases and coordination.
- `Infrastructure/`: module registration and technical implementations.

Only module registration is public in this scaffold. Add business contracts with their first slice. Cross-module project references are disallowed initially; document and test specific exceptions when real contracts require them. Never write another module's repositories. DeviceHost is the only process allowed to access instrument SDKs.

See `docs/architecture/00-first-release-baseline.md` and `01-system-and-modules.md` for scope and ownership. Registration currently adds no business behavior.
