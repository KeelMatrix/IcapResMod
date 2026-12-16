# Changelog

## [Unreleased]

### Added

- Query service capabilities explicitly with ICAP OPTIONS.
- Stream HTTP responses through ICAP RESPMOD with optional preview and 100 Continue handling.
- Receive typed ICAP 200 and 204 outcomes, adapted HTTP metadata, and dechunked output with separate trailers.
- Use bounded parsing, body ceilings, cancellation and deadlines over plain ICAP or certificate-validated ICAPS with optional mTLS.
- Signal activation and heartbeat eligibility through shared opt-out telemetry after successful adaptation.
