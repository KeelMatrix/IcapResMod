# Each case changes just one input to the package check.
$public = 'keelmatrix-public-product'
$internal = 'keelmatrix-internal-package'
$primary = 'keelmatrix-primary'
$component = 'keelmatrix-component'
$valid = "$public $primary"
$tags = [ordered]@{
    'no tags' = ''
    'no classification' = 'icap http'
    'missing visibility' = $primary
    'missing role' = $public
    'wrong visibility' = "$internal $primary"
    'wrong role' = "$public $component"
    'duplicate visibility' = "$valid;$public"
    'duplicate role' = "$primary $valid"
    'mixed-case visibility' = "KeelMatrix-Public-Product $primary"
    'mixed-case role' = "$public KeelMatrix-Primary"
    'mixed-case duplicate visibility' = "$valid KeelMatrix-Public-Product"
    'mixed-case duplicate role' = "$valid;KeelMatrix-Primary"
    'opposing visibility' = "$valid $internal"
    'opposing role' = "$valid $component"
    'both conflicts' = "$component;$valid;$internal"
    'opposing role after Unicode space' = "$valid`u{FEFF}$component"
    'mixed-case opposing visibility' = "$valid KeelMatrix-Internal-Package"
    'mixed-case opposing role' = "KeelMatrix-Component;$valid"
}
$identity = @{
    PackageId = 'KeelMatrix.IcapResmod'
    PackageProjectUrl = 'https://github.com/KeelMatrix/Other'
    RepositoryUrl = 'https://github.com/KeelMatrix/IcapResMod.git'
    RepositoryType = 'other'
}
foreach ($source in 'project', 'package', 'symbols') {
    @{ Name = "$source reordered tags and search terms"; Source = $source; Pass = $true
       Property = 'PackageTags'; Value = "icap;;$primary`tstreaming `n$public;keelmatrix-component-guide" }
    @{ Name = "$source Unicode separators"; Source = $source; Pass = $true
       Property = 'PackageTags'; Value = "icap`u{00A0}$primary`u{FEFF}$public" }
    foreach ($case in $tags.GetEnumerator()) {
        @{ Name = "$source $($case.Key)"; Source = $source; Property = 'PackageTags'
           Value = $case.Value; Error = "Invalid catalog tags in $source.*" }
    }
    foreach ($case in $identity.GetEnumerator()) {
        @{ Name = "$source wrong $($case.Key)"; Source = $source; Property = $case.Key
           Value = $case.Value; Error = "Invalid catalog identity or repository in $source." }
    }
}

$id = 'KeelMatrix.IcapResMod'
$entry = '{"role":"primary","visibility":"public-product"}'
$packages = '{"' + $id + '":' + $entry + '}'
$manifest = '{"packages":' + $packages + ',"schemaVersion":1}'
@{ Name = 'reordered manifest at 64 KiB'; Manifest = $manifest.PadRight(65536); Pass = $true }
$invalid = [ordered]@{
    'oversized manifest' = $manifest.PadRight(65537)
    'empty manifest' = ''
    'array root' = "[$manifest]"
    'comment' = "/* catalog */$manifest"
    'trailing comma' = $manifest.Replace(':1}', ':1,}')
    'trailing data' = "$manifest{}"
    'unknown schema' = $manifest.Replace(':1}', ':2}')
    'missing schema' = $manifest.Replace(',"schemaVersion":1', '')
    'extra root key' = $manifest.Replace(':1}', ':1,"extra":true}')
    'duplicate schema' = $manifest.Replace(':1}', ':2,"schemaVersion":1}')
    'duplicate packages' = $manifest.Replace('"packages":', '"packages":{},"packages":')
    'missing packages' = '{"schemaVersion":1}'
    'empty packages' = $manifest.Replace($packages, '{}')
    'foreign ID' = $manifest.Replace($id, 'Other')
    'wrong ID case' = $manifest.Replace($id, $id.ToLowerInvariant())
    'duplicate ID' = $manifest.Replace($entry, ($entry + ',"' + $id + '":' + $entry))
    'extra package' = $manifest.Replace($entry, ($entry + ',"Other":' + $entry))
    'missing visibility' = $manifest.Replace(',"visibility":"public-product"', '')
    'missing role' = $manifest.Replace('"role":"primary",', '')
    'extra entry key' = $manifest.Replace('"role":', '"extra":0,"role":')
    'duplicate visibility' = $manifest.Replace('"visibility":', '"visibility":"internal-package","visibility":')
    'duplicate role' = $manifest.Replace('"role":', '"role":"component","role":')
    'escaped duplicate role' = $manifest.Replace('"role":', '"r\u006fle":"component","role":')
    'opposing visibility' = $manifest.Replace('public-product', 'internal-package')
    'opposing role' = $manifest.Replace('primary', 'component')
    'unknown role' = $manifest.Replace('primary', 'other')
    'unknown visibility' = $manifest.Replace('public-product', 'other')
}
foreach ($name in 'schemaVersion', 'packages', 'visibility', 'role', 'primary', 'public-product') {
    $invalid["wrong case $name"] = $manifest.Replace($name, $name.ToUpperInvariant())
}
foreach ($value in '"1"', 'true', 'null', '[1]', '{}', '1.5') {
    $invalid["invalid schema $value"] = $manifest.Replace(':1}', (':' + $value + '}'))
}
foreach ($value in 'null', '1', 'false', '"text"', '[]') {
    $invalid["invalid packages $value"] = $manifest.Replace($packages, $value)
    $invalid["invalid entry $value"] = $manifest.Replace($entry, $value)
}
foreach ($name in 'primary', 'public-product') {
    foreach ($value in 'true', '1', 'null', '{}', ('["' + $name + '"]')) {
        $invalid["invalid $name $value"] = $manifest.Replace(('"' + $name + '"'), $value)
    }
}
foreach ($case in $invalid.GetEnumerator()) {
    @{ Name = "manifest $($case.Key)"; Manifest = $case.Value; Error = 'Invalid keelmatrix.website.json.*' }
}
