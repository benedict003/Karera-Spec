param(
    [string]$Defs = "Tools\brand_signs_defs.json",
    [string]$OutJpg = "Assets\KareraSpec\Resources\Textures\BrandSigns\brand_signs.jpg",
    [string]$OutJson = "Assets\KareraSpec\Resources\Data\brand_signs.json"
)
# Generates the FullMap brand/place fascia-sign atlas (2048x2048 JPG,
# 4 columns x 16 rows of 512x128 4:1 cells) + metadata JSON with pixel rects
# and per-tile preferred brand ids. Re-run after editing brand_signs_defs.json.
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
if (-not [System.IO.Path]::IsPathRooted($Defs)) { $Defs = Join-Path $root $Defs }
if (-not [System.IO.Path]::IsPathRooted($OutJpg)) { $OutJpg = Join-Path $root $OutJpg }
if (-not [System.IO.Path]::IsPathRooted($OutJson)) { $OutJson = Join-Path $root $OutJson }
$spec = Get-Content -Raw -Encoding UTF8 $Defs | ConvertFrom-Json
$signs = $spec.signs
$cols = 4; $rows = 16; $cw = 512; $ch = 128; $size = $cols * $cw
if ($signs.Count -gt $cols * $rows) { throw "too many signs ($($signs.Count) > $($cols*$rows))" }

function Hex($hex, $fallback) {
    if (-not $hex) { return [System.Drawing.ColorTranslator]::FromHtml($fallback) }
    return [System.Drawing.ColorTranslator]::FromHtml($hex)
}
$bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$g.Clear([System.Drawing.Color]::FromArgb(38, 38, 42))
$rects = New-Object System.Collections.Generic.List[object]
for ($i = 0; $i -lt $signs.Count; $i++) {
    $s = $signs[$i]
    $x = ($i % $cols) * $cw; $y = [math]::Floor($i / $cols) * $ch
    $bg = Hex $s.bg "#1F4E9C"
    $fg = Hex $s.fg "#FFFFFF"
    $ac = Hex $s.accent $s.bg
    $bgBrush = New-Object System.Drawing.SolidBrush($bg)
    $fgBrush = New-Object System.Drawing.SolidBrush($fg)
    $acBrush = New-Object System.Drawing.SolidBrush($ac)
    $g.FillRectangle($bgBrush, $x, $y, $cw, $ch)
    # accent side bar + thin frame
    $g.FillRectangle($acBrush, $x, $y, 22, $ch)
    $g.DrawRectangle($acBrush, $x + 2, $y + 2, $cw - 5, $ch - 5)
    $text = [string]$s.text
    $areaX = $x + 34; $areaW = $cw - 48; $areaY = $y + 6; $areaH = $ch - 12
    $family = if ($s.font) { $s.font } else { "Arial Black" }
    $fsize = 64; $font = $null
    while ($fsize -ge 22) {
        $font = New-Object System.Drawing.Font($family, $fsize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $sz = $g.MeasureString($text, $font)
        if ($sz.Width -le $areaW - 8 -and $sz.Height -le $areaH - 2) { break }
        $font.Dispose(); $fsize -= 3
    }
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
    $rect = [System.Drawing.RectangleF]::new([float]$areaX, [float]$areaY, [float]$areaW, [float]$areaH)
    # subtle dark shadow then text
    $shBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(110, 0, 0, 0))
    $shadowRect = [System.Drawing.RectangleF]::new([float]($areaX + 2), [float]($areaY + 3), [float]$areaW, [float]$areaH)
    $g.DrawString($text, $font, $shBrush, $shadowRect, $sf)
    $g.DrawString($text, $font, $fgBrush, $rect, $sf)
    $shBrush.Dispose(); $sf.Dispose(); $font.Dispose()
    $bgBrush.Dispose(); $fgBrush.Dispose(); $acBrush.Dispose()
    $rects.Add([ordered]@{ id = $s.id; text = $text; kind = $(if ($s.kind) { $s.kind } else { "brand" }); x = [int]$x; y = [int]$y; w = $cw; h = $ch })
}
$g.Dispose()
$dirJ = Split-Path -Parent $OutJpg; if (-not (Test-Path $dirJ)) { New-Item -ItemType Directory -Path $dirJ | Out-Null }
$dirD = Split-Path -Parent $OutJson; if (-not (Test-Path $dirD)) { New-Item -ItemType Directory -Path $dirD | Out-Null }
$codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$ep = New-Object System.Drawing.Imaging.EncoderParameters(1)
$ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality, 88L)
$bmp.Save($OutJpg, $codec, $ep); $bmp.Dispose()
$idSet = @{}; foreach ($s in $signs) { $idSet[$s.id] = $true }
$quads = New-Object System.Collections.Generic.List[object]
foreach ($p in $spec.quadrants.PSObject.Properties) {
    $ids = @($p.Value | Where-Object { $idSet.ContainsKey($_) })
    $quads.Add([ordered]@{ tile = $p.Name; ids = $ids })
}
$out = [ordered]@{
    atlas = "brand_signs"
    size = $size
    cols = $cols; rows = $rows; cellW = $cw; cellH = $ch
    note = "FullMap building fascia signs: real Quirino brands/places (OSM + PH chains) and generic local storefronts; per-tile preferred brand lists checked across all 24 quadrants."
    rects = $rects
    quadrants = $quads
}
$json = $out | ConvertTo-Json -Depth 6
[System.IO.File]::WriteAllText($OutJson, $json, (New-Object System.Text.UTF8Encoding($false)))
"brand_signs: signs=$($signs.Count) size=${size}x${size} -> $OutJpg, $OutJson"
