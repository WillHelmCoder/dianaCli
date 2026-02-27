#!/bin/bash
set -euo pipefail

# Diana CLI - Cross-platform publish script
# Creates ZIP files with forward-slash paths (compatible with Mac/Linux)
# Usage: ./publish.sh [platform]
# Platforms: all, windows, linux, macos

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

PUBLISH_DIR="$SCRIPT_DIR/publish"
PROJECT="src/NETBrain.CLI/NETBrain.CLI.csproj"

RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m'

info()  { echo -e "${BLUE}  -> ${NC}$1"; }
ok()    { echo -e "${GREEN}  OK ${NC}$1"; }

PLATFORMS=(
    "win-x64:windows-x64"
    "win-arm64:windows-arm64"
    "linux-x64:linux-x64"
    "linux-arm64:linux-arm64"
    "osx-x64:macos-x64"
    "osx-arm64:macos-arm64"
)

publish_platform() {
    local rid="$1"
    local name="$2"
    local out_dir="$PUBLISH_DIR/$name"
    local zip_file="$PUBLISH_DIR/diana-${name}.zip"

    info "Publishing $name (RID: $rid)..."

    # Build self-contained
    dotnet publish "$PROJECT" \
        --configuration Release \
        --runtime "$rid" \
        --self-contained true \
        -p:PublishSingleFile=true \
        -p:PublishTrimmed=false \
        --output "$out_dir" \
        --verbosity quiet

    # Create ZIP with forward slashes (cross-platform compatible)
    info "Creating diana-${name}.zip..."
    rm -f "$zip_file"

    # Use zip command which always uses forward slashes
    if command -v zip &>/dev/null; then
        (cd "$out_dir" && zip -qr "$zip_file" .)
    else
        # Fallback: use dotnet/powershell but fix paths
        # PowerShell's Compress-Archive uses backslashes on Windows
        # Instead, use tar+gzip as intermediate or Python
        if command -v python3 &>/dev/null; then
            python3 -c "
import zipfile, os
with zipfile.ZipFile('$zip_file', 'w', zipfile.ZIP_DEFLATED) as zf:
    for root, dirs, files in os.walk('$out_dir'):
        for f in files:
            full = os.path.join(root, f)
            arc = os.path.relpath(full, '$out_dir').replace('\\\\', '/')
            zf.write(full, arc)
"
        elif command -v python &>/dev/null; then
            python -c "
import zipfile, os
with zipfile.ZipFile('$zip_file', 'w', zipfile.ZIP_DEFLATED) as zf:
    for root, dirs, files in os.walk('$out_dir'):
        for f in files:
            full = os.path.join(root, f)
            arc = os.path.relpath(full, '$out_dir').replace('\\\\', '/')
            zf.write(full, arc)
"
        else
            echo "WARNING: No zip or python available. Using PowerShell (may have backslash paths)"
            powershell.exe -Command "Compress-Archive -Path '$out_dir/*' -DestinationPath '$zip_file' -Force"
        fi
    fi

    ok "diana-${name}.zip ($(du -sh "$zip_file" | cut -f1))"
}

filter="${1:-all}"

echo ""
echo -e "${BLUE}Publishing Diana CLI...${NC}"
echo ""

mkdir -p "$PUBLISH_DIR"

for entry in "${PLATFORMS[@]}"; do
    rid="${entry%%:*}"
    name="${entry##*:}"

    case "$filter" in
        all)     publish_platform "$rid" "$name" ;;
        windows) [[ "$rid" == win-* ]]   && publish_platform "$rid" "$name" ;;
        linux)   [[ "$rid" == linux-* ]] && publish_platform "$rid" "$name" ;;
        macos)   [[ "$rid" == osx-* ]]   && publish_platform "$rid" "$name" ;;
        *)       [[ "$name" == *"$filter"* ]] && publish_platform "$rid" "$name" ;;
    esac
done

echo ""
echo -e "${GREEN}Done! ZIPs in: $PUBLISH_DIR${NC}"
echo ""
ls -lh "$PUBLISH_DIR"/diana-*.zip 2>/dev/null
echo ""
