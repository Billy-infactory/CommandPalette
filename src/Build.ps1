$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$outputDirectory = Join-Path $PSScriptRoot 'bin'
$null = New-Item -ItemType Directory -Path $outputDirectory -Force
$iconPath = Join-Path ([IO.Path]::GetTempPath()) ('CommandPalette-' + [Guid]::NewGuid().ToString('N') + '.ico')
try {

    # Windows accepts PNG frames in an ICO. Include the common tray sizes.
    $frames = @()
    foreach ($size in @(16, 24, 32, 48, 64)) {
        $bitmap = [Drawing.Bitmap]::new($size, $size)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.ScaleTransform($size / 64.0, $size / 64.0)
        $shape = [Drawing.Drawing2D.GraphicsPath]::new()
        $shape.AddArc(2, 2, 20, 20, 180, 90)
        $shape.AddArc(42, 2, 20, 20, 270, 90)
        $shape.AddArc(42, 42, 20, 20, 0, 90)
        $shape.AddArc(2, 42, 20, 20, 90, 90)
        $shape.CloseFigure()
        $gradient = [Drawing.Drawing2D.LinearGradientBrush]::new(
            [Drawing.Rectangle]::new(0, 0, 64, 64),
            [Drawing.Color]::FromArgb(110, 78, 169),
            [Drawing.Color]::FromArgb(45, 32, 71), 50.0)
        $graphics.FillPath($gradient, $shape)
        $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(239, 225, 255), 5.5)
        $pen.StartCap = $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
        $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
        $graphics.DrawLines($pen, [Drawing.Point[]]@(
            [Drawing.Point]::new(16, 23), [Drawing.Point]::new(26, 32), [Drawing.Point]::new(16, 41)
        ))
        $graphics.DrawLine($pen, 35, 41, 48, 41)
        $stream = [IO.MemoryStream]::new()
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        $frames += [PSCustomObject]@{ Size = $size; Data = $stream.ToArray() }
        foreach ($resource in @($stream, $pen, $gradient, $shape, $graphics, $bitmap)) { $resource.Dispose() }
    }

    $writer = [IO.BinaryWriter]::new([IO.File]::Create($iconPath))
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$frames.Count)
        $offset = 6 + 16 * $frames.Count
        foreach ($frame in $frames) {
            $writer.Write([byte]$frame.Size)
            $writer.Write([byte]$frame.Size)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frame.Data.Length)
            $writer.Write([uint32]$offset)
            $offset += $frame.Data.Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Data) }
    }
    finally { $writer.Dispose() }

    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    $csc = Join-Path $framework 'csc.exe'
    if (-not (Test-Path -LiteralPath $csc)) { throw 'Windows .NET Framework compiler was not found.' }

    $references = @('WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'System.Xaml.dll',
        'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Net.Http.dll', 'System.Web.Extensions.dll') |
        ForEach-Object { '/reference:' + (Join-Path $framework $_) }
    $sources = @('AssemblyInfo.cs', 'Program.cs', 'Core.cs', 'PaletteWindow.cs', 'SettingsWindow.cs', 'WindowPinning.cs', 'PinBorder.cs', 'TaskScheduler.cs', 'TaskManagerWindow.cs', 'MouseFinder.cs', 'SpotlightComposition.cs') |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    $program = Join-Path $outputDirectory 'CommandPalette.exe'
    $manifest = Join-Path $PSScriptRoot 'CommandPalette.manifest'
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /codepage:65001 "/out:$program" "/win32icon:$iconPath" "/win32manifest:$manifest" @references @sources
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }

}
finally {
    if (Test-Path -LiteralPath $iconPath) { Remove-Item -LiteralPath $iconPath }
}

Write-Output $program

