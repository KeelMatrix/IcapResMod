[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tag, [Parameter(Mandatory)][string] $Version)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
if ($Tag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or $Tag -cne "v$Version") {
    throw 'The release tag must be v followed by the evaluated suffix-free package version.'
}

$content = Get-Content -LiteralPath (Join-Path $repo CHANGELOG.md) -Raw
$sections = [regex]::Matches($content, '(?m)^ {0,3}##[ \t]+([^\r\n]+)\r?$')
$release = $null
foreach ($section in $sections) {
    $heading = $section.Groups[1].Value.Trim()
    $offset = $section.Index + $section.Length
    $next = $sections | Where-Object Index -gt $section.Index | Select-Object -First 1
    $end = if ($next) { $next.Index } else { $content.Length }
    $notes = $content.Substring($offset, $end - $offset).Trim()
    if ($heading -ceq '[Unreleased]' -and !$notes -and !$release) { continue }
    if ($heading -cnotmatch '^\[((?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*))\] - (\d{4}-\d{2}-\d{2})$') {
        throw 'Changelog release headings must identify a version and an exact release date.'
    }
    $sectionVersion = $Matches[1]
    if (!$release -and $sectionVersion -cne $Version -or $release -and $sectionVersion -ceq $Version) {
        throw 'The changelog must have one topmost dated entry for the tagged version.'
    }
    if ($sectionVersion -cne $Version) { continue }

    $date = [datetime]::MinValue
    if (![datetime]::TryParseExact($Matches[2], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::None, [ref] $date) -or $date -gt [datetime]::UtcNow.Date) {
        throw 'The changelog release date must be a valid date on or before today.'
    }
    if ($notes -notmatch '(?m)^\s*[-*] \S' -or
        $notes -match '(?im)^\s*[-*] (?:planned|pending|to do)\b|\b(?:TBD|unreleased|unpublished|coming soon)\b|\b(?:release|publication) (?:is )?(?:pending|planned)\b|\bplanned for (?:the )?(?:first )?release\b|\bnot yet (?:been )?(?:published|released)\b') {
        throw 'The release entry must contain finalized change notes.'
    }
    $release = $section
}
if (!$release) { throw 'The changelog must identify the dated target release.' }

foreach ($path in 'README.md', 'src/KeelMatrix.IcapResMod/README.md') {
    & "$PSScriptRoot/Test-ReadmeInstall.ps1" -Readme (Get-Content -LiteralPath (Join-Path $repo $path) -Raw) -Version $Version -Finalized
}
