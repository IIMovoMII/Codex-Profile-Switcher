#requires -Version 7.0
[CmdletBinding()]
param([string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'distribution-files.ps1')
$version = [IO.File]::ReadAllText((Join-Path $root 'version.txt')).Trim()
$shipped = @($script:DistributionFiles | ForEach-Object { $_.Replace('\', '/') })
$announcement = "docs/zh-CN/releases/$version.md"
$notes = @($shipped | Where-Object { $_ -like 'docs/zh-CN/releases/*' })
if ($notes.Count -ne 1 -or $notes[0] -cne $announcement) { throw "Expected only $announcement in the installer." }

# Enumerate the public documentation, including old notes that are only available on GitHub.
$documents = @('README.md', 'CHANGELOG.md', 'CONTRIBUTING.md', 'SECURITY.md')
if (Test-Path -LiteralPath (Join-Path $root 'next/README.md') -PathType Leaf) {
    $documents += 'next/README.md'
}
$documents += @(Get-ChildItem -LiteralPath (Join-Path $root 'docs') -Recurse -File -Filter '*.md' |
    ForEach-Object { [IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/') })
$pages = @{}
$headings = @{}
foreach ($doc in $documents) {
    $source = [IO.File]::ReadAllText((Join-Path $root $doc))
    $pages[$doc] = (ConvertFrom-Markdown -InputObject $source).Html
    # The guides use plain ATX headings. Preserve Chinese letters in GitHub section links.
    $headings[$doc] = @([regex]::Matches($source, '(?m)^#{1,6} +(.+)$') | ForEach-Object {
        ($_.Groups[1].Value.Trim().ToLowerInvariant() -replace '[^\p{L}\p{M}\p{N}_ -]', '').Replace(' ', '-')
    })
}
$nextVersion = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'next/Switcher.csproj'))).Project.PropertyGroup.Version
foreach ($url in "https://github.com/BigPizzaV3/CodexPlusPlus", "https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v$nextVersion", "https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md") {
    if (!$pages['README.md'].Contains('href="' + $url + '"')) { throw "README is missing $url" }
}
if (!$pages.ContainsKey("docs/zh-CN/releases/$nextVersion.md")) { throw 'Missing final installer notes.' }

$links = 0
foreach ($doc in $documents) {
    $parent = Split-Path -Parent (Join-Path $root $doc)
    foreach ($match in [regex]::Matches($pages[$doc], '<(?:a|img)\b[^>]*?\b(?:href|src)="([^"]*)"')) {
        $url = [Net.WebUtility]::HtmlDecode($match.Groups[1].Value)
        if ($url -match '^https://') { continue }
        $parts = $url.Split('#', 2)
        $relative = [Uri]::UnescapeDataString($parts[0])
        $target = if (!$relative) { $doc } else {
            [IO.Path]::GetRelativePath($root, [IO.Path]::GetFullPath($relative, $parent)).Replace('\', '/')
        }
        if ($target -eq '..' -or $target.StartsWith('../') -or [IO.Path]::IsPathRooted($target) -or
            !(Test-Path -LiteralPath (Join-Path $root $target) -PathType Leaf)) { throw "Broken link in $doc -> $url" }
        if ($doc -cin $shipped -and $target -cnotin $shipped) { throw "Unshipped target in $doc -> $target" }
        if ($parts.Length -gt 1 -and [Uri]::UnescapeDataString($parts[1]) -cnotin $headings[$target]) {
            throw "Unknown section in $doc -> $url"
        }
        $links++
    }
}
if ($PublishDirectory) {
    $publish = (Get-Item -LiteralPath $PublishDirectory).FullName
    foreach ($path in $shipped) {
        $expected = (Get-FileHash -LiteralPath (Join-Path $root $path) -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath (Join-Path $publish $path) -Algorithm SHA256).Hash -cne $expected) {
            throw "Published file differs from source: $path"
        }
    }
    Write-Output "Verified $($shipped.Count) static files in the published output."
}
Write-Output "Verified $($documents.Count) Markdown pages, $links local links and final installer links."
