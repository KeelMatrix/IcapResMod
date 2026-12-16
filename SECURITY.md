# Security policy

Report security issues privately to keelmatrix@gmail.com or through a private GitHub security advisory. Include synthetic reproduction data and the affected version. The latest released line receives best-effort security fixes.

Use a trusted configured service URI. Plain ICAP is unencrypted. ICAPS uses TLS 1.2 or 1.3 with platform trust and hostname checks. Use the platform trust store for enterprise roots. The caller owns any client certificate. The client does not downgrade to plaintext.

Protocol metadata has size and syntax limits. Malformed framing, unsupported responses, failed operations and reached limits are errors. Discard partial adapted output after failure. A complete ICAP response describes the service's protocol decision. The caller applies the service's policy and decides whether to use either body. Exception messages are fixed, but retained inner exceptions can contain call site and platform details.

See the [privacy policy](PRIVACY.md) for demand telemetry and opt-out settings.
