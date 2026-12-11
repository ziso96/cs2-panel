# CS2 Panel - ekran shekilinden metn oxuma (Windows-un oz OCR-i)
# Istifade: ocr.ps1 -img <png> -scale 3 [-x -y -w -h]
# Neticə: JSON  [{ "t": "soz", "x": 10, "y": 20, "w": 30, "h": 12, "line": 0 }, ...]  (orijinal sekil koordinatlarinda)
# -mode light: istənilən parlaq piksel; -mode gb: yaşıl və ya göy kanalı parlaq (qırmızı fonu, ölüm tonunu atır)
param([string]$img, [int]$scale = 3, [int]$x = 0, [int]$y = 0, [int]$w = 0, [int]$h = 0, [int]$thr = 170, [string]$mode = 'light')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Await($op, [type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait(); $task.Result }

$src = [Drawing.Bitmap]::FromFile($img)
if ($w -le 0) { $w = $src.Width - $x; $h = $src.Height - $y }
$bw = $w * $scale; $bh = $h * $scale
$big = New-Object Drawing.Bitmap $bw, $bh
$g = [Drawing.Graphics]::FromImage($big); $g.InterpolationMode = 'HighQualityBicubic'
$g.DrawImage($src, (New-Object Drawing.Rectangle 0, 0, $bw, $bh), (New-Object Drawing.Rectangle $x, $y, $w, $h), 'Pixel'); $g.Dispose(); $src.Dispose()
# parlaq piksel (yazi) -> qara, qalani -> ag
$d = $big.LockBits((New-Object Drawing.Rectangle 0, 0, $bw, $bh), 'ReadWrite', 'Format32bppArgb')
$by = New-Object byte[] ($d.Stride * $bh); [Runtime.InteropServices.Marshal]::Copy($d.Scan0, $by, 0, $by.Length)
for ($k = 0; $k -lt $by.Length; $k += 4) {
    if ($mode -eq 'gb') { $m = [Math]::Max($by[$k], $by[$k + 1]) }   # B, G (qırmızı nəzərə alınmır)
    else { $m = [Math]::Max($by[$k], [Math]::Max($by[$k + 1], $by[$k + 2])) }
    $v = if ($m -ge $thr) { 0 } else { 255 }
    $by[$k] = $v; $by[$k + 1] = $v; $by[$k + 2] = $v; $by[$k + 3] = 255
}
[Runtime.InteropServices.Marshal]::Copy($by, 0, $d.Scan0, $by.Length); $big.UnlockBits($d)
$tmp = Join-Path $env:TEMP ('cs2panel_ocr_' + [guid]::NewGuid().ToString('N') + '.png')
$big.Save($tmp, [Drawing.Imaging.ImageFormat]::Png); $big.Dispose()
try {
    $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($tmp)) ([Windows.Storage.StorageFile])
    $stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
    $dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage((New-Object Windows.Globalization.Language 'en-US'))
    $res = Await ($eng.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
    $out = New-Object System.Collections.Generic.List[string]
    $li = 0
    foreach ($line in $res.Lines) {
        foreach ($wd in $line.Words) {
            $r = $wd.BoundingRect
            $t = $wd.Text.Replace('\', '\\').Replace('"', '\"')
            $out.Add(('{{"t":"{0}","x":{1},"y":{2},"w":{3},"h":{4},"line":{5}}}' -f $t,
                [int]($r.X / $scale + $x), [int]($r.Y / $scale + $y), [int]($r.Width / $scale), [int]($r.Height / $scale), $li))
        }
        $li++
    }
    $stream.Dispose()
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    '[' + ($out -join ',') + ']'
} finally { Remove-Item $tmp -ErrorAction SilentlyContinue }
