[CmdletBinding()]
param([string]$OutputDirectory)

# Generates the SteamStation icon family (original art) from one drawing:
# a screen with a game-controller overlapping its lower edge, plus a state badge.
$ErrorActionPreference = 'Stop'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\SteamStation.App\Assets' }
Add-Type -AssemblyName System.Drawing

$master = 1024
$ink = [System.Drawing.Color]::FromArgb(255, 16, 22, 36)
$halo = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)

function New-Canvas([int]$width, [int]$height) {
    $bitmap = New-Object System.Drawing.Bitmap $width, $height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.Clear([System.Drawing.Color]::Transparent)
    return @{ Bitmap = $bitmap; Graphics = $graphics }
}

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Add-Outlined($g, $paths, $fill, [float]$stroke) {
    # Light halo, then ink, then fill: gives an outline that reads on light and dark backgrounds.
    foreach ($layer in @(@{ C = $halo; W = $stroke + 44 }, @{ C = $ink; W = $stroke })) {
        $pen = New-Object System.Drawing.Pen $layer.C, $layer.W
        $pen.LineJoin = 'Round'
        foreach ($p in $paths) { $g.DrawPath($pen, $p) }
        $pen.Dispose()
    }
    foreach ($layer in @(@{ C = $halo; W = $stroke + 44 }, @{ C = $ink; W = $stroke })) {
        $brush = New-Object System.Drawing.SolidBrush $layer.C
        foreach ($p in $paths) { $g.FillPath($brush, $p) }
        $brush.Dispose()
    }
    foreach ($p in $paths) { $g.FillPath($fill, $p) }
}

function Draw-Base($g, [bool]$lit) {
    $screen = New-RoundedRect 80 80 864 510 90
    if ($lit) {
        $rect = New-Object System.Drawing.RectangleF 80, 80, 864, 510
        $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 120, 235, 255)), ([System.Drawing.Color]::FromArgb(255, 20, 140, 255)), 90
    } else {
        $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 78, 90, 112))
    }
    Add-Outlined $g @($screen) $fill 64
    $fill.Dispose()
    $g.SetClip($screen)
    $glare = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 255, 255, 255))
    $g.FillPolygon($glare, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF 190, 80), (New-Object System.Drawing.PointF 400, 80), (New-Object System.Drawing.PointF 240, 400), (New-Object System.Drawing.PointF 80, 400)))
    $g.ResetClip(); $glare.Dispose()

    # Controller: body and two grips, outlined as one union.
    $body = New-RoundedRect 200 460 624 250 110
    $left = New-Object System.Drawing.Drawing2D.GraphicsPath
    $left.AddEllipse(200, 560, 230, 300)
    $right = New-Object System.Drawing.Drawing2D.GraphicsPath
    $right.AddEllipse(594, 560, 230, 300)
    $pad = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 245, 247, 250))
    Add-Outlined $g @($body, $left, $right) $pad 56
    $pad.Dispose()

    $inkBrush = New-Object System.Drawing.SolidBrush $ink
    # D-pad (left)
    $g.FillRectangle($inkBrush, 302, 510, 56, 150)
    $g.FillRectangle($inkBrush, 255, 557, 150, 56)
    # Buttons (right)
    $g.FillEllipse($inkBrush, 672, 506, 56, 56)
    $g.FillEllipse($inkBrush, 672, 608, 56, 56)
    $g.FillEllipse($inkBrush, 620, 557, 56, 56)
    $g.FillEllipse($inkBrush, 724, 557, 56, 56)
    $inkBrush.Dispose()
}

function Draw-SwitchBadge($g) {
    $cx = 775; $cy = 770; $r = 200
    $circle = New-Object System.Drawing.Drawing2D.GraphicsPath
    $circle.AddEllipse($cx - $r, $cy - $r, 2 * $r, 2 * $r)
    $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 170, 0))
    Add-Outlined $g @($circle) $fill 48
    $fill.Dispose()

    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 16, 22, 36)), 56
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 16, 22, 36))
    $ar = 100
    foreach ($start in @(200, 20)) {
        $g.DrawArc($pen, $cx - $ar, $cy - $ar, 2 * $ar, 2 * $ar, $start, 120)
        $angle = ($start + 120) * [Math]::PI / 180
        $tipX = $cx + $ar * [Math]::Cos($angle)
        $tipY = $cy + $ar * [Math]::Sin($angle)
        $tx = -[Math]::Sin($angle); $ty = [Math]::Cos($angle)
        $nx = [Math]::Cos($angle); $ny = [Math]::Sin($angle)
        $pts = @(
            (New-Object System.Drawing.PointF ($tipX + $tx * 70), ($tipY + $ty * 70)),
            (New-Object System.Drawing.PointF ($tipX + $nx * 70), ($tipY + $ny * 70)),
            (New-Object System.Drawing.PointF ($tipX - $nx * 70), ($tipY - $ny * 70))
        )
        $g.FillPolygon($white, [System.Drawing.PointF[]]$pts)
    }
    $pen.Dispose(); $white.Dispose()
}

function Draw-ErrorBadge($g) {
    $cx = 745; $top = 495; $bottom = 968; $half = 225
    $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tri.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $cx, $top),
        (New-Object System.Drawing.PointF ($cx + $half), $bottom),
        (New-Object System.Drawing.PointF ($cx - $half), $bottom)))
    $red = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 226, 28, 36))
    Add-Outlined $g @($tri) $red 60
    $red.Dispose()
    $w = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $bar = New-RoundedRect ($cx - 34) 664 68 150 30
    $g.FillPath($w, $bar)
    $g.FillEllipse($w, $cx - 40, 830, 80, 80)
    $w.Dispose()
}

function New-Master([string]$state) {
    $c = New-Canvas $master $master
    Draw-Base $c.Graphics ($state -eq 'Play')
    if ($state -eq 'Switching') { Draw-SwitchBadge $c.Graphics }
    if ($state -eq 'Error') { Draw-ErrorBadge $c.Graphics }
    $c.Graphics.Dispose()
    return $c.Bitmap
}

function Resize-Bitmap($source, [int]$width, [int]$height) {
    $current = $source
    while ($current.Width -gt 2 * $width -and $current.Height -gt 2 * $height) {
        $half = New-Canvas ([int]($current.Width / 2)) ([int]($current.Height / 2))
        $half.Graphics.DrawImage($current, 0, 0, $half.Bitmap.Width, $half.Bitmap.Height)
        $half.Graphics.Dispose()
        if ($current -ne $source) { $current.Dispose() }
        $current = $half.Bitmap
    }
    $final = New-Canvas $width $height
    $final.Graphics.DrawImage($current, 0, 0, $width, $height)
    $final.Graphics.Dispose()
    if ($current -ne $source) { $current.Dispose() }
    return $final.Bitmap
}

function Save-Png($bitmap, [string]$path) { $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }

function Get-PngBytes($bitmap) {
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $stream.ToArray()
}

function Save-Ico($source, [string]$path) {
    $sizes = 16, 24, 32, 48, 64, 256
    $frames = foreach ($s in $sizes) {
        $b = Resize-Bitmap $source $s $s
        $bytes = Get-PngBytes $b
        $b.Dispose()
        , $bytes
    }
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter $stream
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dim); $writer.Write([byte]$dim); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($f in $frames) { $writer.Write([byte[]]$f) }
    $writer.Flush()
    [IO.File]::WriteAllBytes($path, $stream.ToArray())
}

function Save-Tile($source, [string]$name, [int]$width, [int]$height, [double]$fraction) {
    $side = [int]([Math]::Min($width, $height) * $fraction)
    $icon = Resize-Bitmap $source $side $side
    $tile = New-Canvas $width $height
    $tile.Graphics.DrawImage($icon, [int](($width - $side) / 2), [int](($height - $side) / 2), $side, $side)
    $tile.Graphics.Dispose()
    Save-Png $tile.Bitmap (Join-Path $OutputDirectory $name)
    $icon.Dispose(); $tile.Bitmap.Dispose()
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$states = [ordered]@{ Desktop = 'AppIcon.ico'; Play = 'AppIcon-Play.ico'; Switching = 'AppIcon-Switching.ico'; Error = 'AppIcon-Error.ico' }
foreach ($state in $states.Keys) {
    $bitmap = New-Master $state
    Save-Ico $bitmap (Join-Path $OutputDirectory $states[$state])
    if ($state -eq 'Desktop') {
        Save-Tile $bitmap 'Square44x44Logo.scale-200.png' 88 88 1.0
        Save-Tile $bitmap 'Square44x44Logo.targetsize-24_altform-unplated.png' 24 24 1.0
        Save-Tile $bitmap 'Square44x44Logo.targetsize-48_altform-lightunplated.png' 48 48 1.0
        Save-Tile $bitmap 'Square150x150Logo.scale-200.png' 300 300 0.8
        Save-Tile $bitmap 'Wide310x150Logo.scale-200.png' 620 300 0.8
        Save-Tile $bitmap 'StoreLogo.png' 50 50 1.0
        Save-Tile $bitmap 'LockScreenLogo.scale-200.png' 48 48 1.0
        Save-Tile $bitmap 'SplashScreen.scale-200.png' 1240 600 0.7
    }
    $bitmap.Dispose()
}
Write-Host "Icons written to $OutputDirectory"
