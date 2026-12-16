[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tag, [Parameter(Mandatory)][string] $Version)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
if ($Tag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or $Tag -cne "v$Version") {
    throw 'The release tag must be v followed by the evaluated suffix-free package version.'
}

$content = Get-Content (Join-Path $repo CHANGELOG.md) -Raw
$escapedVersion = [regex]::Escape($Version)
$entries = [regex]::Matches($content, '(?m)^## \[([^\]]+)\](?: - ([0-9]{4}-[0-9]{2}-[0-9]{2}))?\r?$')
$releaseEntries = @($entries | Where-Object { $_.Groups[1].Value -cne 'Unreleased' })
if ($releaseEntries.Count -eq 0 -or $releaseEntries[0].Groups[1].Value -cne $Version -or
    ([regex]::Matches($content, "(?m)^## \[$escapedVersion\](?: - .*)?\r?$")).Count -ne 1) {
    throw 'The changelog must have one topmost dated entry for the tagged version.'
}

$date = [datetime]::MinValue
if (![datetime]::TryParseExact($releaseEntries[0].Groups[2].Value, 'yyyy-MM-dd',
        [cultureinfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref] $date) -or
    $date -gt [datetime]::UtcNow.Date) {
    throw 'The changelog release date must be a valid date on or before today.'
}

$next = [regex]::Match($content.Substring($releaseEntries[0].Index + $releaseEntries[0].Length), '(?m)^## ')
$body = $content.Substring($releaseEntries[0].Index + $releaseEntries[0].Length)
if ($next.Success) { $body = $body.Substring(0, $next.Index) }
if ($body -notmatch '(?m)^- \S') { throw 'The release entry must contain change notes.' }
if ($entries[0].Groups[1].Value -ceq 'Unreleased' -and
    $content.Substring($entries[0].Index + $entries[0].Length,
        $releaseEntries[0].Index - $entries[0].Index - $entries[0].Length).Trim()) {
    throw 'Move the unreleased changes into the dated entry before publishing.'
}

$readme = Get-Content (Join-Path $repo README.md) -Raw
if ($readme -match 'Status-Unreleased|Installation \(Coming Soon\)|currently under active development' -or
    !$readme.Contains("dotnet add package KeelMatrix.IcapResMod --version $Version")) {
    throw 'Finalize the first-release README and verify its install command.'
}
