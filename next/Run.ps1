$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\Switcher.exe'
if (!(Test-Path -LiteralPath $exe)) {
    Add-Type -AssemblyName PresentationFramework
    [void][System.Windows.MessageBox]::Show('Please build next/Switcher.csproj in Release mode first.', 'Codex')
    exit 1
}
& $exe @args
exit $LASTEXITCODE
