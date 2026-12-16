[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tag, [Parameter(Mandatory)][string] $PackageId,
    [Parameter(Mandatory)][string] $Version)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
if ($Tag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or $Tag -cne "v$Version") {
    throw 'The release tag must be v followed by the evaluated suffix-free package version.'
}

# Allow one top-level prose line after the title. The release notes use
# column-zero ATX headings and single-line prose bullets. Other lines can introduce Markdown block
# contexts (fences, HTML, lists, quotes, indented code) and fail closed.
$firstPublicVersion = '0.1.0'
$title = $false
$purpose = $false
$entry = ''
$targetFound = $false
$targetHasAdded = $false
$targetHasChange = $false
foreach ($line in Get-Content -LiteralPath (Join-Path $repo CHANGELOG.md)) {
    if ($line -cmatch '^[ \t]*$') { continue }
    if (!$title) {
        if ($line -cnotmatch '^# Changelog[ \t]*$') { throw 'The changelog must begin with # Changelog.' }
        $title = $true
        continue
    }
    if (!$purpose -and !$entry -and $line -cmatch '^\p{L}[^<>\p{Cc}]*[ \t]*$') {
        $purpose = $true
        continue
    }
    if (!$entry -and $line -cmatch '^##[ \t]+\[Unreleased\][ \t]*$') {
        $entry = 'Unreleased'
        continue
    }
    if ($line -cmatch '^##[ \t]+\[((?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*))\] - (\d{4}-\d{2}-\d{2})[ \t]*$') {
        $entry = $Matches[1]
        if ((!$targetFound -and $entry -cne $Version) -or ($targetFound -and $entry -ceq $Version)) {
            throw 'The changelog must have one topmost dated entry for the tagged version.'
        }
        if (!$targetFound) {
            $date = [datetime]::MinValue
            if (![datetime]::TryParseExact($Matches[2], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture,
                    [Globalization.DateTimeStyles]::None, [ref] $date) -or $date -gt [datetime]::UtcNow.Date) {
                throw 'The changelog release date must be a valid date on or before today.'
            }
            $targetFound = $true
        }
        continue
    }
    if (!$targetFound) { throw 'Only a purpose line and an empty Unreleased section may precede the dated target release.' }

    $isCategory = $line -cmatch '^###[ \t]+([A-Za-z]+(?: [A-Za-z]+)*)(?:[ \t]+#+)?[ \t]*$'
    $category = if ($isCategory) { $Matches[1] }
    # A prose bullet begins with a letter or number. A nested ordered-list marker
    # also begins with a number, so exclude it explicitly.
    $isChange = $line -cmatch '^[-*] (?![0-9]{1,9}[.)](?:[ \t]|$))[\p{L}\p{N}]'
    if (!$isCategory -and !$isChange) {
        throw 'The changelog supports only unindented release headings, category headings and single-line prose bullets.'
    }
    if ($entry -cne $Version) { continue }

    if ($line -match '^[-*] (?:planned|pending|to do)\b|\b(?:TBD|unreleased|unpublished|coming soon)\b|\b(?:release|publication) (?:is )?(?:pending|planned)\b|\bplanned for (?:the )?(?:first )?release\b|\bnot yet (?:been )?(?:published|released)\b') {
        throw 'The release entry must contain finalized change notes.'
    }
    if ($Version -ceq $firstPublicVersion) {
        if (($isCategory -and ($targetHasAdded -or $category -cne 'Added')) -or
            ($isChange -and !$targetHasAdded)) {
            throw 'The first release entry must contain only one Added section.'
        }
        if ($isCategory) { $targetHasAdded = $true }
        if ($line -match '\b(?:now|no\s+longer|previously|formerly|used\s+to|fixed|fixes|corrected|resolved|addressed|this\s+removes|changed\s+from)\b') {
            throw 'The first release entry must describe the initial product without remediation history.'
        }
    }
    if ($isChange) { $targetHasChange = $true }
}
if (!$targetFound) { throw 'The changelog must identify the dated target release.' }
if (!$targetHasChange) { throw 'The dated target release must contain a change bullet.' }

foreach ($path in 'README.md', "src/$PackageId/README.md") {
    $readme = Get-Content -LiteralPath (Join-Path $repo $path) -Raw
    & "$PSScriptRoot/Test-ReadmeInstall.ps1" -Readme $readme -PackageId $PackageId -Version $Version -Finalized
}
