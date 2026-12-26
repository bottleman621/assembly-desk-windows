#!/bin/bash
# Tests and packages the Windows app. FRAMES=folder adds the recording tests.
set -euo pipefail
cd "$(dirname "$0")"
if [[ -x .tools/dotnet/dotnet ]]; then export DOTNET_ROOT="$PWD/.tools/dotnet" PATH="$PWD/.tools/dotnet:$PATH"; fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet build tests -c Release -v q
# Test while packaging. The zip is only written if every test passes.
if [[ -n "${FRAMES:-}" ]]; then set -- "$FRAMES" dist/screenshots; else set --; fi
dotnet tests/bin/Release/net10.0/Tests.dll "$@" & tests=$!
out="dist/Assembly Desk for Windows"
rm -rf "$out" "$out.zip"
dotnet publish src/App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -v q -o "$out"
wait "$tests"
rm -f "$out"/*.pdb "$out"/*.lib
# Windows line endings and a UTF-8 marker, so Notepad shows it correctly.
{ printf '\xef\xbb\xbf'; sed $'s/$/\\\r/' README-Windows.txt; } > "$out/README.txt"
cp "$out/README.txt" dist/README.txt
(cd dist && zip -qr "Assembly Desk for Windows.zip" "Assembly Desk for Windows")
echo "Packaged $out.zip"
