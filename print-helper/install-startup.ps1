# Installs the print helper for this Windows user and starts it at sign-in.
# Right-click → Run with PowerShell, or:
#   powershell -ExecutionPolicy Bypass -File install-startup.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$exeSrc = Join-Path $here 'ice-fish-print.exe'
if (-not (Test-Path $exeSrc)) {
  Write-Host "ice-fish-print.exe was not found next to this script." -ForegroundColor Red
  Write-Host "Unzip the whole download first, then run install-startup.ps1 from that folder."
  exit 1
}

$dest = Join-Path $env:LOCALAPPDATA 'IceFishPrint'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item $exeSrc (Join-Path $dest 'ice-fish-print.exe') -Force
foreach ($extra in @('start.bat','uninstall-startup.ps1','README.md')) {
  $src = Join-Path $here $extra
  if (Test-Path $src) { Copy-Item $src (Join-Path $dest $extra) -Force }
}
$configSrc = Join-Path $here 'config.txt'
$configDest = Join-Path $dest 'config.txt'
if (-not (Test-Path $configDest)) {
  Copy-Item $configSrc $configDest
  Write-Host "Wrote a new config at $configDest"
} else {
  Write-Host "Keeping your existing config at $configDest"
}

$startup = [Environment]::GetFolderPath('Startup')
$lnkPath = Join-Path $startup 'Ice Fish Print Helper.lnk'
$w = New-Object -ComObject WScript.Shell
$lnk = $w.CreateShortcut($lnkPath)
$lnk.TargetPath = Join-Path $dest 'ice-fish-print.exe'
$lnk.WorkingDirectory = $dest
$lnk.WindowStyle = 7
$lnk.Description = 'Ice Fish Fest silent ticket printer (this PC only)'
$lnk.Save()
Write-Host "Start-on-sign-in shortcut: $lnkPath"

Get-Process ice-fish-print -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process -FilePath (Join-Path $dest 'ice-fish-print.exe') -WorkingDirectory $dest -WindowStyle Minimized
Start-Sleep -Seconds 1

try {
  $s = Invoke-RestMethod -Uri 'http://127.0.0.1:17777/status' -TimeoutSec 3
  Write-Host "Helper is running. Printer in config: $($s.printer)  found: $($s.printer_found)  paper: $($s.paper)" -ForegroundColor Green
  if (-not $s.printer_found) {
    Write-Host "Windows does not list that printer name. Open Printers & scanners, copy the exact name, and paste it into:" -ForegroundColor Yellow
    Write-Host "  $configDest"
    Write-Host "Then run this installer again (or start.bat)."
  }
  if ($s.sumatra_found -and $s.sumatra) {
    Write-Host "SumatraPDF: $($s.sumatra)"
  }
  if (-not $s.sumatra_found) {
    Write-Host "SumatraPDF was not found." -ForegroundColor Yellow
    if ($s.sumatra_tried) {
      Write-Host "Looked in:" -ForegroundColor Yellow
      $s.sumatra_tried | ForEach-Object { Write-Host "  $_" }
    }
    Write-Host "If it is installed (often in %LOCALAPPDATA%\SumatraPDF\SumatraPDF.exe), add this line to:" -ForegroundColor Yellow
    Write-Host "  $configDest"
    Write-Host "  sumatra = C:\Users\$env:USERNAME\AppData\Local\SumatraPDF\SumatraPDF.exe"
    Write-Host "Then restart the helper (Task Manager: end ice-fish-print.exe, then run start.bat or re-run this installer)."
  }
} catch {
  Write-Host "The helper was started, but http://127.0.0.1:17777/status did not answer yet. Try that address in your browser." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "Done. Keep using your Chrome weigh-in shortcut as usual."
Write-Host "You can leave --kiosk-printing on the shortcut; it is only the fallback if this helper is not running."
