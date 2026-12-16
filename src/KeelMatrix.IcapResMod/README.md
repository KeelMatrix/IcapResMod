# KeelMatrix.IcapResMod

Exchange HTTP responses with ICAP RESPMOD services using bounded managed streaming, preview support and explicit adaptation results.

## Install

```bash
dotnet add package KeelMatrix.IcapResMod --version 0.1.0
```

```csharp
using KeelMatrix.IcapResMod;

var client = new IcapResModClient(configuredServiceUri);
var result = await client.AdaptAsync(
    IcapResModRequest.ForBinaryContent(), input, adaptedDestination, cancellationToken);
```

Use distinct caller-owned streams and a trusted service URI. ICAPS requires an explicit port. Plain ICAP defaults to port 1344 when the URI omits it. The constructor checks DNS label and wire-length limits after IDN conversion and validates internationalized labels supplied as ASCII. Use IPv6 literals without zone identifiers. ICAP 204 returns `NoModification` with the destination untouched. ICAP 200 returns `Modified` after the dechunked adapted body has been written. Either result can leave input unread. HEAD, HTTP 204, HTTP 205 and HTTP 304 use header-only framing. Treat partial output as invalid after errors or cancellation, and apply your application's policy to every outcome.

Successful results report exact byte counts. An early final reply stops the upload. If the pending input read throws, `IcapExchangeException` reports an `Input` failure and counts only completed reads. Caller cancellation and deadlines have their own results.

Call `GetServiceOptionsAsync` to discover service capabilities. The reply must declare its body layout and any optional body must be complete and at most 64 KiB. Set `PreviewBytes` explicitly when you want a preview.

Use ICAPS for encrypted transport with platform certificate and hostname checks. Configure trusted roots locally and have the service send its intermediates. TLS disables issuer downloads and online revocation checks. The library ships a `net8.0` asset for RESPMOD. It does not supply scanner verdicts, retries, pooling, or ICAP 206.

Set `KEELMATRIX_NO_TELEMETRY=1` before the first successful adaptation to disable shared telemetry delivery, including queued events. The shared client can store queue, installation and deduplication state locally.

See the [package-backed loopback example](https://github.com/KeelMatrix/IcapResMod/blob/main/docs/development.md#run-the-package-example), [usage and ownership](https://github.com/KeelMatrix/IcapResMod/blob/main/docs/exchanges.md), [privacy and telemetry opt-out](https://github.com/KeelMatrix/IcapResMod/blob/main/PRIVACY.md), [private security reporting](https://github.com/KeelMatrix/IcapResMod/blob/main/SECURITY.md), and the [MIT license](https://github.com/KeelMatrix/IcapResMod/blob/main/LICENSE).
