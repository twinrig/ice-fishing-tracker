# Stops the helper and removes the start-on-sign-in shortcut.
# Does not delete your config unless you pass -RemoveFiles
param([switch]$RemoveFiles)
$ErrorActionPreference = 'Stop'
Get-Process ice-fish-print -ErrorAction SilentlyContinue | Stop-Process -Force
$lnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'Ice Fish Print Helper.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host "Removed $lnk" }
$dest = Join-Path $env:LOCALAPPDATA 'IceFishPrint'
if ($RemoveFiles -and (Test-Path $dest)) {
  Remove-Item $dest -Recurse -Force
  Write-Host "Removed $dest"
} else {
  Write-Host "Left files in $dest (run again with -RemoveFiles to delete them)."
}
Write-Host "Uninstalled. Chrome can still print with --kiosk-printing."
