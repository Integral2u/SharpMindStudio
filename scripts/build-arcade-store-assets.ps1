#requires -Version 5.1
<#
.SYNOPSIS
    Writes the SharpMind Arcade Store listing images.

.DESCRIPTION
    Generates the Store logos (720x1080 and 1080x1080), the Partner Center app
    tile icons (300x300, 150x150 and 71x71), and the tile assets carried by the
    MSIX from the same ArcadeMark drawing. Nothing here is hand-edited; rerun it
    after changing the mark.

.EXAMPLE
    .\scripts\build-arcade-store-assets.ps1
#>
param(
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ArcadeMark.ps1')

if (-not $OutDir) { $OutDir = Join-Path $root 'store\arcade' }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

function Save-ArcadeStoreLogo {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][int]$Width,
        [Parameter(Mandatory)][int]$Height,
        [Parameter(Mandatory)][int]$MarkSize
    )

    $background = [System.Drawing.ColorTranslator]::FromHtml('#08080B')
    $titleBrush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#EDE6D6'))
    $taglineBrush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#FFB020'))
    $titleFont = New-Object System.Drawing.Font(
        'Segoe UI', [single][Math]::Max(24, [int]($Width * 0.062)),
        [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $taglineFont = New-Object System.Drawing.Font(
        'Segoe UI', [single][Math]::Max(13, [int]($Width * 0.024)),
        [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $canvas = New-Object System.Drawing.Bitmap($Width, $Height)
    $canvas.SetResolution(96, 96)
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    $mark = New-ArcadeMarkBitmap -Size $MarkSize
    $format = New-Object System.Drawing.StringFormat
    $format.Alignment = [System.Drawing.StringAlignment]::Center
    $format.LineAlignment = [System.Drawing.StringAlignment]::Near

    try {
        $graphics.Clear($background)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

        $title = 'SHARPMIND ARCADE'
        $tagline = 'THE ARCADE THAT BUILDS ITSELF.'
        $titleHeight = [int][Math]::Ceiling($graphics.MeasureString($title, $titleFont).Height)
        $taglineHeight = [int][Math]::Ceiling($graphics.MeasureString($tagline, $taglineFont).Height)
        $gapMark = [int]($MarkSize * 0.05)
        $gapTitle = [int]($Width * 0.014)
        $block = $MarkSize + $gapMark + $titleHeight + $gapTitle + $taglineHeight
        $top = [int](($Height - $block) / 2)
        $markLeft = [int](($Width - $MarkSize) / 2)

        $graphics.DrawImage($mark, $markLeft, $top, $MarkSize, $MarkSize)
        $titleTop = $top + $MarkSize + $gapMark
        $graphics.DrawString($title, $titleFont, $titleBrush, ([System.Drawing.RectangleF]::new(0, $titleTop, $Width, $titleHeight + 8)), $format)
        $taglineTop = $titleTop + $titleHeight + $gapTitle
        $graphics.DrawString($tagline, $taglineFont, $taglineBrush, ([System.Drawing.RectangleF]::new(0, $taglineTop, $Width, $taglineHeight + 8)), $format)

        $canvas.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $format.Dispose()
        $mark.Dispose()
        $graphics.Dispose()
        $canvas.Dispose()
        $titleFont.Dispose()
        $taglineFont.Dispose()
        $titleBrush.Dispose()
        $taglineBrush.Dispose()
    }
}

# Partner Center Store logos.
Save-ArcadeStoreLogo -Path (Join-Path $OutDir 'StoreLogo-720x1080.png') -Width 720 -Height 1080 -MarkSize 500
Save-ArcadeStoreLogo -Path (Join-Path $OutDir 'StoreLogo-1080x1080.png') -Width 1080 -Height 1080 -MarkSize 560

# Partner Center app tile icons.
Save-ArcadeMark -Path (Join-Path $OutDir 'AppTileIcon-300x300.png') -Size 300
Save-ArcadeMark -Path (Join-Path $OutDir 'AppTileIcon-150x150.png') -Size 150
Save-ArcadeMark -Path (Join-Path $OutDir 'AppTileIcon-71x71.png') -Size 71

Get-ChildItem $OutDir -File | Sort-Object Name | ForEach-Object {
    $image = [System.Drawing.Image]::FromFile($_.FullName)
    try {
        '{0,-32} {1,10} {2}x{3}' -f $_.Name, $_.Length, $image.Width, $image.Height
    }
    finally {
        $image.Dispose()
    }
}
