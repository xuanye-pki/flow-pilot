# Flow Pilot

Flow Pilot is a browser-based UV/Vis spectrophotometry workstation. Its React and TypeScript workbench connects to a modular .NET Server that stores metadata in PostgreSQL and manages scientific files. A separate DeviceHost controls the instrument.

The current release slice (S1) supports independent wavelength scans on Phoenix instruments. Operators can start and stop scans, monitor progress, browse scan history, download saved spectra, and confirm recovery when needed.

S1 automated verification is complete. Physical-device acceptance, target-platform storage durability, and Windows deployment validation are pending in [issue #25](https://github.com/xuanye-pki/flow-pilot/issues/25). Later slices cover scientific calculations, workflows, reporting, and product-security integration.

## Documentation

- [Documentation index](docs/README.md)
- [First-release baseline](docs/architecture/00-first-release-baseline.md)
- [Development guide](docs/development.md)
