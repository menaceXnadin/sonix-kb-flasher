#!/bin/sh
# Decompile a raw Sonix firmware image to C with Ghidra headless.
#   ./run-headless.sh stock.bin out.c        (needs Ghidra's analyzeHeadless on PATH)
set -e
FW="$1"; OUT="$2"; HERE="$(cd "$(dirname "$0")" && pwd)"; PROJ="$(mktemp -d)"
analyzeHeadless "$PROJ" fw -import "$FW" -processor ARM:LE:32:Cortex -loader BinaryLoader -loader-baseAddr 0 \
  -scriptPath "$HERE" -preScript SeedVectors.java -postScript DecompAll.java "$OUT"
rm -rf "$PROJ"
