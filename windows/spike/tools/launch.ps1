param([string]$pfn)
Start-Process ("shell:AppsFolder\" + $pfn + "!App")
