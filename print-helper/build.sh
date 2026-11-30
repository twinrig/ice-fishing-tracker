#!/bin/sh
set -e
cd "$(dirname "$0")"
go test ./...
mkdir -p dist
GOOS=windows GOARCH=amd64 go build -ldflags="-s -w" -o dist/ice-fish-print.exe .
# Zip for the GitHub Release (run from this folder).
cd dist
cp ../config.txt ../start.bat ../install-startup.ps1 ../uninstall-startup.ps1 ../README.md .
# zip may not have a 'zip' command; use python
python3 - << 'PY'
import zipfile, os
os.chdir(os.path.dirname(__file__) if False else ".")
names = ["ice-fish-print.exe", "config.txt", "start.bat", "install-startup.ps1", "uninstall-startup.ps1", "README.md"]
with zipfile.ZipFile("ice-fish-print-windows-amd64.zip", "w", zipfile.ZIP_DEFLATED) as z:
    for n in names:
        z.write(n)
print("wrote dist/ice-fish-print-windows-amd64.zip")
PY
