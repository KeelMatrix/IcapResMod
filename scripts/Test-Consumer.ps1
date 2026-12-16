[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory)][string] $Version,
    [ValidateSet('net10.0', 'net11.0')][string] $ConsumerFramework = 'net10.0'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:KEELMATRIX_NO_TELEMETRY = '1'
$repo = Split-Path $PSScriptRoot
$feed = (Resolve-Path -LiteralPath $PackageDirectory).Path
if (!(Test-Path -LiteralPath (Join-Path $feed "KeelMatrix.IcapResMod.$Version.nupkg") -PathType Leaf)) {
    throw "The specified feed does not contain KeelMatrix.IcapResMod.$Version.nupkg."
}
$escapedFeed = [Security.SecurityElement]::Escape($feed)
$sdkPrefix = [regex]::Escape($ConsumerFramework.Substring(3))
$requiredSdk = dotnet --list-sdks | ForEach-Object { ($_ -split ' ')[0] } |
    Where-Object { $_ -match "^$sdkPrefix\.\d+$" } | Sort-Object { [version] $_ } -Descending | Select-Object -First 1
if (!$requiredSdk) { throw "A stable $ConsumerFramework SDK is required for the isolated consumer." }
$scratch = [IO.Directory]::CreateTempSubdirectory('icapresmod-consumer-')
Push-Location -LiteralPath $scratch.FullName
try {
    @"
{
  "sdk": {
    "version": "$requiredSdk",
    "rollForward": "disable",
    "allowPrerelease": false
  }
}
"@ | Set-Content -LiteralPath 'global.json'

    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$ConsumerFramework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="KeelMatrix.IcapResMod" Version="[$Version]" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath 'Consumer.csproj'

    @"
<configuration>
  <packageSources>
    <clear />
    <add key="built" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="built">
      <package pattern="KeelMatrix.IcapResMod" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="KeelMatrix.Telemetry" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath 'NuGet.config'
    Get-ChildItem -LiteralPath (Join-Path $repo 'examples/Loopback') -Filter '*.cs' -File |
        Copy-Item -Destination $scratch.FullName
    dotnet restore Consumer.csproj --configfile NuGet.config --packages (Join-Path $scratch.FullName 'packages') --no-http-cache -p:NuGetAuditMode=all
    dotnet run --project Consumer.csproj -c Release --no-restore
    # Uri scheme registration is process-wide. Start a clean consumer for each registration.
    foreach ($mode in 'unregistered', 'no-default', 'no-default-idn', 'positive-default', 'positive-default-idn') {
        dotnet run --project Consumer.csproj -c Release --no-build -- --endpoint-checks $mode
    }
    if ($IsWindows -and $env:KEELMATRIX_CONSUMER_TEST_TRUST -eq '1') {
        # Schannel can fail TLS 1.3 after TLS 1.2 in the same loopback process.
        dotnet run --project Consumer.csproj -c Release --no-build -- --windows-tls13
    }
}
finally {
    Pop-Location
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($scratch.Parent.FullName -ne $tempRoot -or $scratch.Name -notmatch '^icapresmod-consumer-[a-zA-Z0-9.]+$') {
        throw "Unexpected consumer scratch directory: $($scratch.FullName)"
    }
    Remove-Item -LiteralPath $scratch.FullName -Recurse -Force
}
