# Draws the Rootlet icon (gold gem with roots on night-blue slate) at several sizes and writes app/app.ico.
# Usage: powershell -File tools/make-icon.ps1 [-Out app/app.ico] [-PreviewPng path.png]
param([string]$Out = "$PSScriptRoot\..\app\app.ico", [string]$PreviewPng = "")
Add-Type -AssemblyName System.Drawing
$gold1 = [System.Drawing.ColorTranslator]::FromHtml('#EBD9A8'); $gold2 = [System.Drawing.ColorTranslator]::FromHtml('#BFA16A')
$bg1 = [System.Drawing.ColorTranslator]::FromHtml('#2E354C'); $bg2 = [System.Drawing.ColorTranslator]::FromHtml('#171B27')
$dark = [System.Drawing.ColorTranslator]::FromHtml('#1E2332')

function Diamond([single]$cx, [single]$cy, [single]$r) {
    return [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $cx, ($cy - $r)), (New-Object System.Drawing.PointF ($cx + $r), $cy),
        (New-Object System.Drawing.PointF $cx, ($cy + $r)), (New-Object System.Drawing.PointF ($cx - $r), $cy))
}

function Draw([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $u = $S / 256.0
    $big = $S -ge 48                                   # small sizes: simpler, bolder shapes
    # rounded square background
    $rad = 54 * $u; $d = 2 * $rad; $x0 = 1 * $u; $x1 = $S - 1 * $u
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x0, $x0, $d, $d, 180, 90); $path.AddArc($x1 - $d, $x0, $d, $d, 270, 90)
    $path.AddArc($x1 - $d, $x1 - $d, $d, $d, 0, 90); $path.AddArc($x0, $x1 - $d, $d, $d, 90, 90); $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $S, $S
    $g.FillPath((New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $bg1, $bg2, 90), $path)
    $g.DrawPath([System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(150, $gold2), [single][Math]::Max(1, 3 * $u)), $path)
    # gem: gold ring + dark gap + gold core
    $cx = 128 * $u; $cy = $(if ($big) { 110 * $u } else { 128 * $u })
    $ro = $(if ($big) { 84 } else { 100 }) * $u; $ri = $(if ($big) { 58 } else { 62 }) * $u; $rc = $(if ($big) { 32 } else { 36 }) * $u
    $gb = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF $cx, ($cy - $ro)), (New-Object System.Drawing.PointF $cx, ($cy + $ro)), $gold1, $gold2
    $g.FillPolygon($gb, (Diamond $cx $cy $ro))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush $dark), (Diamond $cx $cy $ri))
    $g.FillPolygon($gb, (Diamond $cx $cy $rc))
    if ($big) {                                         # the roots hanging from the gem: curved, branching outwards
        $pen = [System.Drawing.Pen]::new($gold2, [single](7 * $u)); $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
        $thin = [System.Drawing.Pen]::new($gold2, [single](5 * $u)); $thin.StartCap = 'Round'; $thin.EndCap = 'Round'
        function P([double]$x, [double]$y) { return New-Object System.Drawing.PointF ([single]($x * $u)), ([single]($y * $u + $cy - 110 * $u)) }
        $g.DrawLine($pen, (P 128 194), (P 128 238))                                    # tap root
        foreach ($m in 1, -1) {                                                        # left and right side roots
            $g.DrawBezier($pen, (P 128 200), (P (128 - 14 * $m) 220), (P (128 - 30 * $m) 228), (P (128 - 50 * $m) 240))
            $g.DrawLine($thin, (P (128 - 28 * $m) 224), (P (128 - 26 * $m) 242))      # twig
            $g.DrawLine($thin, (P 128 220), (P (128 + 16 * $m) 234))                   # small root off the tap root
        }
    }
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = Draw $s; $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($PreviewPng -and $s -eq 256) { $b.Save($PreviewPng) }
    ,$ms.ToArray(); $b.Dispose()
}
# ICO container with PNG frames
$fs = [System.IO.File]::Create((Resolve-Path -LiteralPath (Split-Path $Out)).Path + '\' + (Split-Path $Out -Leaf))
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = $(if ($s -ge 256) { 0 } else { $s })
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close(); $fs.Close()
"wrote $Out ($($sizes.Count) sizes)"
