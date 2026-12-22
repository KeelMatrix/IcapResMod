# Development

Use .NET SDK 10.0.404 for the solution. Set `KEELMATRIX_NO_TELEMETRY=1` before development runs. The validation script sets it for the build, tests, example, and package consumer.

For vulnerabilities, follow the [private reporting instructions](../SECURITY.md#report-a-vulnerability).

```powershell
pwsh -NoProfile -File scripts/validate.ps1
```

The validation restores locked dependencies with auditing, builds Release, checks code formatting, tests synthetic ICAP exchanges, packs both intended archives, and checks their exact contents and source commit. It tests the release guards and runs the package-backed loopback example. The isolated package consumer uses the new package and the public Telemetry dependency. To test the consumer on .NET 11, install a serviced .NET 11 SDK and pass `-ConsumerFramework net11.0`.

### Package catalog metadata

The package check compares the evaluated Release project and both packed `.nuspec` files with the root [catalog manifest](../keelmatrix.website.json). Keep one schema 1 entry for `KeelMatrix.IcapResMod` with visibility `public-product` and role `primary`. Both project and repository URLs must be `https://github.com/KeelMatrix/IcapResMod`.

Include `keelmatrix-public-product` and `keelmatrix-primary` exactly once each in `PackageTags`. Other search terms can appear in any order. Separate tags with semicolons or whitespace. The check rejects conflicting classifications, mixed-case catalog tags and duplicate or extra manifest fields before the consumer runs.

## Run the package example

Install PowerShell 7 and .NET SDK 10.0.404 to build the solution. The isolated consumer uses the newest installed stable SDK for the requested .NET 10 or .NET 11 target. Install a serviced .NET 11 SDK for the .NET 11 consumer. From the repository root before the release icon is available:

```powershell
pwsh -NoProfile -File scripts/validate.ps1 -PreIcon
pwsh -NoProfile -File scripts/Test-Consumer.ps1 -PackageDirectory artifacts/pre-icon -Version 0.1.0
```

Use `artifacts/packages` after strict packaging. The consumer script creates an isolated project and cache, resolves the built artifact by package reference and restores its shared dependency from NuGet.org. It exercises ICAP 200 and 204, original-input retention, cancellation, unscoped IPv6 OPTIONS and RESPMOD, and ICAPS rejection of an untrusted certificate. Pass `-ConsumerFramework net11.0` for .NET 11. The solution's loopback project is used to check source compilation during development.

Public pushes and pull requests run validation. Before the icon is present those runs produce diagnostic packages without an icon. Once it is present they use strict packaging. Manual diagnostic validation requires the pre-icon input, and the tag workflow requires strict packaging plus [finalized installation instructions](#validate-the-finalized-installation-instructions), a dated changelog entry and a matching tag and package version.

The source endpoint tests check DNS label and wire-length boundaries after normalization, ASCII IDN validation and request framing without DNS queries. The package consumer starts a separate process for each URI registration case and checks both public operations, including TCP routing, escaped request targets, Host fields, byte limits and the ICAPS server name. These checks bind IPv4 loopback port 1344 to verify the default plain ICAP port. See [ICAP exchanges](exchanges.md) for the endpoint contract.

## Validate the finalized installation instructions

Use one top-level `## Install` heading in each README. Put the exact `dotnet add package` command for the evaluated package ID and version on its own in a closed `bash` code fence within that section. Use Markdown and complete HTML comments. The tag validation checks both source READMEs before packaging, then checks the README in the actual package before NuGet authentication.

## Validate the finalized changelog

Pre-tag verification and the tag workflow run the same release-state check through `scripts/validate.ps1 -ReleaseTag v0.1.0`. Follow the flat format enforced by `scripts/Test-ReleaseState.ps1`.

- Begin with `# Changelog` and a short purpose sentence on its own line at the left margin. Follow it with an empty `## [Unreleased]` section and then `## [0.1.0] - YYYY-MM-DD`. Keep older dated versions below the target version.
- Give the first release exactly one `### Added` category, with at least one change bullet directly under it. Later categories use level-three headings with names made up of English letters and spaces.
- Start each heading and bullet at the left margin. Write each bullet on one line with `- ` or `* ` and prose beginning with a letter or number. Blank lines are allowed. Keep examples, continuation lines, nested lists, quotes, HTML and code blocks outside the changelog.

The check rejects common pre-release remediation wording. Review the final wording on the exact release commit.

## TLS test coverage

Set `KEELMATRIX_CONSUMER_TEST_TRUST=1` only on a disposable host. The loopback fixture temporarily installs a synthetic certificate authority (CA) in the Windows machine root store, Linux user root store or macOS system keychain. All three platforms check TLS 1.2 rejection before installation, success while trusted and rejection after removal. The trusted checks include IPv6 OPTIONS and RESPMOD. Windows and Linux also check TLS 1.3 and reject a certificate for the wrong address. Linux covers expiry and mTLS. Its source-level trust test uses `KEELMATRIX_TEST_TRUST=1`. The fixture logs client and server failures separately.

On Windows, a TLS 1.2 exchange can interfere with a later TLS 1.3 exchange in the same Schannel process. The consumer runs each protocol in a separate process and loads the server key into a temporary user key container. After adding and removing the root, the fixture reopens the machine store to check the exact certificate and logs the system chain before and after refreshing the current-user chain engine. The trusted exchange requires the exact server and root certificates. A peer signed by an unrelated CA must still fail. TLS 1.2 exercises normal cleanup. TLS 1.3 raises a test error after a successful exchange and verifies that the error propagates, the root is removed and the same peer is rejected again.

The trusted consumer checks a fresh missing intermediate, a complete server certificate context, and a locally installed intermediate on Windows and Linux. On Windows, the fixture refreshes the current-user chain engine after installing the local intermediate so the preceding partial-chain result is cleared. Schannel can cache a supplied intermediate when it constructs the server context. The fixture verifies the configured intermediate by certificate identity, checks the handshake and removes the synthetic issuer from the Windows intermediate stores. The certificate advertises a loopback issuer URL that never replies. Keeping the revocation-status URL out of the fixture isolates issuer downloads from Schannel's server-side revocation requests. The fixture checks for zero issuer connections in each case. The source tests check cancellation and both deadlines during a pending TLS handshake.

`Directory.Packages.props` contains the direct versions. The net8.0 package depends on the reviewed, NuGet.org-signed Telemetry 0.1.1 asset. Telemetry 0.1.2 also has no net8.0 NuGet dependencies. Its documented dependency update concerns the unused netstandard2.0 asset. The exact constraint preserves the reviewed runtime build and can produce a NuGet version conflict if the application references a different Telemetry version. Analyzer and test packages do not ship with the library.
