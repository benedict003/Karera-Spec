# Scenic Vista pass (Dec 2026): one-shot retint of the PlantsKit leaf atlas.
# Bright yellow-green leaf tiles (HSL hue 50-100, sat >= 0.28, light >= 0.32)
# are shifted 70 % toward hue 112 (green), saturation x0.90, lightness x0.86.
# Alpha and all other pixels stay untouched. Run ONLY on the original atlas
# (the shipped PlantsKitAtlas.png is already retinted; rerunning re-darkens it):
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/retint_plants_atlas.ps1 -src <original.png> -dst Assets/KareraSpec/Resources/Textures/PlantsKit/PlantsKitAtlas.png
# The C# block prints pixel/hit stats twice (dry run, then the real write).
param([string]$src,[string]$dst)
Add-Type -AssemblyName System.Drawing
$code = @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class AtlasRetint
{
    static void ToHsl(double r, double g, double b, out double h, out double s, out double l)
    {
        double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
        l = (mx + mn) * 0.5;
        if (mx - mn < 1e-9) { h = 0; s = 0; return; }
        double d = mx - mn;
        s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
        if (mx == r) h = (g - b) / d + (g < b ? 6 : 0);
        else if (mx == g) h = (b - r) / d + 2;
        else h = (r - g) / d + 4;
        h *= 60.0;
    }
    static double Hue2Rgb(double p, double q, double t)
    {
        if (t < 0) t += 1; if (t > 1) t -= 1;
        if (t < 1.0 / 6) return p + (q - p) * 6 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
        return p;
    }
    static void FromHsl(double h, double s, double l, out double r, out double g, out double b)
    {
        if (s < 1e-9) { r = g = b = l; return; }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        h = ((h % 360) + 360) % 360 / 360.0;
        r = Hue2Rgb(p, q, h + 1.0 / 3); g = Hue2Rgb(p, q, h); b = Hue2Rgb(p, q, h - 1.0 / 3);
    }
    public static string Run(string src, string dst, double hueLo, double hueHi, double hueTarget, double hueBlend,
        double satMin, double lightMin, double satMul, double lightMul, bool apply)
    {
        using (var bmp = new Bitmap(src))
        using (var work = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb))
        {
            using (var gg = Graphics.FromImage(work)) { gg.DrawImageUnscaled(bmp, 0, 0); }
            var rect = new Rectangle(0, 0, work.Width, work.Height);
            var data = work.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int len = data.Stride * data.Height;
            byte[] px = new byte[len];
            Marshal.Copy(data.Scan0, px, 0, len);
            long total = 0, hit = 0; double hs = 0, ss = 0, ls = 0;
            for (int y = 0; y < work.Height; y++)
            {
                int row = y * data.Stride;
                for (int x = 0; x < work.Width; x++)
                {
                    int i = row + x * 4;
                    if (px[i + 3] < 24) continue;
                    double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                    double h, s, l; ToHsl(r, g, b, out h, out s, out l);
                    total++;
                    if (h >= hueLo && h <= hueHi && s >= satMin && l >= lightMin)
                    {
                        hit++; hs += h; ss += s; ls += l;
                        if (apply)
                        {
                            double nh = h + (hueTarget - h) * hueBlend;
                            double ns = Math.Min(1, s * satMul), nl = Math.Min(1, l * lightMul);
                            double nr, ng, nb; FromHsl(nh, ns, nl, out nr, out ng, out nb);
                            px[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(nb * 255)));
                            px[i + 1] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(ng * 255)));
                            px[i + 2] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(nr * 255)));
                        }
                    }
                }
            }
            Marshal.Copy(px, 0, data.Scan0, len);
            work.UnlockBits(data);
            if (apply) work.Save(dst, ImageFormat.Png);
            return string.Format("pixels={0} hits={1} ({2:0.0}%) avgH={3:0.0} avgS={4:0.00} avgL={5:0.00}", total, hit,
                total > 0 ? 100.0 * hit / total : 0, hit > 0 ? hs / hit : 0, hit > 0 ? ss / hit : 0, hit > 0 ? ls / hit : 0);
        }
    }
}
"@
Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing
[AtlasRetint]::Run($src, $dst, 50, 100, 112, 0.70, 0.28, 0.32, 0.90, 0.86, $false)
[AtlasRetint]::Run($src, $dst, 50, 100, 112, 0.70, 0.28, 0.32, 0.90, 0.86, $true)
