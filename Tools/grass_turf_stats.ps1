# Prints sRGB + linear mean / p5 / p95 of an image (used to calibrate the
# grass turf tile and the corridor vertex-colour scale).
# usage: powershell -File Tools/grass_turf_stats.ps1 <image>
param([Parameter(Mandatory=$true)][string]$Path)
Add-Type -AssemblyName System.Drawing
$bmp = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Path))
$n = 0; $sr = 0.0; $sg = 0.0; $sb = 0.0; $lr = 0.0; $lg = 0.0; $lb = 0.0
$minL = 99.0; $maxL = -1.0
$step = [Math]::Max(1, [int]($bmp.Width / 256))
for ($y = 0; $y -lt $bmp.Height; $y += $step) {
  for ($x = 0; $x -lt $bmp.Width; $x += $step) {
    $c = $bmp.GetPixel($x, $y)
    $sr += $c.R; $sg += $c.G; $sb += $c.B
    $r = $c.R / 255.0; $g = $c.G / 255.0; $b = $c.B / 255.0
    $r = if ($r -le 0.04045) { $r / 12.92 } else { [Math]::Pow(($r + 0.055) / 1.055, 2.4) }
    $g = if ($g -le 0.04045) { $g / 12.92 } else { [Math]::Pow(($g + 0.055) / 1.055, 2.4) }
    $b = if ($b -le 0.04045) { $b / 12.92 } else { [Math]::Pow(($b + 0.055) / 1.055, 2.4) }
    $lr += $r; $lg += $g; $lb += $b
    $lum = 0.2126 * $r + 0.7152 * $g + 0.0722 * $b
    if ($lum -lt $minL) { $minL = $lum }
    if ($lum -gt $maxL) { $maxL = $lum }
    $n++
  }
}
$bw = $bmp.Width; $bh = $bmp.Height
$bmp.Dispose()
"size=${bw}x${bh} samples=$n"
"mean sRGB  = {0:F1}, {1:F1}, {2:F1}" -f ($sr / $n), ($sg / $n), ($sb / $n)
"mean linear= {0:F4}, {1:F4}, {2:F4}" -f ($lr / $n), ($lg / $n), ($lb / $n)
"lum linear min={0:F4} max={1:F4}" -f $minL, $maxL
