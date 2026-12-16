# ICAP exchanges

Configure a trusted absolute `icap://` or `icaps://` service URI. Plain ICAP defaults to port 1344 when the URI omits it. ICAPS requires a port written in the URI. A written port must be a decimal number from 1 to 65535. Application URI scheme registration cannot change the selected host or port. The line limit applies to the full encoded request line, including the normalized authority and original escaped service path and query. The ICAP header block limit also includes the fields and terminating CRLF.

Use DNS names, IPv4 addresses or unscoped IPv6 literals such as `icap://[::1]/adapt`. A DNS name can have a single label. After IDN conversion, each label must contain 1 to 63 ASCII octets and use letters, digits or interior hyphens. The complete name must fit in 255 DNS wire octets, including the label lengths and root. An optional trailing root dot, including its Unicode separator equivalents, represents the same root. A label supplied as an ASCII IDN (`xn--`) must decode to Unicode and encode back to the same ASCII label, ignoring case.

The client uses the same validated ASCII hostname for DNS, TLS identity and ICAP metadata. IPv6 literals use brackets in the ICAP request target and `Host` field. Both include a port only when you write one in the URI, even if that port is 1344. Leading zeroes are removed in the wire authority. The constructor throws `ArgumentException` for invalid endpoint configuration, including malformed or overlength DNS names and raw or URI-escaped IPv6 zone identifiers. This check happens before DNS, TCP, TLS or caller-stream I/O.

ICAPS permits TLS 1.2 or TLS 1.3 as supported by the platform. The platform validates the certificate chain, validity dates and hostname. Configure enterprise roots in the platform trust store. The service should supply its intermediates. The platform can also use issuers available locally. TLS disables issuer downloads and online revocation checks.

For mTLS, set `ClientCertificate` to a caller-owned `X509Certificate2` with its private key. Make any client intermediates available locally. The client identity and available intermediates must remain valid through the configured handshake window. Use client authentication in the initial handshake. TLS 1.2 renegotiation is disabled.

The client takes its settings at construction and supports concurrent independent calls. Every call opens a fresh connection. It neither redirects nor uses encapsulated request metadata to connect to any other host.

## Metadata and preview

Pass `IcapHttpResponse` and optionally `IcapHttpRequest` to describe the original message. Ordered fields preserve repeats and support ISO-8859-1 values. Supply `ContentLength` on the request to generate Content-Length. For HEAD and HTTP 304, this can describe the representation length without reading input. For HTTP 204 and HTTP 205, leave it null or set zero. These responses omit the outbound body and preview, and the client rejects an adapted body for them. An adapted HTTP 204 must omit Content-Length. An adapted body-capable response with no body accepts an absent or zero Content-Length. Informational responses and successful CONNECT responses are outside the supported exchange profile. Supply the original request method to apply HEAD and CONNECT semantics.

The client rejects caller-supplied framing and hop-by-hop HTTP fields, invalid tokens, and prohibited controls before connecting.

Set `PreviewBytes` to a value from 0 through 65,536, or leave it null for no preview. Explicit OPTIONS reports the service capabilities. It neither changes the client nor negotiates preview automatically. Set `AllowNoModification` to false to reject ICAP 204 outside the preview decision. During the preview decision ICAP 204 is always allowed. Known length ends without probing the next byte. At an exact preview boundary with unknown length, the client waits for a server decision before reading more.

A successful OPTIONS reply includes one `Encapsulated` declaration with `null-body=0` or `opt-body=0`. If the service supplies `Opt-Body-Type`, it must be one token and accompany `opt-body=0`. The client discards a complete chunked OPTIONS body up to 64 KiB before returning capabilities.

ICAP 200 can contain a body without returned HTTP metadata. The library returns that metadata as null when absent. The destination receives dechunked bytes without decompression. Trailers are separate from ICAP and HTTP fields. Services can send explanatory HTTP responses such as HTTP 403 with an adapted body.

## Ownership and recovery

The client never disposes, flushes, seeks, truncates, or reopens your streams. Known length consumes at most the specified bytes from their current position. Unknown length may consume one byte beyond the input ceiling to detect overflow. The client counts that byte without sending it. A valid early final reply stops a full or post-preview upload and the client awaits any pending I/O. At most the in-flight 64 KiB source read can complete after recognition. Successful results include the bytes from that read in an exact count. If the read throws, the exchange reports `IcapFailureKind.Input`, counts bytes from completed reads, and sets `CountsMayBeLowerBounds`. Caller cancellation and the operation deadline retain their usual precedence.

Discard or repair partial output after any failure. A typed `IcapExchangeException` exposes the failure kind, stage, optional ICAP status and byte counts. The fixed outer message excludes protocol data. Inner exceptions may contain caller or platform details. Treat them accordingly when logging. Caller cancellation throws `IcapExchangeCanceledException` with the original token and progress. Counts on errors describe completed operations. If a throwing caller stream advanced before throwing, the counts can be lower bounds. Caller streams must cooperate with cancellation for the operation to finish promptly.

| Failure | What to check |
| --- | --- |
| `Transport` at `Connect` | Confirm the configured host and port and verify the service is listening. |
| `Tls` | Check the configured hostname, certificate dates, supplied intermediates and local trust store. For mTLS, also check the client's private key and locally available intermediates. |
| `Timeout` | Use `Stage` to distinguish connect or TLS setup from input, response and destination work. Check service responsiveness and whether caller streams complete their reads and writes. |
| `Server` or `UnsupportedResponse` | Check the numeric ICAP status and service configuration. Use OPTIONS to inspect advertised methods and preview support. Apply your application's failure policy. |
| `Input` or `Output` | Check the corresponding caller stream and any declared input length. Retain or discard partial data according to your application's policy. Reopen or reconstruct the original data before retrying. |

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
