#requires -Version 5.1
<#
    Draws the SharpMind Arcade mark (a neon joystick on a dark cabinet panel) at
    any size. Dot-source this file; the MSIX packager, the Store asset generator
    and the app icon generator all use it so the mark has one definition.

        . "$PSScriptRoot\ArcadeMark.ps1"
        Save-ArcadeMark -Path 'Square150x150Logo.png' -Size 150
        Save-ArcadeIcon -Path '..\SharpMind.Arcade\SharpMind.Arcade.ico'
#>

Add-Type -AssemblyName System.Drawing

function New-ArcadeRoundedPath {
    param(
        [System.Drawing.RectangleF]$Rect,
        [single]$Radius
    )

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $diameter = $Radius * 2
    $path.AddArc($Rect.X, $Rect.Y, $diameter, $diameter, 180, 90)
    $path.AddArc($Rect.Right - $diameter, $Rect.Y, $diameter, $diameter, 270, 90)
    $path.AddArc($Rect.Right - $diameter, $Rect.Bottom - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($Rect.X, $Rect.Bottom - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-ArcadeMarkBitmap {
    param([int]$Size)

    $bitmap = New-Object System.Drawing.Bitmap($Size, $Size)
    $bitmap.SetResolution(96, 96)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)

    try {
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.Clear([System.Drawing.Color]::Transparent)

        # The source viewBox is 256x256.
        $s = [single]($Size / 256.0)
        $panel = New-Object System.Drawing.RectangleF((10 * $s), (10 * $s), (236 * $s), (236 * $s))
        $panelPath = New-ArcadeRoundedPath -Rect $panel -Radius (46 * $s)

        $background = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            $panel,
            [System.Drawing.Color]::FromArgb(255, 9, 10, 15),
            [System.Drawing.Color]::FromArgb(255, 31, 17, 35),
            [single]45)
        $graphics.FillPath($background, $panelPath)

        $edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(210, 255, 176, 32), [single](5 * $s))
        $graphics.DrawPath($edge, $panelPath)

        # Joystick base.
        $baseRect = New-Object System.Drawing.RectangleF((42 * $s), (164 * $s), (172 * $s), (52 * $s))
        $basePath = New-ArcadeRoundedPath -Rect $baseRect -Radius (18 * $s)
        $baseBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 20, 24, 34))
        $graphics.FillPath($baseBrush, $basePath)
        $basePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 0, 229, 255), [single](6 * $s))
        $graphics.DrawPath($basePen, $basePath)

        # Stick.
        $stickPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 237, 230, 214), [single](12 * $s))
        $stickPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $stickPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $graphics.DrawLine($stickPen, [single](128 * $s), [single](164 * $s), [single](128 * $s), [single](108 * $s))

        # Ball top.
        $ballRect = New-Object System.Drawing.RectangleF((88 * $s), (54 * $s), (80 * $s), (80 * $s))
        $ballBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            $ballRect,
            [System.Drawing.Color]::FromArgb(255, 255, 214, 120),
            [System.Drawing.Color]::FromArgb(255, 255, 132, 0),
            [single]90)
        $graphics.FillEllipse($ballBrush, $ballRect)
        $ballPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 255, 236, 190), [single](4 * $s))
        $graphics.DrawEllipse($ballPen, $ballRect)

        $highlight = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
        $graphics.FillEllipse($highlight, [single](105 * $s), [single](69 * $s), [single](18 * $s), [single](11 * $s))

        # Two cabinet buttons on the base.
        $lime = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 134, 230, 60))
        $graphics.FillEllipse($lime, [single](63 * $s), [single](181 * $s), [single](18 * $s), [single](18 * $s))
        $coral = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 92, 107))
        $graphics.FillEllipse($coral, [single](175 * $s), [single](181 * $s), [single](18 * $s), [single](18 * $s))

        $background.Dispose()
        $edge.Dispose()
        $baseBrush.Dispose()
        $basePen.Dispose()
        $basePath.Dispose()
        $stickPen.Dispose()
        $ballBrush.Dispose()
        $ballPen.Dispose()
        $highlight.Dispose()
        $lime.Dispose()
        $coral.Dispose()
        $panelPath.Dispose()
    }
    finally {
        $graphics.Dispose()
    }

    return $bitmap
}

function Save-ArcadeMark {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][int]$Size
    )

    $bitmap = New-ArcadeMarkBitmap -Size $Size
    try {
        $folder = Split-Path -Parent $Path
        if ($folder -and -not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bitmap.Dispose()
    }
}

function Save-ArcadeCanvas {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][int]$Width,
        [Parameter(Mandatory)][int]$Height,
        [Parameter(Mandatory)][int]$MarkSize,
        [string]$Background = '#08080B'
    )

    $colour = [System.Drawing.ColorTranslator]::FromHtml($Background)
    $canvas = New-Object System.Drawing.Bitmap($Width, $Height)
    $canvas.SetResolution(96, 96)
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    $mark = New-ArcadeMarkBitmap -Size $MarkSize

    try {
        $graphics.Clear($colour)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.DrawImage($mark, [int](($Width - $MarkSize) / 2), [int](($Height - $MarkSize) / 2), $MarkSize, $MarkSize)

        $folder = Split-Path -Parent $Path
        if ($folder -and -not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
        $canvas.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $mark.Dispose()
        $graphics.Dispose()
        $canvas.Dispose()
    }
}

function Save-ArcadeIcon {
    param(
        [Parameter(Mandatory)][string]$Path,
        [int[]]$Sizes = @(16, 24, 32, 48, 64, 128, 256)
    )

    $images = @()
    foreach ($size in $Sizes) {
        $bitmap = New-ArcadeMarkBitmap -Size $size
        $stream = New-Object System.IO.MemoryStream
        try {
            $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
            $images += [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
        }
        finally {
            $bitmap.Dispose()
            $stream.Dispose()
        }
    }

    $folder = Split-Path -Parent $Path
    if ($folder -and -not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }

    $file = [System.IO.File]::Create($Path)
    $writer = New-Object System.IO.BinaryWriter($file)
    try {
        $writer.Write([UInt16]0)
        $writer.Write([UInt16]1)
        $writer.Write([UInt16]$images.Count)

        $offset = 6 + 16 * $images.Count
        foreach ($image in $images) {
            $dimension = [byte]0
            if ($image.Size -lt 256) { $dimension = [byte]$image.Size }
            $writer.Write($dimension)
            $writer.Write($dimension)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([UInt16]1)
            $writer.Write([UInt16]32)
            $writer.Write([UInt32]$image.Bytes.Length)
            $writer.Write([UInt32]$offset)
            $offset += $image.Bytes.Length
        }

        foreach ($image in $images) {
            $writer.Write($image.Bytes)
        }
    }
    finally {
        $writer.Dispose()
        $file.Dispose()
    }
}
