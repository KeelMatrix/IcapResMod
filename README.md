# KeelMatrix.IcapResMod

![Status: Unreleased](https://img.shields.io/badge/Status-Unreleased-yellow)

Exchange HTTP responses with ICAP RESPMOD services using bounded managed streaming, preview support and explicit adaptation results.

> [!IMPORTANT]
> This project is currently under active development and has not yet
> been released. The NuGet package is not available at this time.
> Installation instructions are provided in anticipation of the first
> public release.

## Installation (Coming Soon)

```bash
dotnet add package KeelMatrix.IcapResMod --version 0.1.0
```

## Adapt a response

```csharp
using KeelMatrix.IcapResMod;

var client = new IcapResModClient(configuredServiceUri);
var request = IcapResModRequest.ForBinaryContent();
IcapResModResult result = await client.AdaptAsync(
    request, input, adaptedDestination, cancellationToken);

if (result.Outcome == IcapResModOutcome.Modified)
{
    Console.WriteLine(result.Response?.StatusCode);
    Console.WriteLine(result.AdaptedBodyBytesWritten);
}
```

Supply the endpoint from trusted application configuration and provide two distinct streams. For example, `icaps://icap.example.net:11344/response-adaptation` selects a TLS service. ICAPS requires an explicit port. Plain ICAP defaults to port 1344 when the URI omits it. The constructor checks DNS label and wire-length limits after IDN conversion and validates internationalized labels supplied as ASCII. Use IPv6 literals without zone identifiers. For a response carrying a body, a known content length starts at the current input position. HEAD, HTTP 204, HTTP 205 and HTTP 304 use header-only framing.

For ICAPS, configure trusted roots locally and have the service send its intermediates. TLS certificate validation uses the platform trust store and disables issuer downloads and online revocation checks.

Run the [loopback example](examples/Loopback/Program.cs) against the built package without an external ICAP service. Generate the diagnostic feed first as described in the [development guide](docs/development.md).

```powershell
pwsh -NoProfile -File scripts/Test-Consumer.ps1 -PackageDirectory artifacts/pre-icon -Version 0.1.0
```

## Read the result

| Result | Input | Adapted destination |
| --- | --- | --- |
| `NoModification` (ICAP 204) | May be partly consumed | Untouched |
| `Modified` (ICAP 200) | May be partly consumed | Receives the complete dechunked payload, if present |
| Exchange failure or cancellation | May be partly consumed | May contain invalid partial output |

Successful results report exact byte counts. An early final reply stops the upload. If the pending input read throws, `IcapExchangeException` reports an `Input` failure and counts only completed reads. Caller cancellation and deadlines have their own results.

A returned HTTP 403 is a `Modified` result with service-supplied metadata. Apply your application's service policy before you use either response. The library does not classify content for you.

Use `GetServiceOptionsAsync` to discover methods, preview capacity and ICAP 204 support. The service must explicitly declare the OPTIONS body layout. An optional body must be complete and at most 64 KiB. Set `PreviewBytes` to opt in, using at most 65,536 bytes. Use the [exchange guide](docs/exchanges.md) for length and preview boundaries, TLS, failure handling, and preserving the original input.

## Compatibility

This library ships a `net8.0` asset. The deployment qualification matrix targets serviced .NET 10 and .NET 11 on Windows x64, Linux x64 and macOS arm64. ICAP framing follows the supported subset of [RFC 3507](https://www.rfc-editor.org/rfc/rfc3507). The library uses one connection per exchange and provides neither REQMOD nor partial-content ICAP 206, scanner verdicts, pooling, retries, or appliance-specific behavior.

An application with a vendor-supported scanner SDK can use that SDK for appliance-specific policy. This package provides a standalone managed transport for applications that already have a configured ICAP RESPMOD service.

## Privacy and license

Successful adaptations are eligible for shared KeelMatrix telemetry at `https://telemetry.keelmatrix.com`. Set `KEELMATRIX_NO_TELEMETRY=1` before the first successful adaptation to disable delivery, including queued events. The shared client can store queue, installation and deduplication state locally. See [privacy](PRIVACY.md), [security reporting](SECURITY.md), and the [MIT license](LICENSE).
