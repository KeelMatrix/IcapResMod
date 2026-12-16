[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory)][string] $Version,
    [switch] $PreIcon,
    [switch] $Finalized
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$id = 'KeelMatrix.IcapResMod'
$package = Join-Path $PackageDirectory "$id.$Version.nupkg"
$symbols = Join-Path $PackageDirectory "$id.$Version.snupkg"
$expectedFiles = @("$id.$Version.nupkg", "$id.$Version.snupkg")
$foundFiles = @(Get-ChildItem -LiteralPath $PackageDirectory -File | ForEach-Object Name)
if (Compare-Object $expectedFiles $foundFiles -CaseSensitive) {
    throw 'The package output must contain exactly one expected package and its symbol package.'
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.Reflection.Metadata

function Assert-Entries($Archive, [string[]] $Expected) {
    $paths = @($Archive.Entries | ForEach-Object FullName |
        Where-Object { $_ -cnotmatch '^package/services/metadata/core-properties/(nuget|[0-9a-f]{32})\.psmdcp$' })
    if ($Archive.Entries.Count -ne ($paths.Count + 1) -or
        (Compare-Object $Expected $paths -CaseSensitive)) {
        throw "Unexpected package paths: $($Archive.Entries.FullName -join ', ')"
    }
}

function Read-ArchiveEntry($Archive, [string] $Name) {
    $entry = $Archive.GetEntry($Name)
    if ($null -eq $entry) { throw "Missing archive entry $Name." }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() }
    finally { $reader.Dispose() }
}

$common = @('[Content_Types].xml', '_rels/.rels', "$id.nuspec")
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $expected = $common + @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md',
        "lib/net8.0/$id.dll", "lib/net8.0/$id.xml")
    if (!$PreIcon) { $expected += 'icon.png' }
    Assert-Entries $archive $expected

    [xml] $nuspec = Read-ArchiveEntry $archive "$id.nuspec"
    $metadata = $nuspec.package.metadata
    $url = 'https://github.com/KeelMatrix/IcapResMod'
    $sha = git -C $repo rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the source commit.' }
    if ($metadata.id -cne $id -or $metadata.version -cne $Version -or
        $metadata.authors -cne 'KeelMatrix' -or $metadata.license.type -cne 'expression' -or
        $metadata.license.'#text' -cne 'MIT' -or $metadata.readme -cne 'README.md' -or
        $metadata.projectUrl -cne $url -or $metadata.repository.url -cne $url -or
        $metadata.repository.type -cne 'git' -or $metadata.repository.commit -cne $sha -or
        ($metadata.packageTypes -and $metadata.packageTypes.packageType.name -cne 'Dependency')) {
        throw 'The nuspec identity, source provenance or license does not match the project.'
    }
    $manifest = Get-Content (Join-Path $repo 'keelmatrix.website.json') -Raw | ConvertFrom-Json -AsHashtable
    $tags = $metadata.tags -split '[;\s]+'
    if ($manifest.schemaVersion -ne 1 -or $manifest.packages.Count -ne 1 -or
        $manifest.packages[$id].visibility -cne 'public-product' -or $manifest.packages[$id].role -cne 'primary' -or
        $tags -cnotcontains 'keelmatrix-public-product' -or $tags -cnotcontains 'keelmatrix-primary') {
        throw 'Package classification and nuspec tags disagree.'
    }

    [xml] $centralVersions = Get-Content -LiteralPath (Join-Path $repo 'Directory.Packages.props') -Raw
    $telemetry = @($centralVersions.Project.ItemGroup.PackageVersion |
        Where-Object Include -ceq 'KeelMatrix.Telemetry')
    if ($telemetry.Count -ne 1 -or $telemetry[0].Version -cnotmatch '^\[(\d+\.\d+\.\d+)\]$') {
        throw 'The repository must declare one exact Telemetry dependency.'
    }
    $telemetryVersion = [regex]::Escape($Matches[1])
    $groups = @($metadata.dependencies.group)
    $dependency = @($groups[0].dependency)
    if ($groups.Count -ne 1 -or $groups[0].targetFramework -cne 'net8.0' -or
        $dependency.Count -ne 1 -or $dependency[0].id -cne 'KeelMatrix.Telemetry' -or
        $dependency[0].version -cnotmatch "^\[$telemetryVersion\s*(,\s*$telemetryVersion)?\]$") {
        throw 'The runtime dependency graph differs from the net8.0 package contract.'
    }

    $readme = Read-ArchiveEntry $archive 'README.md'
    $sourceReadme = Get-Content (Join-Path $repo "src/$id/README.md") -Raw
    if ($readme -cne $sourceReadme) { throw 'The package must contain the exact project README.' }
    & "$PSScriptRoot/Test-ReadmeInstall.ps1" -Readme $readme -PackageId $metadata.id -Version $Version -Finalized:$Finalized

    $dll = $archive.GetEntry("lib/net8.0/$id.dll").Open()
    $assemblyBytes = [IO.MemoryStream]::new()
    try {
        $dll.CopyTo($assemblyBytes)
        $assemblyBytes.Position = 0
        $pe = [Reflection.PortableExecutable.PEReader]::new($assemblyBytes)
        try {
            $assemblyMetadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $definition = $assemblyMetadata.GetAssemblyDefinition()
            if ($assemblyMetadata.GetString($definition.Name) -cne $id -or
                $definition.Version -ne [version]"$Version.0") {
                throw 'The packaged assembly identity does not match the package.'
            }
            $debug = $pe.ReadDebugDirectory()
            $codeView = @($debug | Where-Object Type -eq 'CodeView')
            $checksums = @($debug | Where-Object Type -eq 'PdbChecksum')
            if ($codeView.Count -ne 1 -or !$codeView[0].IsPortableCodeView -or $checksums.Count -ne 1) {
                throw 'The packaged assembly must identify one portable PDB and its checksum.'
            }
            $codeViewData = $pe.ReadCodeViewDebugDirectoryData($codeView[0])
            $checksumData = $pe.ReadPdbChecksumDebugDirectoryData($checksums[0])
            $pdbStamp = $codeView[0].Stamp
            if ($codeViewData.Age -ne 1 -or [IO.Path]::GetFileName($codeViewData.Path.Replace('\', '/')) -cne "$id.pdb" -or
                $checksumData.AlgorithmName -cne 'SHA256') {
                throw 'The packaged assembly has unexpected portable PDB metadata.'
            }
        }
        finally { $pe.Dispose() }
    }
    finally { $assemblyBytes.Dispose(); $dll.Dispose() }
    if ($PreIcon) {
        if ($metadata.icon) { throw 'The pre-icon diagnostic archive unexpectedly declares an icon.' }
    }
    else {
        if ($metadata.icon -cne 'icon.png') { throw 'The nuspec must declare icon.png.' }
        $asset = Join-Path $repo 'icon.png'
        $entry = $archive.GetEntry('icon.png')
        $stream = $entry.Open()
        try {
            $actual = Get-FileHash -Algorithm SHA256 -InputStream $stream
            $expectedHash = Get-FileHash -LiteralPath $asset -Algorithm SHA256
            if ($actual.Hash -cne $expectedHash.Hash -or $entry.Length -gt 200KB) {
                throw 'The packed icon differs from the repository icon or exceeds 200 KB.'
            }
        }
        finally { $stream.Dispose() }
        $stream = $entry.Open()
        try {
            $prefix = [byte[]]::new(24)
            $stream.ReadExactly($prefix)
            if ([Convert]::ToHexString($prefix) -cne '89504E470D0A1A0A0000000D494844520000020000000200') {
                throw 'The packed icon must have a PNG header with 512 by 512 dimensions.'
            }
        }
        finally { $stream.Dispose() }
    }
}
finally { $archive.Dispose() }

$archive = [IO.Compression.ZipFile]::OpenRead($symbols)
try {
    Assert-Entries $archive ($common + @("lib/net8.0/$id.pdb"))
    [xml] $symbolNuspec = Read-ArchiveEntry $archive "$id.nuspec"
    $symbolMetadata = $symbolNuspec.package.metadata
    if ($symbolMetadata.id -cne $id -or $symbolMetadata.version -cne $Version -or
        $symbolMetadata.repository.url -cne $url -or $symbolMetadata.repository.type -cne 'git' -or
        $symbolMetadata.repository.commit -cne $sha -or
        @($symbolMetadata.packageTypes.packageType).Count -ne 1 -or
        $symbolMetadata.packageTypes.packageType.name -cne 'SymbolsPackage') {
        throw 'The symbol package identity and repository provenance must match the primary package.'
    }
    $entry = $archive.GetEntry("lib/net8.0/$id.pdb")
    $compressed = $entry.Open()
    $stream = [IO.MemoryStream]::new()
    try {
        $compressed.CopyTo($stream)
        $stream.Position = 0
        $pdb = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream(
            $stream, [System.Reflection.Metadata.MetadataStreamOptions]::PrefetchMetadata, 0)
        try {
            $reader = $pdb.GetMetadataReader([System.Reflection.Metadata.MetadataReaderOptions]::Default, $null)
            $debugHeader = $reader.DebugMetadataHeader
            $pdbIdentity = [Reflection.Metadata.BlobContentId]::new($debugHeader.Id)
            if ($pdbIdentity.Guid -ne $codeViewData.Guid -or $pdbIdentity.Stamp -ne $pdbStamp) {
                throw 'The portable PDB does not belong to the packaged assembly.'
            }
            # The deterministic checksum hashes the PDB with the content ID field zeroed.
            $pdbBytes = $stream.ToArray()
            [Array]::Clear($pdbBytes, $debugHeader.IdStartOffset, $debugHeader.Id.Length)
            $actualChecksum = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pdbBytes))
            if ($actualChecksum -cne [Convert]::ToHexString([byte[]]$checksumData.Checksum)) {
                throw 'The portable PDB content does not match the packaged assembly checksum.'
            }
            $sourceLinkKind = [guid]'cc110556-a091-4d38-9fec-25ab9a351a6a'
            $records = @($reader.CustomDebugInformation | ForEach-Object {
                $record = $reader.GetCustomDebugInformation($_)
                if ($reader.GetGuid($record.Kind) -eq $sourceLinkKind) {
                    [Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($record.Value))
                }
            })
            if ($records.Count -ne 1) { throw 'The portable PDB must contain one SourceLink record.' }
            $mappings = ($records[0] | ConvertFrom-Json -AsHashtable).documents
            if ($mappings.Count -ne 1 -or !($mappings.Contains('/_/*')) -or
                $mappings['/_/*'] -cne "https://raw.githubusercontent.com/KeelMatrix/IcapResMod/$sha/*") {
                throw "SourceLink must resolve the normalized source tree to the exact Git commit."
            }
            foreach ($handle in $reader.Documents) {
                if (!$reader.GetString($reader.GetDocument($handle).Name).StartsWith('/_/', [StringComparison]::Ordinal)) {
                    throw 'The portable PDB contains a non-normalized source path.'
                }
            }
        }
        finally { $pdb.Dispose() }
    }
    finally { $stream.Dispose(); $compressed.Dispose() }
}
finally { $archive.Dispose() }

"Verified $id $Version package, symbols, and source commit $sha."
