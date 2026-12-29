# Renders share/molo.svg with Edge and writes every size the package, the
# taskbar, the title bar and the tray ask for. Usage: make-icons.ps1 <svg> <Assets dir>
param([string]$svg, [string]$out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$out = (Resolve-Path $out).Path
$markup = (Get-Content $svg -Raw) -replace '(<svg[^>]*?) width="64" height="64"', '$1'
$html = "<!doctype html><html><head><style>html,body{margin:0;background:transparent}svg{display:block;width:1024px;height:1024px}</style></head><body>$markup</body></html>"
$url = 'data:text/html;base64,' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($html))
$big = Join-Path $out 'icon1024.tmp.png'
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$profile = Join-Path ([IO.Path]::GetTempPath()) ('molo-icons-' + [guid]::NewGuid())
$ErrorActionPreference = 'Continue'
& $edge --headless=new --disable-gpu --hide-scrollbars --no-first-run "--user-data-dir=$profile" --default-background-color=00000000 --window-size=1024,1024 "--screenshot=$big" $url 2>&1 | Out-Null
$ErrorActionPreference = 'Stop'
for ($i = 0; $i -lt 50 -and -not (Test-Path $big); $i++) { Start-Sleep -Milliseconds 200 }
$source = [System.Drawing.Image]::FromFile($big)

# The icon, size by size, on a transparent canvas; share is how much of the
# shorter side it takes.
function Save-Icon([string]$name, [int]$w, [int]$h, [double]$share = 1.0) {
  $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.SmoothingMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)
  $side = [int][Math]::Round([Math]::Min($w, $h) * $share)
  $g.DrawImage($source, [int](($w - $side) / 2), [int](($h - $side) / 2), $side, $side)
  $g.Dispose()
  $path = Join-Path $out $name
  $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  return $path
}

Get-ChildItem $out -Filter '*.png' | Where-Object { $_.Name -ne 'icon1024.tmp.png' } | Remove-Item
foreach ($s in @(@(100,44),@(125,55),@(150,66),@(200,88),@(400,176))) { Save-Icon "Square44x44Logo.scale-$($s[0]).png" $s[1] $s[1] | Out-Null }
foreach ($t in 16,20,24,30,32,36,40,48,60,64,72,80,96,256) {
  Save-Icon "Square44x44Logo.targetsize-$t.png" $t $t | Out-Null
  Save-Icon "Square44x44Logo.targetsize-${t}_altform-unplated.png" $t $t | Out-Null
  Save-Icon "Square44x44Logo.targetsize-${t}_altform-lightunplated.png" $t $t | Out-Null
}
foreach ($s in @(@(100,150),@(200,300),@(400,600))) { Save-Icon "Square150x150Logo.scale-$($s[0]).png" $s[1] $s[1] 0.66 | Out-Null }
foreach ($s in @(@(100,310,150),@(200,620,300))) { Save-Icon "Wide310x150Logo.scale-$($s[0]).png" $s[1] $s[2] 0.66 | Out-Null }
foreach ($s in @(@(100,50),@(200,100),@(400,200))) { Save-Icon "StoreLogo.scale-$($s[0]).png" $s[1] $s[1] | Out-Null }

# molo.ico for the window, the taskbar while it runs, and the tray: PNG entries.
$sizes = 16,20,24,32,40,48,64,256
$images = foreach ($s in $sizes) { ,[IO.File]::ReadAllBytes((Save-Icon "ico-$s.tmp.png" $s $s)) }
$ico = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
  $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
  $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
[IO.File]::WriteAllBytes((Join-Path $out 'molo.ico'), $ico.ToArray())
$source.Dispose()
Get-ChildItem $out -Filter '*.tmp.png' | Remove-Item
"$((Get-ChildItem $out).Count) files in $out"
