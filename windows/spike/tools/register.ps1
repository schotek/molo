param([string]$manifest)
$ErrorActionPreference = 'Stop'
Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion
(Get-AppxPackage Schotek.MoloSpike).PackageFamilyName
