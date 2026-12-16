# Privacy

ICAP messages go to the service URI that your application configures. ICAPS encrypts this traffic and checks the server's certificate and hostname. The library does not persist the messages, streams, or certificate, or log exchange data automatically.

After a successful RESPMOD exchange, the library calls the shared [KeelMatrix.Telemetry](https://github.com/KeelMatrix/Telemetry/blob/5b580fcbdb25c900a2d9d1aaee621ef4e89904c1/PRIVACY.md) client for activation and heartbeat eligibility. OPTIONS, unsuccessful exchanges and canceled exchanges do not make these calls. The shared client uses the product identifier `icapresmod` and its shared version and installation data. It owns deduplication, diagnostics isolation and delivery to `https://telemetry.keelmatrix.com`. Its published retention is 90 days.

This library sends no ICAP endpoint, headers, payloads, counts, certificates, filenames or exception text to demand telemetry. Telemetry delivery is independent of exchange results.

Set `KEELMATRIX_NO_TELEMETRY=1` before use to opt out. The shared client also recognizes `DOTNET_CLI_TELEMETRY_OPTOUT` and `DO_NOT_TRACK`. See the shared privacy policy for configuration precedence and accepted values.
