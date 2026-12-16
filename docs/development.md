# Development

Use .NET SDK 10.0.404 for the solution. Set `KEELMATRIX_NO_TELEMETRY=1` before development runs. The validation script sets it for the build, tests, example, and package consumer.

```powershell
pwsh -NoProfile -File scripts/validate.ps1
```

The validation restores locked dependencies with auditing, builds Release, checks code formatting, tests synthetic ICAP exchanges, runs the loopback example, packs both intended archives, and checks their exact contents and source commit. The isolated package consumer uses the new package and the public Telemetry dependency. To test the consumer on .NET 11, install a serviced .NET 11 SDK and pass `-ConsumerFramework net11.0`.

Before the icon is available, `-PreIcon` writes diagnostic packages to `artifacts/pre-icon`. They do not contain the release icon. The release workflow uses the strict package gate and requires a dated changelog entry and a matching tag and version. The CI workflow supports an explicit pre-icon diagnostic run through `workflow_dispatch`.

The TLS tests reject untrusted certificates by default. The isolated trust-store test adds and removes a synthetic test CA in the current user's trust store. It runs with `KEELMATRIX_TEST_TRUST=1` on a disposable Linux runner. Tests never need external ICAP services.
