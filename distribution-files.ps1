# Explicit source files for the installer. Runtime files come only from dotnet publish.
$script:DistributionFiles = @(
    'CodexProfileSwitcher.vbs',
    'Codex切换.vbs',
    'start.vbs',
    'codex-switcher.cmd',
    'switch-api.cmd',
    'switch-official.cmd',
    'README.md',
    'CONTRIBUTING.md',
    'CHANGELOG.md',
    'LICENSE.txt',
    'THIRD-PARTY-NOTICES.txt',
    'SECURITY.md',
    'docs\zh-CN\INSTALL.md',
    'docs\zh-CN\TROUBLESHOOTING.md',
    'docs\zh-CN\CLI.md',
    'docs\zh-CN\ARCHITECTURE.md',
    'docs\zh-CN\PATH_COMPATIBILITY.md',
    'docs\images\accounts.jpg',
    ('docs\zh-CN\releases\' + ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'version.txt')).Trim()) + '.md')
)

# The independent build has one executable and its own launchers and guide.
$script:NextDistributionFiles = @(
    'next\CodexProfileSwitcher.vbs', 'next\Codex切换.vbs', 'next\start.vbs',
    'next\codex-switcher.cmd', 'next\README.md', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt'
)

function Get-PublishedDistributionFiles {
    param([Parameter(Mandatory = $true)][string]$PublishDirectory)

    $fullDirectory = [IO.Path]::GetFullPath($PublishDirectory)
    if (-not [IO.Directory]::Exists($fullDirectory)) { throw "发布目录不存在：$fullDirectory" }
    $allowedExtensions = @('.exe', '.dll', '.json', '.dat', '.bin', '.pri', '.xml')
    $files = @(Get-ChildItem -LiteralPath $fullDirectory -File -Recurse | Sort-Object FullName)
    if ($files.Count -eq 0) { throw 'dotnet publish 没有生成任何文件。' }

    foreach ($file in $files) {
        $relative = $file.FullName.Substring($fullDirectory.TrimEnd('\').Length).TrimStart('\')
        if ([IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[\\/])\.\.([\\/]|$)') {
            throw "发布输出包含越界路径：$relative"
        }
        if ([IO.Path]::GetExtension($file.Name).ToLowerInvariant() -notin $allowedExtensions) {
            throw "发布输出包含未批准的文件类型：$relative"
        }
        # Only the dependency and .NET host manifests belong in the runtime JSON payload.
        if ($file.Extension -eq '.json' -and $relative -notmatch '^(CodexProfileSwitcher|Switcher\.Cli|Switcher)\.(deps|runtimeconfig)\.json$') {
            throw "发布输出包含禁止分发的文件：$relative"
        }
        [pscustomobject]@{ Path = $relative; Source = $file.FullName }
    }
}
