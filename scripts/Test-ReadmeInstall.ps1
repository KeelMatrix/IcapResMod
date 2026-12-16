param([Parameter(Mandatory)][string] $Readme, [Parameter(Mandatory)][string] $PackageId,
    [Parameter(Mandatory)][string] $Version,
    [switch] $Finalized)

$command = [regex]::Escape("dotnet add package $PackageId --version $Version")
if ([regex]::Matches($Readme, "(?m)^[ \t]*$command[ \t]*\r?$").Count -ne 1) {
    throw 'The README must contain exactly one install command for the exact package version.'
}
$idPattern = [regex]::Escape($PackageId)
$packageCommands = [regex]::Matches($Readme, "(?mi)^[ \t]*dotnet add package $idPattern(?=\s|$)")
if ($packageCommands.Count -ne 1) { throw 'The README contains conflicting package installation commands.' }

if (!$Finalized) { return }
if ($Readme -match '(?im)Status[-: ]+Unreleased|currently under active development|not yet (?:been )?(?:published|released)|package is not available at this time|^\s*#{1,6}\s+.*\b(?:coming soon|pending|unreleased|planned|TBD)\b') {
    throw 'The README still contains pending release markers.'
}

# Inspect parsed Markdown blocks so only the visible top-level section and
# its shell example count. Raw HTML can hide otherwise top-level Markdown.
$document = (Microsoft.PowerShell.Utility\ConvertFrom-Markdown -InputObject $Readme).Tokens
foreach ($node in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($document)) {
    $html = if ($node -is [Markdig.Syntax.HtmlBlock]) { $node.Lines.ToString() }
            elseif ($node -is [Markdig.Syntax.Inlines.HtmlInline]) { $node.Tag }
    if ($null -ne $html -and $html -cnotmatch '\A\s*<!--(?:(?!-->)[\s\S])*-->\s*\z') {
        throw 'The README supports complete HTML comments and Markdown content.'
    }
}

$installSections = 0
$installExamples = 0
$inInstall = $false
foreach ($block in $document) {
    if ($block -is [Markdig.Syntax.HeadingBlock] -and $block.Level -le 2) {
        $inInstall = $block.Level -eq 2 -and !$block.IsSetext -and
            $block.Inline.FirstChild -is [Markdig.Syntax.Inlines.LiteralInline] -and
            $null -eq $block.Inline.FirstChild.NextSibling -and $block.Inline.FirstChild.Content.ToString() -ceq 'Install'
        if ($inInstall) { $installSections++ }
    }
    if ($inInstall -and $block -is [Markdig.Syntax.FencedCodeBlock] -and
        $block.Info -ceq 'bash' -and !$block.Arguments -and
        $block.ClosingFencedCharCount -ge $block.OpeningFencedCharCount -and
        $block.Lines.ToString() -cmatch "\A[ \t]*$command[ \t]*\z") {
        $installExamples++
    }
}
if ($installSections -ne 1 -or $installExamples -ne 1) {
    throw 'The README must have one visible Install section with the exact package command in a closed Bash fence.'
}
