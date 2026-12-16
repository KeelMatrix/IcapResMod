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

Supply the endpoint from trusted application configuration and provide two distinct streams. For example, `icaps://icap.example.net:11344/response-adaptation` selects a TLS service at an explicitly configured port. Pass a content length only when it matches the bytes you intend to consume from the current input position.

Run the [loopback example](examples/Loopback/Program.cs) without an external ICAP service.

```bash
dotnet run --project examples/Loopback
```

## Read the result

| Result | Input | Adapted destination |
| --- | --- | --- |
| `NoModification` (ICAP 204) | May be partly consumed | Untouched |
| `Modified` (ICAP 200) | May be partly consumed | Receives the complete dechunked payload, if present |
| Exchange failure or cancellation | May be partly consumed | May contain invalid partial output |

A returned HTTP 403 is a `Modified` result with service-supplied metadata. Apply your application's service policy before you use either response. The library does not classify content for you.

Use `GetServiceOptionsAsync` to discover methods, preview capacity and ICAP 204 support. Set `PreviewBytes` to opt in, using at most 65,536 bytes. Use the [exchange guide](docs/exchanges.md) for length and preview boundaries, TLS, failure handling, and preserving the original input.

## Compatibility

This library ships a `net8.0` asset. The deployment qualification matrix targets serviced .NET 10 and .NET 11 on Windows x64, Linux x64 and macOS arm64. ICAP framing follows the supported subset of [RFC 3507](https://www.rfc-editor.org/rfc/rfc3507). The library uses one connection per exchange and provides neither REQMOD nor partial-content ICAP 206, scanner verdicts, pooling, retries, or appliance-specific behavior.

An application with a vendor-supported scanner SDK can use that SDK for appliance-specific policy. This package provides a standalone managed transport for applications that already have a configured ICAP RESPMOD service.

## Privacy and license

Successful adaptations are eligible for shared KeelMatrix telemetry at `https://telemetry.keelmatrix.com`. Set `KEELMATRIX_NO_TELEMETRY=1` before using the library to opt out. See [privacy](PRIVACY.md), [security reporting](SECURITY.md), and the [MIT license](LICENSE).
