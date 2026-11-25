Add-Type -AssemblyName System.Drawing
$s = 256
$bmp = New-Object System.Drawing.Bitmap $s, $s
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$r = 60; $path = New-Object System.Drawing.Drawing2D.GraphicsPath
$path.AddArc(8, 8, $r, $r, 180, 90); $path.AddArc($s-8-$r, 8, $r, $r, 270, 90)
$path.AddArc($s-8-$r, $s-8-$r, $r, $r, 0, 90); $path.AddArc(8, $s-8-$r, $r, $r, 90, 90); $path.CloseFigure()
$br = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0,0), (New-Object System.Drawing.Point $s,$s), ([System.Drawing.Color]::FromArgb(255,0,103,192)), ([System.Drawing.Color]::FromArgb(255,0,90,170))
$g.FillPath($br, $path)
$font = New-Object System.Drawing.Font 'Segoe Fluent Icons', 120, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
$g.DrawString([string][char]0xEC4F, $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, 6, $s, $s), $sf)
$ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
$out = New-Object System.IO.FileStream (Join-Path $PSScriptRoot '..\src\TeclaMagica\app.ico'), 'Create'
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]1)
$w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0)
$w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$png.Length); $w.Write([UInt32]22)
$w.Write($png); $w.Close()

