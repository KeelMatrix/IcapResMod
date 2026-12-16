# ICAP exchanges

Configure a trusted absolute `icap://` or `icaps://` service URI. Plain ICAP defaults to port 1344. ICAPS needs an explicit port, uses TLS 1.2 or TLS 1.3 with platform certificate and hostname validation, and can use a caller-owned `X509Certificate2` through `ClientCertificate`. Configure enterprise roots in the platform trust store.

The client takes its settings at construction and supports concurrent independent calls. Every call opens a fresh connection. It neither redirects nor uses encapsulated request metadata to connect to any other host.

## Metadata and preview

Pass `IcapHttpResponse` and optionally `IcapHttpRequest` to describe the original message. Ordered fields preserve repeats and support ISO-8859-1 values. Supply `ContentLength` on the request to generate Content-Length. The client rejects caller-supplied framing and hop-by-hop HTTP fields, invalid tokens, and prohibited controls before connecting.

Set `PreviewBytes` to a value from 0 through 65,536, or leave it null for no preview. Explicit OPTIONS reports the service capabilities. It neither changes the client nor negotiates preview automatically. Set `AllowNoModification` to false to reject ICAP 204 outside the preview decision. During the preview decision ICAP 204 is always allowed. Known length ends without probing the next byte. At an exact preview boundary with unknown length, the client waits for a server decision before reading more.

ICAP 200 can contain a body without returned HTTP metadata. The library returns that metadata as null when absent. The destination receives dechunked bytes without decompression. Trailers are separate from ICAP and HTTP fields. Services can send explanatory HTTP responses such as HTTP 403 with an adapted body.

## Ownership and recovery

The client never disposes, flushes, seeks, truncates, or reopens your streams. Known length consumes at most the specified bytes from their current position. Unknown length may consume one byte beyond the input ceiling to detect overflow. The client counts that byte without sending it. A full or post-preview transfer can end early when the peer sends a final response. At most the in-flight 64 KiB source read can complete after recognition.

Discard or repair partial output after any failure. A typed `IcapExchangeException` exposes the failure kind, stage, optional ICAP status and byte counts. The fixed outer message excludes protocol data. Inner exceptions may contain caller or platform details. Treat them accordingly when logging. Caller cancellation throws `IcapExchangeCanceledException` with the original token and progress. Counts on errors describe completed operations. If a throwing caller stream advanced before throwing, the counts can be lower bounds. Caller streams must cooperate with cancellation for the operation to finish promptly.

To retain the original, use the [read-through tee example](../examples/Loopback/RetainingInput.cs) and keep the underlying original stream open. After a successful exchange, copy the remainder from the underlying stream to the retained destination. Use the application's service policy to decide what to do with the original and adapted data.

```csharp
using var tee = new RetainingInput(originalInput, retainedOriginal);
var result = await client.AdaptAsync(
    IcapResModRequest.ForBinaryContent(), tee, adaptedDestination, cancellationToken);
await originalInput.CopyToAsync(retainedOriginal, cancellationToken);
```

If either copy fails, the original retention operation failed. The caller owns all partial data. The tee example requires a writable retention stream and forwards cancellation through both I/O operations.

## Defaults

| Limit | Default |
| --- | --- |
| Connection, including TLS | 10 seconds |
| Complete operation | 120 seconds |
| Input and adapted body | 1 GiB each |
| ICAP header block | 32 KiB, 128 fields |
| Each encapsulated HTTP header block | 64 KiB, 128 fields |
| Header line | 8 KiB |
| Chunk line | 1 KiB |
| Trailer block | 8 KiB, 32 fields |
| OPTIONS body (discarded) | 64 KiB |

Connection and operation timeouts allow 1 ms to 24 hours. Body ceilings allow 1 byte to 1 TiB. You can lower the metadata limits. Budgets cover the whole operation and do not reset when progress is made. A limit failure never returns a successful result.
