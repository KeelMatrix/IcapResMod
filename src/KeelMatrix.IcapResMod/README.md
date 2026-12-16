# KeelMatrix.IcapResMod

Exchange HTTP responses with ICAP RESPMOD services using bounded managed streaming, preview support and explicit adaptation results.

```bash
dotnet add package KeelMatrix.IcapResMod --version 0.1.0
```

```csharp
using KeelMatrix.IcapResMod;

var client = new IcapResModClient(configuredServiceUri);
var result = await client.AdaptAsync(
    IcapResModRequest.ForBinaryContent(), input, adaptedDestination, cancellationToken);
```

Use distinct caller-owned streams and a trusted service URI. ICAP 204 returns `NoModification` with the destination untouched. ICAP 200 returns `Modified` after the dechunked adapted body has been written. Either result can leave input unread. Treat partial output as invalid after errors or cancellation, and apply your application's policy to every outcome.

Call `GetServiceOptionsAsync` to discover service capabilities. Set `PreviewBytes` explicitly when you want a preview. Use ICAPS for encrypted transport with platform certificate trust. The library ships a `net8.0` asset for RESPMOD. It does not supply scanner verdicts, retries, pooling, or ICAP 206.

See [usage and ownership](https://github.com/KeelMatrix/IcapResMod/blob/main/docs/exchanges.md), [privacy and telemetry opt-out](https://github.com/KeelMatrix/IcapResMod/blob/main/PRIVACY.md), and the [MIT license](https://github.com/KeelMatrix/IcapResMod/blob/main/LICENSE).
