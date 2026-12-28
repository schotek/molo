param([string]$dir)
Add-Type -AssemblyName System.Drawing
foreach ($spec in @(@('Square150x150Logo',150,150),@('Square44x44Logo',44,44),@('StoreLogo',50,50),@('Wide310x150Logo',310,150))) {
  $bmp = New-Object System.Drawing.Bitmap $spec[1], $spec[2]
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
  $g.Clear([System.Drawing.Color]::FromArgb(255,0,120,212))
  $size = [Math]::Min($spec[1],$spec[2]) * 0.5
  $font = New-Object System.Drawing.Font 'Segoe UI Semibold', $size, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
  $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
  $g.DrawString('M', $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0,0,$spec[1],$spec[2]), $fmt)
  $bmp.Save((Join-Path $dir ($spec[0] + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
}
