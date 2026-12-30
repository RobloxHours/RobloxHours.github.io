# Builds ..\RobloxHours.exe with the compiler that ships with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$site = Split-Path $here
Add-Type -AssemblyName System.Drawing

# Icon: a square block clock
$size = 256
$bmp = New-Object Drawing.Bitmap $size, $size
$g = [Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$yellow = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#ffd23f'))
$ink = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#191919'))
$blue = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#257de0'))
$g.FillRectangle($ink, 8, 8, 240, 240)
$g.FillRectangle($yellow, 32, 32, 192, 192)
$g.FillRectangle($ink, 116, 60, 24, 80)
$g.FillRectangle($blue, 116, 116, 76, 24)
$g.Dispose()
$bmp.Save("$site\icon.png", [Drawing.Imaging.ImageFormat]::Png)

$ico = "$env:TEMP\RobloxHours.ico"
$sizes = 16, 32, 48, 256
$images = foreach ($s in $sizes) {
    $b = New-Object Drawing.Bitmap $bmp, $s, $s
    $m = New-Object IO.MemoryStream
    $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    , $m.ToArray()
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)
    $w.Write($d); $w.Write($d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($d in $images) { $w.Write([byte[]]$d) }
$w.Close()

$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$net\csc.exe" /nologo /target:winexe /optimize+ /platform:anycpu "/win32icon:$ico" "/out:$site\RobloxHours.exe" `
    "/lib:$net\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll `
    /r:UIAutomationTypes.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll `
    "$here\Tracker.cs" "$here\App.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Remove-Item $ico
"Built $site\RobloxHours.exe"
