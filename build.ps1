# Builds Flare Engine with the C# compiler that ships with Windows (no SDK needed).
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force "$root\bin" | Out-Null

# Icon: give the gear a white outline so it stays visible on dark backgrounds, then
# pack it into a multi-size .ico. assets\flare.png is the untouched source art; the
# outlined 512px copy (assets\flare_outlined.png) is what the apps embed as their logo.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class FlareOutline
{
    // Scales the art into the square inset by the outline width, then lays a #FFFFFF
    // outline of that width (anti-aliased) behind every non-transparent pixel.
    public static Bitmap Render(Image src, int size)
    {
        int t = Math.Max(1, (int)Math.Round(size / 32.0));
        Bitmap art = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(art))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(t, t, size - 2 * t, size - 2 * t));
        }
        Rectangle rect = new Rectangle(0, 0, size, size);
        BitmapData d = art.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int[] px = new int[size * size];
        Marshal.Copy(d.Scan0, px, 0, px.Length);
        int[] res = new int[px.Length];
        int R = t + 1;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double o = 0;
                for (int dy = -R; dy <= R && o < 1; dy++)
                {
                    int ny = y + dy; if (ny < 0 || ny >= size) continue;
                    for (int dx = -R; dx <= R; dx++)
                    {
                        int nx = x + dx; if (nx < 0 || nx >= size) continue;
                        int a = (px[ny * size + nx] >> 24) & 255; if (a == 0) continue;
                        // Small icons: square kernel so diagonals stay solid; large: round, anti-aliased.
                        double cov = t <= 2 ? (Math.Max(Math.Abs(dx), Math.Abs(dy)) <= t ? 1 : 0)
                                            : Math.Min(1, Math.Max(0, t + 1 - Math.Sqrt(dx * dx + dy * dy)));
                        // Half-transparent edge pixels still count as solid, so the outline stays pure white.
                        o = Math.Max(o, cov * Math.Min(1, a / 128.0));
                    }
                }
                int p = px[y * size + x];
                double A = ((p >> 24) & 255) / 255.0;
                double outA = A + o * (1 - A);
                if (outA <= 0) { res[y * size + x] = 0; continue; }
                double w = o * (1 - A) * 255;
                int r = (int)Math.Round((((p >> 16) & 255) * A + w) / outA);
                int gr = (int)Math.Round((((p >> 8) & 255) * A + w) / outA);
                int b = (int)Math.Round(((p & 255) * A + w) / outA);
                res[y * size + x] = ((int)Math.Round(outA * 255) << 24) | (Math.Min(255, r) << 16) | (Math.Min(255, gr) << 8) | Math.Min(255, b);
            }
        Marshal.Copy(res, 0, d.Scan0, res.Length);
        art.UnlockBits(d);
        return art;
    }
}
'@
$png = "$root\assets\flare.png"; $ico = "$root\assets\flare.ico"; $logo = "$root\assets\flare_outlined.png"
$src = [System.Drawing.Image]::FromFile($png)
$big = [FlareOutline]::Render($src, 512); $big.Save($logo, [System.Drawing.Imaging.ImageFormat]::Png); $big.Dispose()
$sizes = 256, 64, 48, 32, 24, 16
$blobs = foreach ($s in $sizes) {
    $bmp = [FlareOutline]::Render($src, $s)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$src.Dispose()
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write([byte]($sizes[$i] % 256)); $bw.Write([byte]($sizes[$i] % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$blobs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
[System.IO.File]::WriteAllBytes($ico, $out.ToArray())

$core = "$root\src\Native.cs", "$root\src\Scanner.cs", "$root\src\Tracker.cs"
$ui = Get-ChildItem "$root\src\*.cs" | Where-Object { $core -notcontains $_.FullName } | ForEach-Object FullName

if ($ui) {
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /unsafe "/out:$root\bin\FlareEngine.exe" `
        "/win32icon:$ico" "/resource:$logo,flare.png" /r:System.Windows.Forms.dll /r:System.Drawing.dll $core $ui
    if ($LASTEXITCODE) { throw 'FlareEngine build failed' }

    # Installer: "dist\Flare Engine Setup.exe" carries FlareEngine.exe and Uninstall.exe inside itself;
    # it installs them as "Flare Engine.exe" and "Uninstall Flare Engine.exe".
    $shared = "$root\src\Native.cs", "$root\src\Scanner.cs", "$root\src\UI.cs", "$root\installer\Common.cs"
    New-Item -ItemType Directory -Force "$root\dist" | Out-Null
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /unsafe "/out:$root\bin\Uninstall.exe" `
        "/win32icon:$ico" "/resource:$logo,flare.png" /r:System.Windows.Forms.dll /r:System.Drawing.dll $shared "$root\installer\Uninstall.cs"
    if ($LASTEXITCODE) { throw 'Uninstall build failed' }
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /unsafe "/out:$root\dist\Flare Engine Setup.exe" `
        "/win32icon:$ico" "/resource:$logo,flare.png" "/resource:$root\bin\FlareEngine.exe,FlareEngine.exe" "/resource:$root\bin\Uninstall.exe,Uninstall.exe" `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll $shared "$root\installer\Setup.cs"
    if ($LASTEXITCODE) { throw 'Setup build failed' }
}
if ($Test) {
    & $csc /nologo /target:exe /platform:x64 /optimize+ /unsafe "/out:$root\bin\Target.exe" "$root\test\Target.cs"
    if ($LASTEXITCODE) { throw 'Target build failed' }
    & $csc /nologo /target:exe /platform:x64 /optimize+ /unsafe "/out:$root\bin\SelfTest.exe" $core "$root\test\SelfTest.cs"
    if ($LASTEXITCODE) { throw 'SelfTest build failed' }
    & "$root\bin\SelfTest.exe" "$root\bin\Target.exe"
}
