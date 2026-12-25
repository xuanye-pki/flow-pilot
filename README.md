# Flow Pilot

Flow Pilot is a browser-based UV/Vis spectrophotometry workstation. Its React and TypeScript workbench connects to a modular .NET Server that stores metadata in PostgreSQL and manages scientific files. A separate DeviceHost controls the instrument.

The DP-01 independent acquisition slice supports wavelength scans on Phoenix instruments. Operators can start and stop scans, monitor progress, browse scan history, download saved spectra, and confirm recovery when needed.

The DP-01 acquisition slice has automated verification. See the [verification and release plan](docs/architecture/04-verification-and-release.md) for physical-device acceptance, target-platform storage durability, and Windows deployment validation.

## Documentation

- [MVP goals and scope](docs/product/mvp-goals-and-scope.md)
- [MVP acceptance checklist](docs/product/mvp-quick-checklist.md)
- [Documentation index](docs/README.md)
- [DP-01 implementation baseline](docs/architecture/00-first-release-baseline.md)
- [Development guide](docs/development.md)
