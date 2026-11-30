@echo off
cd /d "%~dp0"
echo Starting the Ice Fish Fest print helper...
echo Leave this window open while you weigh fish. Close it to stop the helper.
echo Check: http://127.0.0.1:17777/status
echo.
ice-fish-print.exe
echo.
echo The helper has stopped.
pause
