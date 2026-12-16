param([Parameter(Mandatory)][string] $Readme, [Parameter(Mandatory)][string] $Version,
    [switch] $Finalized)

$versionPattern = [regex]::Escape($Version)
$install = "(?m)^[ \t]*dotnet add package KeelMatrix\.IcapResMod --version $versionPattern[ \t]*\r?$"
if ([regex]::Matches($Readme, $install).Count -ne 1) {
    throw 'The README must contain exactly one install command for the exact package version.'
}
$packageCommands = [regex]::Matches($Readme, '(?mi)^[ \t]*dotnet add package KeelMatrix\.IcapResMod(?=\s|$)')
if ($packageCommands.Count -ne 1) { throw 'The README contains conflicting package installation commands.' }

if ($Finalized) {
    if ($Readme -match '(?im)Status[-: ]+Unreleased|currently under active development|not yet (?:been )?(?:published|released)|package is not available at this time|^\s*#{1,6}\s+.*\b(?:coming soon|pending|unreleased|planned|TBD)\b' -or
        [regex]::Matches($Readme, '(?m)^## Install[ \t]*\r?$').Count -ne 1) {
        throw 'Finalize the first-release README with an Install heading and remove pending release markers.'
    }
}
