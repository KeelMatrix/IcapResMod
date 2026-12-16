# Development

The shipping library is in `src/KeelMatrix.IcapResMod`. Public-contract tests in `tests/KeelMatrix.IcapResMod.Tests` use synthetic loopback peers. Use the SDK in `global.json` and set `KEELMATRIX_NO_TELEMETRY=1` for development.

Run the relevant test class first. Use locked restore and a Release build before packing. Keep configuration, credentials, and build output out of commits. The package uses the repository-root icon.

Use scripts/validate.ps1 for Release build, tests, pack inspection, and the isolated consumer. See docs/development.md for the command and the pre-icon diagnostic mode.

Follow the [finalized installation instructions](docs/development.md#validate-the-finalized-installation-instructions) and [changelog format](docs/development.md#validate-the-finalized-changelog) checked by scripts/Test-ReleaseState.ps1.
