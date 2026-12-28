# Regenerate the multi-resolution Windows icon from the 32-unit vector mark.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase,PresentationFramework
[xml]$theme = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../src/Switcher.Desktop/Themes/Light.xaml') -Raw -Encoding UTF8
$mark = [Windows.Markup.XamlReader]::Parse($theme.ResourceDictionary.DrawingImage.FirstChild.FirstChild.OuterXml)
$sizes = 256,128,96,64,48,40,32,24,20,16
$output = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($output)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($size in $sizes) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size/32, $size/32))
    $dc.DrawDrawing($mark)
    $dc.Pop()
    $dc.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $frame = [IO.MemoryStream]::new()
    $encoder.Save($frame)
    $writer.Write([byte]($size % 256))
    $writer.Write([byte]($size % 256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$frame.Length)
    $writer.Write([uint32]$offset)
    $next = $output.Position
    $output.Position = $offset
    $writer.Write($frame.ToArray())
    $offset = $output.Position
    $output.Position = $next
    $frame.Dispose()
}
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\src\Switcher.Desktop\Assets\Switcher.ico'),$output.ToArray())
$writer.Dispose()
