# Changelog

This changelog records user-facing changes to KeelMatrix.IcapResMod.

## [Unreleased]

## [0.1.0] - Unreleased

### Added

- Query service capabilities explicitly with ICAP OPTIONS, with validated framing and a 64 KiB cap on optional reply bodies.
- Stream HTTP responses through ICAP RESPMOD with optional preview and 100 Continue handling.
- Preserve header-only HTTP responses and validate declared response lengths against ICAP framing.
- Receive typed ICAP 200 and 204 outcomes, adapted HTTP metadata, and dechunked output with separate trailers.
- Stop uploads on early final replies and report a typed input failure with a lower-bound count if the pending input read throws.
- Use bounded parsing, body ceilings, cancellation and deadlines over plain ICAP or ICAPS. Plain ICAP defaults to port 1344. ICAPS requires an explicit port, uses local platform trust and supports mTLS.
- Configure services by DNS name, IPv4 address or unscoped IPv6 address with DNS label and wire-length validation, including already-encoded internationalized labels, before any exchange I/O.
- Signal activation and heartbeat eligibility through shared opt-out telemetry after successful adaptation.
