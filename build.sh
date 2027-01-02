#!/bin/bash
# Tests and packages the Windows app. FRAMES=folder adds the tests with the recording of the old menu.
set -euo pipefail
cd "$(dirname "$0")"
if [[ -x .tools/dotnet/dotnet ]]; then export DOTNET_ROOT="$PWD/.tools/dotnet" PATH="$PWD/.tools/dotnet:$PATH"; fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet build tests -c Release -v q
# Test while packaging. The zip is only written if every test passes.
# The parts don't depend on each other, so a few run side by side.
run() {
  local log; log=$(mktemp)
  if dotnet tests/bin/Release/net10.0/Tests.dll "$@" > "$log" 2>&1; then echo "ok     ${*:-main tests}"; else cat "$log"; echo "FAILED ${*:-main tests}"; return 1; fi
}
(
  failed=0
  run factory & a=$!; run stress 1 & b=$!; run stress 1 munitions & c=$!; run stress 1 rocket & d=$!; run screens dist/screenshots & e=$!
  for job in $a $b $c $d $e; do wait $job || failed=1; done
  # Reading pictures keeps the processor busy, so these run two at a time.
  run ${FRAMES:+"$FRAMES"} & a=$!; run factory 0 & b=$!
  for job in $a $b; do wait $job || failed=1; done
  for pair in "1366 1600" "1680 1920" "2560 3840"; do
    read -r one two <<< "$pair"
    run factory "$one" & a=$!; run factory "$two" & b=$!
    for job in $a $b; do wait $job || failed=1; done
  done
  exit $failed
) & tests=$!
out="dist/Assembly Desk for Windows"
rm -rf "dist/Assembly Desk for Windows" "dist/Assembly Desk for Windows.zip"
dotnet publish src/App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -v q -o "$out"
wait "$tests"
rm -f "$out"/*.pdb "$out"/*.lib
# Windows line endings and a UTF-8 marker, so Notepad shows it correctly.
{ printf '\xef\xbb\xbf'; sed $'s/$/\\\r/' README-Windows.txt; } > "$out/README.txt"
cp "$out/README.txt" dist/README.txt
(cd dist && zip -qr "Assembly Desk for Windows.zip" "Assembly Desk for Windows")
echo "Packaged $out.zip"
