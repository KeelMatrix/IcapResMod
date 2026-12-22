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

function Assert-Outcome([string] $Name, [bool] $Pass, [scriptblock] $Run, [string] $ExpectedError) {
    $failure = $null
    try { & $Run | Out-Null }
    catch { $failure = $_ }
    if ($Pass -and $failure) { throw $failure }
    if (!$Pass -and !$failure) { throw "The guard accepted $Name." }
    if (!$Pass -and $ExpectedError -and $failure.Exception.Message -cnotlike $ExpectedError) { throw $failure }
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
    $command = "dotnet add package $id --version $version"
    $shellExample = "~~~bash`n$command`n~~~"
    $readme = "## Install`n`n$shellExample"
    $heading = "## [$version] - 2026-01-01"
    $title = "# Changelog`n`n"
    $purpose = 'This changelog records user-facing changes to KeelMatrix.IcapResMod.'
    $intro = "$title$purpose`n`n"
    $added = "$title$heading`n`n### Added`n`n"
    $bullet = '- Added RESPMOD streaming.'
    $final = "$added$bullet"
    $withIntro = "$intro## [Unreleased]`n`n$heading`n`n### Added`n`n$bullet"
    $fencedBullet = "$added~~~markdown`n$bullet`n~~~"
    $cases = @(
        @{ Name = 'finalized release'; Pass = $true }
        @{ Name = 'CRLF and horizontal whitespace'; Changelog = ($final.Replace('### Added', "###`tAdded ###`t").Replace("`n", "  `r`n") + "`r`n* Supports OPTIONS."); Pass = $true }
        @{ Name = 'empty Unreleased heading'; Changelog = $final.Replace($heading, "## [Unreleased]`n`n$heading"); Pass = $true }
        @{ Name = 'visible purpose and finalized release'; Changelog = $withIntro; Pass = $true }
        @{ Name = 'purpose after Unreleased'; Changelog = $withIntro.Replace("$title$purpose`n`n## [Unreleased]", "$title## [Unreleased]`n`n$purpose") }
        @{ Name = 'second purpose line'; Changelog = $withIntro.Replace($purpose, "$purpose`nSecond introduction.") }
        @{ Name = 'purpose opens an HTML comment'; Changelog = $withIntro.Replace($purpose, "$purpose <!--") }
        @{ Name = 'impossible date after purpose'; Changelog = $withIntro.Replace('2026-01-01', '2026-02-30') }
        @{ Name = 'duplicate version after purpose'; Changelog = "$withIntro`n`n$heading`n`n### Added`n`n$bullet" }
        @{ Name = 'fenced version after purpose'; Changelog = $withIntro.Replace($heading, "~~~markdown`n$heading") + "`n~~~" }
        @{ Name = 'draft bullet after purpose'; Changelog = $withIntro.Replace($bullet, '- Publication is pending.') }
        @{ Name = 'later release with first release in history'; Version = '0.1.1'; Pass = $true
           Changelog = "$title## [0.1.1] - 2026-02-01`n`n### Fixed`n`n- Fixed service discovery.`n`n$heading`n`n### Added`n`n$bullet"
           Root = $readme.Replace($version, '0.1.1'); Packed = $readme.Replace($version, '0.1.1') }
        @{ Name = 'nonempty Unreleased heading'; Changelog = $final.Replace($heading, "## [Unreleased]`n`n$bullet`n`n$heading") }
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
        @{ Name = 'empty Added bullet'; Changelog = "$added- `t" }
        @{ Name = 'notes outside Added'; Changelog = "$title$heading`n`n$bullet`n`n### Added" }
        @{ Name = 'notes in another version'; Changelog = "$added`n## [0.0.9] - 2025-01-01`n`n### Added`n`n$bullet" }
        @{ Name = 'category in another version'; Changelog = "$title$heading`n`n## [0.0.9] - 2025-01-01`n`n### Added`n`n$bullet" }
        @{ Name = 'fenced sole category'; Changelog = "$title$heading`n`n~~~markdown`n### Added`n~~~`n`n$bullet" }
        @{ Name = 'fenced sole bullet'; Changelog = $fencedBullet }
        @{ Name = 'code-indented sole bullet'; Changelog = "$added    $bullet" }
        @{ Name = 'tab-indented sole bullet'; Changelog = "$added`t$bullet" }
        @{ Name = 'mixed-indented sole bullet'; Changelog = "$added `t$bullet" }
        @{ Name = 'quoted sole bullet'; Changelog = "$added> $bullet" }
        @{ Name = 'list-nested sole bullet'; Changelog = "$added- `n  $bullet" }
        @{ Name = 'list item with only a nested ordered list'; Changelog = "$added- 1. Entry" }
        @{ Name = 'list item with only a nested fence'; Changelog = "$added- ~~~markdown`n  $bullet`n  ~~~" }
        @{ Name = 'list-nested version'; Changelog = "$title- Example`n  $heading`n  ### Added`n  $bullet" }
        @{ Name = 'quoted version'; Changelog = "$title> $heading`n> ### Added`n> $bullet" }
        @{ Name = 'HTML comment wrapping the version'; Changelog = "$title<!--`n`n$heading`n`n### Added`n`n$bullet`n-->" }
        @{ Name = 'HTML block as a list item'; Changelog = "$added- <!--" }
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
    )
    $notes = "$heading`n`n### Added`n`n$bullet"
    $cases += @(
        @{ Name = 'backtick-fenced sole entry'; Changelog = $title + '```markdown' + "`n$notes`n" + '```' }
        @{ Name = 'tilde-fenced sole entry with indentation and trailing whitespace'; Changelog = "$title   ~~~~ markdown`n$notes`n  ~~~~~ `t" }
        @{ Name = 'unclosed fence with a short closing delimiter'; Changelog = "$title~~~~`n~~~`n$notes" }
        @{ Name = 'unclosed fence with a different closing delimiter'; Changelog = "$title~~~`n" + '```' + "`n$notes" }
        @{ Name = 'unclosed fence with trailing closing text'; Changelog = "$title~~~`n~~~ example`n$notes" }
        @{ Name = 'tab-indented fence'; Changelog = "$title`t~~~`n`t$heading`n`t### Added`n`t$bullet`n`t~~~" }
    )
    foreach ($case in $cases) {
        Set-Content -LiteralPath (Join-Path $fixture 'CHANGELOG.md') ($case.Changelog ?? $final)
        Set-Content -LiteralPath (Join-Path $fixture 'README.md') ($case.Root ?? $readme)
        Set-Content -LiteralPath $packageReadme ($case.Packed ?? $readme)
        $caseVersion = $case.Version ?? $version
        Assert-Outcome $case.Name ([bool]$case.Pass) {
            & $releaseGuard -Tag ($case.Tag ?? "v$caseVersion") -PackageId $id -Version $caseVersion
        }
    }

    $changelog = Join-Path $fixture 'CHANGELOG.md'
    $rootReadme = Join-Path $fixture 'README.md'
    $markdownFence = '````'
    $shortFence = '```'
    $closedComment = "<!-- Hidden editorial note`n## Example`n-->"
    $readmeCases = @(
        @{ Name = 'visible Bash install followed by an example'; Readme = $readme.Replace('~~~', $shortFence) + "`n`n$shortFence" + "csharp`nusing $id;`n$shortFence"; Pass = $true }
        @{ Name = 'visible install after comments and fences'; Readme = "$closedComment`n`n$markdownFence" + "text`n<!--`n$shortFence`n$markdownFence`n`n$readme"; Pass = $true }
        @{ Name = 'visible install with prose and CRLF'; Readme = ("## Install  `n`nAdd the package to your project.`n`n~~~bash  `n$command `t`n~~~~ `t").Replace("`n", "`r`n"); Pass = $true }
        @{ Name = 'commented install section'; Readme = "<!--`n$readme`n-->" }
        @{ Name = 'install heading in a comment'; Readme = "<!--`n## Install`n-->`n`n$shellExample" }
        @{ Name = 'install command in a comment'; Readme = "## Install`n`n<!--`n$shellExample`n-->" }
        @{ Name = 'unclosed comment'; Readme = "<!--`n`n$readme" }
        @{ Name = 'outer backtick example'; Readme = "$markdownFence" + "markdown`n$readme`n$markdownFence" }
        @{ Name = 'outer tilde example'; Readme = "   ~~~~ markdown`n$readme`n  ~~~~~ `t" }
        @{ Name = 'short outer fence close'; Readme = "$markdownFence`n$shortFence`n$readme" }
        @{ Name = 'wrong outer fence delimiter'; Readme = "$markdownFence`n~~~~`n$readme" }
        @{ Name = 'outer fence close with text'; Readme = "~~~~`n~~~~ text`n$readme" }
        @{ Name = 'quoted install'; Readme = ($readme -replace '(?m)^', '> ') }
        @{ Name = 'list-nested install'; Readme = "- Example`n`n" + ($readme -replace '(?m)^', '  ') }
        @{ Name = 'install under hidden HTML'; Readme = "<div hidden>`n`n$readme`n`n</div>" }
        @{ Name = 'markup appended to a comment'; Readme = "<!-- note --><div hidden>`n`n$readme" }
        @{ Name = 'command after later section heading'; Readme = "## Install`n`nSee below.`n`n## Example`n`n$shellExample" }
        @{ Name = 'command before install section'; Readme = "$shellExample`n`n## Install" }
        @{ Name = 'duplicate install section'; Readme = "$readme`n`n## Install" }
        @{ Name = 'unfenced command'; Readme = "## Install`n`n$command" }
        @{ Name = 'indented code command'; Readme = "## Install`n`n    $command" }
        @{ Name = 'non-shell code command'; Readme = $readme.Replace('~~~bash', '~~~text') }
        @{ Name = 'unclosed shell example'; Readme = $readme.Substring(0, $readme.Length - 3) }
        @{ Name = 'command block with another command'; Readme = $readme.Replace($command, "$command`ndotnet restore") }
        @{ Name = 'prefix version'; Readme = $readme.Replace($version, '0.1.01') }
        @{ Name = 'prerelease version'; Readme = $readme.Replace($version, '0.1.0-rc') }
        @{ Name = 'wrong package'; Readme = $readme.Replace($id, 'Other.Package') }
        @{ Name = 'conflicting version in a later example'; Readme = "$readme`n`n## Example`n`n$($shellExample.Replace($version, '0.1.1'))" }
        @{ Name = 'pending install heading'; Readme = $readme.Replace('## Install', '## Install (Pending)') }
        @{ Name = 'coming-soon install heading'; Readme = $readme.Replace('## Install', '## Installation (Coming Soon)') }
        @{ Name = 'unreleased badge'; Readme = "![](https://img.shields.io/badge/Status-Unreleased-yellow)`n`n$readme" }
        @{ Name = 'unreleased admonition'; Readme = "> [!IMPORTANT]`n> This package is currently under active development.`n`n$readme" }
    )
    Set-Content -LiteralPath $changelog $withIntro
    foreach ($case in $readmeCases) {
        foreach ($path in $rootReadme, $packageReadme) {
            Set-Content -LiteralPath $rootReadme $readme
            Set-Content -LiteralPath $packageReadme $readme
            Set-Content -LiteralPath $path $case.Readme
            $name = "$($case.Name) ($([IO.Path]::GetRelativePath($fixture, $path)))"
            Assert-Outcome $name ([bool]$case.Pass) {
                & $releaseGuard -Tag "v$version" -PackageId $id -Version $version
            } 'The README*'
        }
    }

    Set-Content -LiteralPath (Join-Path $fixture 'README.md') $readme
    Set-Content -LiteralPath $packageReadme $readme
    foreach ($marker in 'now', 'no longer', 'previously', 'formerly', 'used to', 'fixed', 'fixes',
            'corrected', 'resolved', 'addressed', 'this removes', 'this fixes', 'changed from') {
        foreach ($form in $marker, $marker.ToUpperInvariant()) {
            Set-Content -LiteralPath $changelog "$final`n- The service $form supports previews."
            Assert-Outcome "first-release marker ($form)" $false {
                & $releaseGuard -Tag "v$version" -PackageId $id -Version $version
            }
        }
    }

    # The tag workflow calls this entry point. Mock only version evaluation and ensure the
    # first-release failure reaches the caller before pack or even the strict icon check.
    & {
        function dotnet {
            if ($args[0] -cne 'msbuild' -or $args[-1] -cne '-getProperty:PackageId,PackageVersion') {
                throw 'Unexpected dotnet command in release validation fixture.'
            }
            @{ Properties = @{ PackageId = $id; PackageVersion = $version } } | ConvertTo-Json -Compress
        }
        $validate = Join-Path $testScripts.FullName 'validate.ps1'
        foreach ($case in @(
                @{ Notes = $fencedBullet; Error = 'The changelog supports only*' }
                @{ Notes = "$final`n- Support now includes previews."; Error = 'The first release entry must describe*' }
                @{ Notes = $withIntro; Root = "<!--`n$readme`n-->"; Error = 'The README must have one visible Install section*' }
                @{ Notes = $withIntro; Packed = "## Install`n`n## Example`n`n$shellExample"; Error = 'The README must have one visible Install section*' }
                @{ Notes = $withIntro; Error = 'A release-equivalent package requires*' })) {
            Set-Content -LiteralPath $changelog $case.Notes
            Set-Content -LiteralPath $rootReadme ($case.Root ?? $readme)
            Set-Content -LiteralPath $packageReadme ($case.Packed ?? $readme)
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
    $pair = New-Item -ItemType Directory -Path (Join-Path $fixture 'artifacts/pre-icon') -Force
    $symbolFile = "$id.$PackageVersion.snupkg"
    Copy-Item -LiteralPath (Join-Path $feed "$id.$PackageVersion.nupkg"),
        (Join-Path $feed $symbolFile) -Destination $pair.FullName
    $symbolPath = Join-Path $pair.FullName $symbolFile
    Assert-Outcome 'coherent package and symbol pair' $true {
        & $guard -PackageDirectory $pair.FullName -Version $PackageVersion -PreIcon:$PreIcon -Finalized:$Finalized
    }

    # Vary each record independently. Exercise the same catalog check in both
    # packaging modes without changing any files in the source tree.
    $repo = Split-Path $PSScriptRoot
    $catalog = Join-Path $PSScriptRoot 'Test-PackageCatalog.ps1'
    $manifestPath = Join-Path $fixture 'keelmatrix.website.json'
    $manifest = [IO.File]::ReadAllText((Join-Path $repo 'keelmatrix.website.json'))
    $url = 'https://github.com/KeelMatrix/IcapResMod'
    $tags = 'keelmatrix-public-product;keelmatrix-primary'
    $record = "<metadata><id>$id</id><projectUrl>$url</projectUrl><repository type='git' url='$url'/><tags>$tags</tags></metadata>"
    foreach ($case in (& "$PSScriptRoot/Get-CatalogTestCases.ps1")) {
        $project = @{ PackageId = $id; PackageProjectUrl = $url; RepositoryUrl = $url; RepositoryType = 'git'; PackageTags = $tags }
        $package = ([xml]$record).metadata
        $symbols = ([xml]$record).metadata
        [IO.File]::WriteAllText($manifestPath, ($case.Manifest ?? $manifest))
        if ($case.Source -eq 'project') {
            $project[$case.Property] = $case.Value
        }
        if ($case.Source -in 'package', 'symbols') {
            $metadata = if ($case.Source -eq 'package') { $package } else { $symbols }
            switch ($case.Property) {
                'PackageId' { $metadata.id = $case.Value }
                'PackageProjectUrl' { $metadata.projectUrl = $case.Value }
                'RepositoryUrl' { $metadata.repository.url = $case.Value }
                'RepositoryType' { $metadata.repository.type = $case.Value }
                'PackageTags' { $metadata.tags = $case.Value }
            }
        }
        Assert-Outcome "catalog $($case.Name)" ([bool]$case.Pass) {
            & $catalog -Id $id -ManifestPath $manifestPath -Project $project -Package $package -Symbols $symbols
        } $case.Error
    }

    if ($PreIcon) {
        # Exercise the actual archive inspector with matching project and
        # archived README bytes. Read provenance from the original Git metadata.
        $gitDir = git -C $repo rev-parse --absolute-git-dir
        if ($LASTEXITCODE -ne 0) { throw 'Could not locate the package source Git metadata.' }
        Set-Content -LiteralPath (Join-Path $fixture '.git') "gitdir: $gitDir"
        Copy-Item -LiteralPath (Join-Path $repo 'Directory.Packages.props'),
            (Join-Path $repo 'Directory.Build.props'), (Join-Path $repo 'global.json'),
            (Join-Path $repo 'keelmatrix.website.json') -Destination $fixture
        Copy-Item -LiteralPath (Join-Path $repo "src/$id/$id.csproj"), (Join-Path $repo "src/$id/README.md") `
            -Destination (Split-Path $packageReadme)
        Copy-Item -LiteralPath $guard, $catalog, (Join-Path $PSScriptRoot 'Pack-Checked.ps1') -Destination $testScripts.FullName
        $fixtureGuard = Join-Path $testScripts.FullName 'Test-Package.ps1'
        $packageFile = "$id.$PackageVersion.nupkg"
        $packagePath = Join-Path $pair.FullName $packageFile
        # Reuse the actual pack output, then verify that packaging propagates
        # errors from the manifest, evaluated project and archived metadata.
        $checkPack = {
            function dotnet {
                if ($args[0] -ceq 'pack') { return }
                & (Get-Command dotnet -CommandType Application | Select-Object -First 1) @args
            }
            & (Join-Path $testScripts.FullName 'Pack-Checked.ps1') -Version $PackageVersion -PreIcon
        }
        Set-Content -LiteralPath $manifestPath @'
{"schemaVersion":1,"packages":{"KeelMatrix.IcapResMod":{"visibility":"public-product","role":"component","role":"primary"}}}
'@
        Assert-Outcome 'pack rejects duplicate manifest fields' $false $checkPack 'Invalid keelmatrix.website.json.*'
        [IO.File]::WriteAllText($manifestPath, $manifest)

        $targets = Join-Path $fixture 'Directory.Build.targets'
        Set-Content -LiteralPath $targets @'
<Project>
  <PropertyGroup Condition="'$(Configuration)' == 'Release'">
    <PackageTags>$(PackageTags);keelmatrix-internal-package</PackageTags>
  </PropertyGroup>
</Project>
'@
        Assert-Outcome 'pack rejects conflicting Release project tags' $false $checkPack 'Invalid catalog tags in project.*'
        Remove-Item -LiteralPath $targets

        Edit-ZipEntry $packagePath "$id.nuspec" {
            param([byte[]] $Bytes)
            $text = [Text.Encoding]::UTF8.GetString($Bytes)
            [Text.Encoding]::UTF8.GetBytes($text.Replace('</tags>', ' keelmatrix-component</tags>'))
        }
        Assert-Outcome 'pack rejects conflicting catalog tags' $false $checkPack 'Invalid catalog tags in package.*'

        foreach ($case in $readmeCases) {
            Copy-Item -LiteralPath (Join-Path $feed $packageFile) -Destination $packagePath -Force
            $fixtureReadme = $case.Readme.Replace($version, $PackageVersion)
            Set-Content -LiteralPath $packageReadme $fixtureReadme -NoNewline
            Edit-ZipEntry $packagePath 'README.md' { [Text.Encoding]::UTF8.GetBytes($fixtureReadme) }
            Assert-Outcome "$($case.Name) (archived README)" ([bool]$case.Pass) {
                & $fixtureGuard -PackageDirectory $pair.FullName -Version $PackageVersion -PreIcon -Finalized
            } 'The README*'
        }
        Copy-Item -LiteralPath (Join-Path $feed $packageFile) -Destination $packagePath -Force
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
