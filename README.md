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

## Discover service capabilities

Call `GetServiceOptionsAsync` with the service URI configured by your application. The result includes the advertised methods, optional preview size, 204 allowance, ISTag, and ordered ICAP fields. The query uses a fresh connection and never updates client configuration.
