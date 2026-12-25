#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GAME_DIR="${1:-$(cd "$SCRIPT_DIR/../.." && pwd)}"

# Verify the game directory
if [ ! -d "$GAME_DIR/BepInEx/interop" ]; then
    echo "ERROR: BepInEx interop directory not found at: $GAME_DIR/BepInEx/interop"
    echo "BepInEx writes it the first time the game is launched, so start the game once and try again."
    echo "Usage: $0 [GAME_DIR]"
    exit 1
fi

# Clean previous tools
rm -rf "$SCRIPT_DIR/tools"

# Create target directories
mkdir -p "$SCRIPT_DIR/tools/interop"
mkdir -p "$SCRIPT_DIR/tools/bepinex-core"
mkdir -p "$SCRIPT_DIR/tools/spt-plugins"
mkdir -p "$SCRIPT_DIR/tools/bepinex-patchers"

# Copy DLLs
echo "Copying interop DLLs..."
cp "$GAME_DIR/BepInEx/interop/"*.dll "$SCRIPT_DIR/tools/interop/"

echo "Copying BepInEx core DLLs..."
cp "$GAME_DIR/BepInEx/core/"*.dll "$SCRIPT_DIR/tools/bepinex-core/"

echo "Copying SPT plugin DLLs..."
cp "$GAME_DIR/BepInEx/plugins/sptushonka/"*.dll "$SCRIPT_DIR/tools/spt-plugins/"

echo "Copying BepInEx patcher DLLs..."
if [ -d "$GAME_DIR/BepInEx/patchers" ] && compgen -G "$GAME_DIR/BepInEx/patchers/*.dll" > /dev/null; then
    cp "$GAME_DIR/BepInEx/patchers/"*.dll "$SCRIPT_DIR/tools/bepinex-patchers/"
else
    echo "  (no patcher DLLs found, skipping)"
fi

# Pack
echo "Packing NuGet package..."
dotnet pack "$SCRIPT_DIR/NarcoNet.GameReferences.csproj" -o "$SCRIPT_DIR/bin/"

echo "Done! Package created in $SCRIPT_DIR/bin/"
