#!/bin/sh
# Builds, tests and publishes the Windows weigh-in app (self-contained single-file win-x64) into artifacts/.
# Works on Linux/macOS/Windows (Git Bash) with the .NET 8 SDK.
set -e
cd "$(dirname "$0")"
dotnet test tests/IceFishWeighIn.Tests -c Release
rm -rf artifacts && mkdir -p artifacts/IceFishWeighIn
dotnet publish src/IceFishWeighIn -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/publish
cp artifacts/publish/IceFishWeighIn.exe artifacts/IceFishWeighIn/
cp README.md artifacts/IceFishWeighIn/README.md
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
python3 - "$VERSION" << 'PY'
import os, sys, zipfile
v = sys.argv[1]
out = f"artifacts/IceFishWeighIn-{v}-win-x64.zip"
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for n in ("IceFishWeighIn.exe", "README.md"):
        z.write(os.path.join("artifacts/IceFishWeighIn", n), f"IceFishWeighIn/{n}")
print("wrote", out)
PY
