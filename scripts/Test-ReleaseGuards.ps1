[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory)][string] $PackageVersion,
    [switch] $PreIcon,
    [switch] $Finalized
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
$feed = (Resolve-Path -LiteralPath $PackageDirectory).Path
$base = [IO.Path]::GetTempPath()
$scratch = [IO.Directory]::CreateDirectory((Join-Path $base "icap-release-guards-$([guid]::NewGuid().ToString('N'))"))
$version = '0.1.0'
$id = 'KeelMatrix.IcapResMod'

function Assert-Outcome([string] $Name, [bool] $Pass, [scriptblock] $Run) {
    $failure = $null
    try { & $Run | Out-Null }
    catch { $failure = $_ }
    if ($Pass -and $failure) { throw $failure }
    if (!$Pass -and !$failure) { throw "The guard accepted $Name." }
    "Checked $Name"
}

function Edit-ZipEntry([string] $Path, [string] $Entry, [scriptblock] $Edit) {
    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $file = $archive.GetEntry($Entry)
        $read = $file.Open()
        try {
            $content = [IO.MemoryStream]::new()
            $read.CopyTo($content)
            [byte[]] $bytes = $content.ToArray()
            $content.Dispose()
        }
        finally { $read.Dispose() }
        $file.Delete()
        $destination = $archive.CreateEntry($Entry).Open()
        try { $destination.Write([byte[]](& $Edit $bytes)) }
        finally { $destination.Dispose() }
    }
    finally { $archive.Dispose() }
}

try {
    $fixture = $scratch.FullName
    $testScripts = New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-ReleaseState.ps1'),
        (Join-Path $PSScriptRoot 'Test-ReadmeInstall.ps1'),
        (Join-Path $PSScriptRoot 'validate.ps1') -Destination $testScripts.FullName
    $releaseGuard = Join-Path $testScripts.FullName 'Test-ReleaseState.ps1'
    $packageReadme = Join-Path $fixture "src/$id/README.md"
    New-Item -ItemType Directory -Path (Split-Path $packageReadme) -Force | Out-Null
    $readme = "## Install`n`ndotnet add package $id --version $version"
    $heading = "## [$version] - 2026-01-01"
    $final = "# Changelog`n`n$heading`n`n### Added`n`n- Added RESPMOD streaming."
    $cases = @(
        @{ Name = 'finalized release'; Pass = $true }
        @{ Name = 'empty Unreleased heading'; Changelog = $final.Replace($heading, "## [Unreleased]`n`n$heading"); Pass = $true }
        @{ Name = 'wrong tag'; Tag = 'v0.1.1' }
        @{ Name = 'absent release'; Changelog = '# Changelog' }
        @{ Name = 'wrong newest release'; Changelog = $final.Replace('[0.1.0]', '[0.1.1]') }
        @{ Name = 'bad date'; Changelog = $final.Replace('2026-01-01', '2026-02-30') }
        @{ Name = 'future date'; Changelog = $final.Replace('2026-01-01', '2999-01-01') }
        @{ Name = 'duplicate release'; Changelog = "$final`n`n$heading`n`n- Another entry." }
        @{ Name = 'draft heading'; Changelog = $final.Replace($heading, "## Unreleased`n`n- Pending notes.`n`n$heading") }
        @{ Name = 'undated release'; Changelog = $final.Replace($heading, "## [$version]") }
        @{ Name = 'malformed heading'; Changelog = $final.Replace($heading, "## [$version] - Jan 1") }
        @{ Name = 'empty notes'; Changelog = $final.Replace('- Added RESPMOD streaming.', '') }
        @{ Name = 'unpublished notes'; Changelog = $final.Replace('Added RESPMOD streaming.', 'Planned and unpublished.') }
        @{ Name = 'wrong first-release category'; Changelog = $final.Replace('### Added', '### Fixed') }
        @{ Name = 'missing first-release category'; Changelog = $final.Replace('### Added', '') }
        @{ Name = 'code-indented first-release category'; Changelog = $final.Replace('### Added', '    ### Added') }
        @{ Name = 'duplicate Added category'; Changelog = "$final`n`n### Added`n`n- More capabilities." }
        @{ Name = 'second first-release category'; Changelog = "$final`n`n### cHaNgEd ###`n`n- Other behavior." }
        @{ Name = 'nested first-release category'; Changelog = "$final`n`n#### Security`n`n- Other behavior." }
        @{ Name = 'setext first-release category'; Changelog = "$final`n`nSecurity`n--------`n`n- Other behavior." }
        @{ Name = 'HTML first-release category'; Changelog = "$final`n`n<h3>Security</h3>`n`n- Other behavior." }
        @{ Name = 'matching substrings are allowed'; Changelog = "$final`n- Supports known lengths and name resolution."; Pass = $true }
        @{ Name = 'pending root install'; Root = $readme.Replace('## Install', '## Install (Pending)') }
        @{ Name = 'coming-soon packed install'; Packed = $readme.Replace('## Install', '## Installation (Coming Soon)') }
        @{ Name = 'prefix version'; Root = $readme.Replace($version, '0.1.01') }
        @{ Name = 'prerelease version'; Packed = $readme.Replace($version, '0.1.0-rc') }
        @{ Name = 'other package'; Packed = $readme.Replace($id, 'Another.Package') }
        @{ Name = 'conflicting install commands'; Root = "$readme`n$($readme.Replace($version, '0.1.1'))" }
    )
    foreach ($case in $cases) {
        Set-Content -LiteralPath (Join-Path $fixture 'CHANGELOG.md') ($case.Changelog ?? $final)
        Set-Content -LiteralPath (Join-Path $fixture 'README.md') ($case.Root ?? $readme)
        Set-Content -LiteralPath $packageReadme ($case.Packed ?? $readme)
        Assert-Outcome $case.Name ([bool]$case.Pass) { & $releaseGuard -Tag ($case.Tag ?? "v$version") -Version $version }
    }

    $changelog = Join-Path $fixture 'CHANGELOG.md'
    Set-Content -LiteralPath (Join-Path $fixture 'README.md') $readme
    Set-Content -LiteralPath $packageReadme $readme
    foreach ($marker in 'now', 'no longer', 'previously', 'formerly', 'used to', 'fixed', 'fixes',
            'corrected', 'resolved', 'addressed', 'this removes', 'this fixes', 'changed from') {
        foreach ($form in $marker, $marker.ToUpperInvariant()) {
            Set-Content -LiteralPath $changelog "$final`n- The service $form supports previews."
            Assert-Outcome "first-release marker ($form)" $false { & $releaseGuard -Tag "v$version" -Version $version }
        }
    }

    # The tag workflow calls this entry point. Mock only version evaluation and ensure the
    # first-release failure reaches the caller before pack or even the strict icon check.
    & {
        function dotnet {
            if ($args[0] -cne 'msbuild' -or ($args[-2..-1] -join '') -cne '-getProperty:PackageVersion') {
                throw 'Unexpected dotnet command in release validation fixture.'
            }
            $version
        }
        $validate = Join-Path $testScripts.FullName 'validate.ps1'
        foreach ($case in @(
                @{ Notes = "$final`n- Support now includes previews."; Error = 'The first release entry must describe*' }
                @{ Notes = $final; Error = 'A release-equivalent package requires*' })) {
            Set-Content -LiteralPath $changelog $case.Notes
            try { & $validate -ReleaseTag "v$version" }
            catch {
                if ($_.Exception.Message -cnotlike $case.Error) { throw }
                "Checked release validation stops with $($_.Exception.Message)"
                continue
            }
            throw 'Release validation should have stopped before building.'
        }
    }

    $guard = Join-Path $PSScriptRoot 'Test-Package.ps1'
    $pair = New-Item -ItemType Directory -Path (Join-Path $fixture 'pair')
    $symbolFile = "$id.$PackageVersion.snupkg"
    Copy-Item -LiteralPath (Join-Path $feed "$id.$PackageVersion.nupkg"),
        (Join-Path $feed $symbolFile) -Destination $pair.FullName
    $symbolPath = Join-Path $pair.FullName $symbolFile
    Assert-Outcome 'coherent package and symbol pair' $true {
        & $guard -PackageDirectory $pair.FullName -Version $PackageVersion -PreIcon:$PreIcon -Finalized:$Finalized
    }
    foreach ($change in @(
            @{ From = "<id>$id</id>"; To = '<id>Another.Package</id>' }
            @{ From = "<version>$PackageVersion</version>"; To = '<version>999.0.0</version>' }
            @{ From = 'SymbolsPackage'; To = 'Dependency' }
            @{ From = 'type="git"'; To = 'type="other"' }
            @{ From = ' commit="[^"]+"'; To = '' })) {
        Copy-Item -LiteralPath (Join-Path $feed $symbolFile) -Destination $symbolPath -Force
        Edit-ZipEntry $symbolPath "$id.nuspec" {
            param([byte[]] $Bytes)
            $text = [Text.Encoding]::UTF8.GetString($Bytes)
            [Text.Encoding]::UTF8.GetBytes(($text -replace $change.From, $change.To))
        }
        Assert-Outcome "mismatched symbol metadata ($($change.From))" $false {
            & $guard -PackageDirectory $pair.FullName -Version $PackageVersion -PreIcon:$PreIcon -Finalized:$Finalized
        }
    }
    Copy-Item -LiteralPath (Join-Path $feed $symbolFile) -Destination $symbolPath -Force
    Edit-ZipEntry $symbolPath "lib/net8.0/$id.pdb" {
        param([byte[]] $Bytes)
        # Change a byte beyond the metadata header while leaving the recorded PDB ID intact.
        $Bytes[-1] = $Bytes[-1] -bxor 1
        $Bytes
    }
    Assert-Outcome 'PDB changed without changing its recorded identity' $false {
        & $guard -PackageDirectory $pair.FullName -Version $PackageVersion -PreIcon:$PreIcon -Finalized:$Finalized
    }
}
finally {
    $root = [IO.Path]::GetFullPath($base).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($scratch.Parent.FullName -ne $root -or $scratch.Name -notmatch '^icap-release-guards-[0-9a-f]{32}$') {
        throw "Unexpected fixture directory: $($scratch.FullName)"
    }
    Remove-Item -LiteralPath $scratch.FullName -Recurse -Force
}
