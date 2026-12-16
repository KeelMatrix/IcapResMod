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
    $metadata = dotnet msbuild $project -nologo '-getProperty:PackageId,PackageVersion' | ConvertFrom-Json
    $version = $metadata.Properties.PackageVersion
    $icon = Test-Path -LiteralPath 'icon.png' -PathType Leaf
    if ($PreIcon -and ($ReleaseTag -or $icon)) {
        throw 'Pre-icon validation applies only to an untagged candidate without an icon.'
    }
    if ($ReleaseTag) {
        & "$PSScriptRoot/Test-ReleaseState.ps1" -Tag $ReleaseTag -PackageId $metadata.Properties.PackageId -Version $version
    }
    if (!$PreIcon -and !$icon) { throw 'A release-equivalent package requires the repository-root icon.png.' }

    $ignoreChecks = @('.vs/solution/db', '.idea/workspace.xml', '.vscode/settings.json',
        'src/ide.csproj.user', 'src/ide.userprefs', 'example.suo', 'TestResults/result.trx',
        'example.nupkg', 'out/example.snupkg', 'out/coverage.cobertura.xml')
    foreach ($path in $ignoreChecks) { git check-ignore $path | Out-Null }

    $PSNativeCommandUseErrorActionPreference = $false
    try {
        git check-ignore --no-index --quiet -- README.md
        if ($LASTEXITCODE -ne 1) { throw 'Tracked source must not match an ignore rule.' }
    }
    finally { $PSNativeCommandUseErrorActionPreference = $true }

    dotnet restore $solution --locked-mode --configfile NuGet.config --no-http-cache -p:Configuration=Release -p:NuGetAuditMode=all
    dotnet build $solution -c Release --no-restore
    dotnet format whitespace $solution --verify-no-changes --no-restore
    dotnet test $solution -c Release --no-build --no-restore

    & "$PSScriptRoot/Pack-Checked.ps1" -Version $version -PreIcon:$PreIcon -Finalized:([bool]$ReleaseTag) -ConsumerFramework $ConsumerFramework
}
finally { Pop-Location }
