# 產生 src/WiFiAutoRenew.App/app.ico（內嵌 PNG 的多尺寸圖示）。只有要改圖示時才需要執行。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 256
$images = foreach ($size in $sizes) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $u = $size / 16.0
    $color = [System.Drawing.Color]::FromArgb(0x22, 0xB1, 0x4C)
    $pen = [System.Drawing.Pen]::new($color, 2 * $u)
    $pen.StartCap = $pen.EndCap = 'Round'
    $brush = [System.Drawing.SolidBrush]::new($color)
    foreach ($r in 10, 6) { $g.DrawArc($pen, [single]((8 - $r) * $u), [single]((13 - $r) * $u), [single](2 * $r * $u), [single](2 * $r * $u), 225, 90) }
    $g.FillEllipse($brush, [single](6.2 * $u), [single](11.2 * $u), [single](3.6 * $u), [single](3.6 * $u))
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bitmap.Dispose()
    , $stream.ToArray()
}
$path = Join-Path $PSScriptRoot '..\src\WiFiAutoRenew.App\app.ico'
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($path))
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = [byte]($sizes[$i] % 256)
        $writer.Write($dimension); $writer.Write($dimension); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
}
finally { $writer.Dispose() }
