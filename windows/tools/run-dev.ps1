# Builds Molo (Debug, x64), registers it from its output folder and starts it.
# Debug builds answer tools/dev.ps1 on the pipe molo-dev.
param([switch]$NoStart)
$ErrorActionPreference = 'Stop'
$app = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\Molo.App'))
$out = Join-Path $app 'bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64'
Get-Process Molo -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$out*" } | Stop-Process -Force
Start-Sleep -Milliseconds 500
dotnet build $app -p:Platform=x64 -v:q -nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Add-AppxPackage -Register (Join-Path $out 'AppxManifest.xml') -ForceUpdateFromAnyVersion
$pfn = (Get-AppxPackage Schotek.Molo).PackageFamilyName
if (-not $NoStart) { Start-Process "shell:AppsFolder\$pfn!App" }
$pfn
