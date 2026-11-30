@echo off
cd /d "%~dp0"
rem Stop a copy that is already running so this script also works as a restart.
taskkill /IM ice-fish-print.exe /F >nul 2>&1
echo Starting the Ice Fish Fest print helper...
echo Leave this window open while you weigh fish. Close it to stop the helper.
echo Check: http://127.0.0.1:17777/status
echo.
ice-fish-print.exe
echo.
echo The helper has stopped.
pause
