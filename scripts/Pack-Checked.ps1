[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Version,
    [switch] $PreIcon,
    [switch] $Finalized,
    [ValidateSet('net10.0', 'net11.0')][string] $ConsumerFramework = 'net10.0'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location -LiteralPath (Split-Path $PSScriptRoot)
try {
    $icon = Test-Path -LiteralPath 'icon.png' -PathType Leaf
    if ($PreIcon -eq $icon) { throw 'Choose strict packaging when the repository icon is present, or pre-icon diagnostics when absent.' }
    $destination = if ($PreIcon) { 'artifacts/pre-icon' } else { 'artifacts/packages' }
    $arguments = @('pack', 'src/KeelMatrix.IcapResMod/KeelMatrix.IcapResMod.csproj',
        '-c', 'Release', '--no-build', '--no-restore', '-o', $destination)
    if ($PreIcon) { $arguments += '-p:PackageIcon=' }

    dotnet @arguments
    & "$PSScriptRoot/Test-Package.ps1" -PackageDirectory $destination -Version $Version -PreIcon:$PreIcon -Finalized:$Finalized
    & "$PSScriptRoot/Test-ReleaseGuards.ps1" -PackageDirectory $destination -PackageVersion $Version -PreIcon:$PreIcon -Finalized:$Finalized
    & "$PSScriptRoot/Test-Consumer.ps1" -PackageDirectory $destination -Version $Version -ConsumerFramework $ConsumerFramework
}
finally { Pop-Location }
