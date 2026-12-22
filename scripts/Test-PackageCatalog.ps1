[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Id,
    [Parameter(Mandatory)][string] $ManifestPath,
    [Parameter(Mandatory)] $Project,
    [Parameter(Mandatory)][System.Xml.XmlElement] $Package,
    [Parameter(Mandatory)][System.Xml.XmlElement] $Symbols
)

$ErrorActionPreference = 'Stop'
$url = 'https://github.com/KeelMatrix/IcapResMod'

function Assert-CatalogRecord($Source, $PackageId, $ProjectUrl, $RepositoryUrl, $RepositoryType, $Tags) {
    if (!$id.Equals($PackageId) -or !$url.Equals($ProjectUrl) -or
        !$url.Equals($RepositoryUrl) -or !'git'.Equals($RepositoryType)) {
        throw "Invalid catalog identity or repository in $Source."
    }

    # Match the catalog's semicolon and whitespace separators. Count all reserved
    # tokens before requiring the two exact lowercase spellings.
    $reserved = 'keelmatrix-public-product', 'keelmatrix-internal-package', 'keelmatrix-primary', 'keelmatrix-component'
    $sentinels = @($Tags -split '[;\x09-\x0D\p{Z}\uFEFF]+' | Where-Object { $reserved.Contains($_.ToLowerInvariant()) })
    if ($Tags -isnot [string] -or $sentinels.Count -ne 2 -or
        !$sentinels.Contains('keelmatrix-public-product') -or !$sentinels.Contains('keelmatrix-primary')) {
        throw "Invalid catalog tags in $Source. Expected exactly one keelmatrix-public-product and one keelmatrix-primary."
    }
}

function Assert-CatalogManifest {
    try {
        $bytes = [IO.File]::ReadAllBytes($ManifestPath)
        if ($bytes.Length -gt 65536) { throw 'The catalog accepts at most 64 KiB.' }
        $document = [System.Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]$bytes)
        try {
            # GetProperty requires the exact key. Enumerating also counts duplicates.
            $root = $document.RootElement
            $packages = $root.GetProperty('packages')
            $entry = $packages.GetProperty($id)
            if (@($root.EnumerateObject()).Count -ne 2 -or $root.GetProperty('schemaVersion').GetInt32() -ne 1 -or
                @($packages.EnumerateObject()).Count -ne 1 -or @($entry.EnumerateObject()).Count -ne 2 -or
                !'public-product'.Equals($entry.GetProperty('visibility').GetString()) -or
                !'primary'.Equals($entry.GetProperty('role').GetString())) {
                throw "Expected schema 1 with only $id as a public-product and primary."
            }
        }
        finally { $document.Dispose() }
    }
    catch { throw "Invalid keelmatrix.website.json. $($_.Exception.Message)" }
}

Assert-CatalogManifest
Assert-CatalogRecord 'project' $Project.PackageId $Project.PackageProjectUrl `
    $Project.RepositoryUrl $Project.RepositoryType $Project.PackageTags
Assert-CatalogRecord 'package' $Package.id $Package.projectUrl `
    $Package.repository.url $Package.repository.type $Package.tags
Assert-CatalogRecord 'symbols' $Symbols.id $Symbols.projectUrl `
    $Symbols.repository.url $Symbols.repository.type $Symbols.tags
