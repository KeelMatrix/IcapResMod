[CmdletBinding()]
param(
    [switch] $PreIcon,
    [ValidateSet('net10.0', 'net11.0')][string] $ConsumerFramework = 'net10.0',
    [string] $ReleaseTag
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:KEELMATRIX_NO_TELEMETRY = '1'
$repo = Split-Path $PSScriptRoot
Push-Location -LiteralPath $repo
try {
    $project = 'src/KeelMatrix.IcapResMod/KeelMatrix.IcapResMod.csproj'
    $solution = 'KeelMatrix.IcapResMod.sln'
    $version = (dotnet msbuild $project -nologo -getProperty:PackageVersion).Trim()
    $icon = Test-Path -LiteralPath 'icon.png' -PathType Leaf
    if ($PreIcon -and ($ReleaseTag -or $icon)) {
        throw 'Pre-icon validation applies only to an untagged candidate without an icon.'
    }
    if ($ReleaseTag) { & "$PSScriptRoot/Test-ReleaseState.ps1" -Tag $ReleaseTag -Version $version }
    if (!$PreIcon -and !$icon) { throw 'A release-equivalent package requires the repository-root icon.png.' }

    $ignoreChecks = @('.vs/solution/db', '.idea/workspace.xml', '.vscode/settings.json',
        'src/ide.csproj.user', 'src/ide.userprefs', 'example.suo', 'TestResults/result.trx')
    foreach ($path in $ignoreChecks) { git check-ignore $path | Out-Null }

    dotnet restore $solution --locked-mode --configfile NuGet.config -p:Configuration=Release -p:NuGetAuditMode=all
    dotnet build $solution -c Release --no-restore
    dotnet format whitespace $solution --verify-no-changes --no-restore
    dotnet test $solution -c Release --no-build --no-restore
    dotnet run --project examples/Loopback -c Release --no-build --no-restore

    $destination = if ($PreIcon) { 'artifacts/pre-icon' } else { 'artifacts/packages' }
    $packParameters = if ($PreIcon) { @('-p:PackageIcon=') } else { @() }
    dotnet pack $project -c Release --no-build --no-restore -o $destination @packParameters
    & "$PSScriptRoot/Test-Package.ps1" -PackageDirectory $destination -Version $version -PreIcon:$PreIcon
    & "$PSScriptRoot/Test-Consumer.ps1" -PackageDirectory $destination -Version $version -ConsumerFramework $ConsumerFramework
}
finally { Pop-Location }
