# Builds "Redragon K552 Control.exe" with the compiler that comes with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force build | Out-Null

# App icon: an original dragon mask on a dark keycap, drawn at each size. Points are on a 256 grid, right half only.
Add-Type -AssemblyName System.Drawing
$face = (128,96),(148,78),(166,82),(196,58),(208,14),(230,62),(212,104),(238,112),(208,136),(226,158),(190,164),(176,190),(160,204),(152,232),(128,244)
$eye = (146,142),(192,118),(182,146),(156,156)
$nostril = (136,216),(148,204),(146,220)
function Flip($pts) { for ($n = $pts.Count - 1; $n -ge 0; $n--) { , @((256 - $pts[$n][0]), $pts[$n][1]) } }
$images = foreach ($s in 16, 20, 24, 32, 48, 256) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($s / 256, $s / 256)
    foreach ($layer in @(@('#0B0A0B', 248), @('#29262A', 232))) {
        $h = $layer[1]; $p = New-Object Drawing.Drawing2D.GraphicsPath
        $p.AddArc(4, 4, 104, 104, 180, 90); $p.AddArc(148, 4, 104, 104, 270, 90); $p.AddArc(148, $h - 100, 104, 104, 0, 90); $p.AddArc(4, $h - 100, 104, 104, 90, 90); $p.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($layer[0]))), $p)
    }
    $shapes = @($face + @(Flip $face)), $eye, @(Flip $eye)
    if ($s -gt 32) { $shapes += , $nostril; $shapes += , @(Flip $nostril); $g.TranslateTransform(22, 14); $g.ScaleTransform(0.83, 0.83) }
    else { $g.TranslateTransform(8, 2); $g.ScaleTransform(0.94, 0.94) } # small sizes: bigger face, no nostrils
    $p = New-Object Drawing.Drawing2D.GraphicsPath # overlapping shapes cut holes
    foreach ($shape in $shapes) { $p.AddPolygon([Drawing.PointF[]]@($shape | ForEach-Object { New-Object Drawing.PointF $_[0], $_[1] })) }
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#E0232E'))), $p)
    $m = New-Object IO.MemoryStream; $bmp.Save($m, [Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
    [pscustomobject]@{ Size = $s; Bytes = $m.ToArray() }
}
$out = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\build\app.ico"))
$out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $d = [byte]($i.Size % 256); $out.Write($d); $out.Write($d); $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]32)
    $out.Write([uint32]$i.Bytes.Length); $out.Write([uint32]$offset); $offset += $i.Bytes.Length
}
foreach ($i in $images) { $out.Write([byte[]]$i.Bytes) }
$out.Close()

& "$fw\csc.exe" /nologo /utf8output /optimize /warn:4 /target:winexe '/out:Redragon K552 Control.exe' /win32icon:build\app.ico /win32manifest:src\app.manifest `
    /resource:src\MainWindow.xaml,MainWindow.xaml /resource:build\app.ico,app.ico /lib:"$fw\WPF" `
    /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationTypes.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
    src\Keys.cs src\Config.cs src\Engine.cs src\Native.cs src\Lighting.cs src\App.cs
if ($LASTEXITCODE) { throw 'Build failed. Close Redragon K552 Control from its tray icon first if it is running.' }
'Built Redragon K552 Control.exe'
