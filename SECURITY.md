# Security Policy

## Report a vulnerability

Email **keelmatrix@gmail.com** or use GitHub's private vulnerability reporting feature if the repository offers it. Keep vulnerability details out of public issues. Include the affected package version, a synthetic reproduction, and the likely impact. Remove credentials, customer data and private endpoints before sharing. Use [GitHub Issues](https://github.com/KeelMatrix/IcapResMod/issues) for ordinary bugs.

## Supported versions

The latest released line receives best-effort security fixes.

## Safe integration

Use a trusted configured service URI. The client rejects malformed or overlength DNS names, invalid ASCII IDN labels and IPv6 zone identifiers during construction, before connecting. Plain ICAP is unencrypted and defaults to port 1344. ICAPS requires a port in the configured URI and permits TLS 1.2 or 1.3 as supported by the platform and checks the certificate and hostname. Use the platform trust store for enterprise roots. The caller owns any client certificate. The client does not downgrade to plaintext.

TLS disables issuer downloads, online revocation checks and TLS 1.2 renegotiation. Have the service send its intermediates or make them available locally. For mTLS, provide a client certificate with its private key and make any required intermediates available locally.

Protocol metadata has size and syntax limits. Malformed framing, unsupported responses, failed operations and reached limits are errors. An early final reply can still be followed by a local input failure. Use the exchange result to determine whether adaptation completed. Discard partial adapted output after failure. The caller applies the service's policy and decides whether to use either body. Exception messages are fixed, but retained inner exceptions can contain call site and platform details.

Use the [recovery guide](docs/exchanges.md#ownership-and-recovery) to interpret failures and deadlines. See the [privacy policy](PRIVACY.md) for demand telemetry and opt-out settings.
