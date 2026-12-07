# Flow Pilot

Flow Pilot is a browser-based UV/Vis spectrophotometry workstation. Its React and TypeScript workbench connects to a modular .NET Server that stores metadata in PostgreSQL and manages scientific files. A separate DeviceHost controls the instrument.

The DP-01 independent acquisition slice supports wavelength scans on Phoenix instruments. Operators can start and stop scans, monitor progress, browse scan history, download saved spectra, and confirm recovery when needed.

The DP-01 acquisition slice has automated verification. Physical-device acceptance, target-platform storage durability, and Windows deployment validation are tracked in [issue #25](https://github.com/xuanye-pki/flow-pilot/issues/25).

## Documentation

- [MVP goals and scope](docs/product/mvp-goals-and-scope.md)
- [MVP acceptance checklist](docs/product/mvp-quick-checklist.md)
- [Documentation index](docs/README.md)
- [DP-01 implementation baseline](docs/architecture/00-first-release-baseline.md)
- [Development guide](docs/development.md)
