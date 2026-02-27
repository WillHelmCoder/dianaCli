#!/bin/bash
set -euo pipefail

# Diana CLI Installer
# Usage: curl -fsSL https://raw.githubusercontent.com/WillHelmCoder/dianaCli/main/install.sh | bash

REPO="WillHelmCoder/dianaCli"
INSTALL_DIR="$HOME/.diana/bin"
VERSION="${DIANA_VERSION:-latest}"

# Colors
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m'

info()  { echo -e "${BLUE}  -> ${NC}$1"; }
ok()    { echo -e "${GREEN}  OK ${NC}$1"; }
warn()  { echo -e "${YELLOW}  !! ${NC}$1"; }
fail()  { echo -e "${RED}  ERROR ${NC}$1"; exit 1; }

echo ""
echo -e "${BLUE}Installing Diana CLI...${NC}"
echo ""

# Detect OS and architecture
detect_platform() {
    local os arch

    case "$(uname -s)" in
        Linux*)  os="linux" ;;
        Darwin*) os="macos" ;;
        *)       fail "Unsupported OS: $(uname -s). Diana supports Linux and macOS." ;;
    esac

    case "$(uname -m)" in
        x86_64|amd64)  arch="x64" ;;
        arm64|aarch64) arch="arm64" ;;
        *)             fail "Unsupported architecture: $(uname -m). Diana supports x64 and arm64." ;;
    esac

    echo "${os}-${arch}"
}

PLATFORM=$(detect_platform)
info "Detected platform: $PLATFORM"

# Determine download URL
if [ "$VERSION" = "latest" ]; then
    DOWNLOAD_URL="https://github.com/$REPO/releases/latest/download/diana-${PLATFORM}.zip"
else
    DOWNLOAD_URL="https://github.com/$REPO/releases/download/$VERSION/diana-${PLATFORM}.zip"
fi

info "Downloading diana-${PLATFORM}.zip..."

# Create temp directory
TMP_DIR=$(mktemp -d)
trap 'rm -rf "$TMP_DIR"' EXIT

# Download
if command -v curl &>/dev/null; then
    curl -fsSL "$DOWNLOAD_URL" -o "$TMP_DIR/diana.zip" || fail "Download failed. Check that the release exists at:\n  $DOWNLOAD_URL"
elif command -v wget &>/dev/null; then
    wget -q "$DOWNLOAD_URL" -O "$TMP_DIR/diana.zip" || fail "Download failed. Check that the release exists at:\n  $DOWNLOAD_URL"
else
    fail "Neither curl nor wget found. Please install one of them."
fi

ok "Downloaded"

# Extract
info "Extracting..."
if command -v unzip &>/dev/null; then
    unzip -qo "$TMP_DIR/diana.zip" -d "$TMP_DIR/diana" || fail "Extraction failed"
else
    fail "unzip not found. Please install it (e.g., brew install unzip or apt install unzip)."
fi

ok "Extracted"

# Install
info "Installing to $INSTALL_DIR..."
mkdir -p "$INSTALL_DIR"

# Copy all files
cp -r "$TMP_DIR/diana/"* "$INSTALL_DIR/"

# Make the binary executable
chmod +x "$INSTALL_DIR/NETBrain.CLI"

# Create symlink
ln -sf "$INSTALL_DIR/NETBrain.CLI" "$INSTALL_DIR/diana"

ok "Installed"

# Add to PATH if needed
add_to_path() {
    local shell_rc=""
    local export_line="export PATH=\"\$HOME/.diana/bin:\$PATH\""

    if [ -n "${ZSH_VERSION:-}" ] || [ -f "$HOME/.zshrc" ]; then
        shell_rc="$HOME/.zshrc"
    elif [ -n "${BASH_VERSION:-}" ] || [ -f "$HOME/.bashrc" ]; then
        shell_rc="$HOME/.bashrc"
    elif [ -f "$HOME/.profile" ]; then
        shell_rc="$HOME/.profile"
    fi

    if [ -n "$shell_rc" ]; then
        if ! grep -q '.diana/bin' "$shell_rc" 2>/dev/null; then
            echo "" >> "$shell_rc"
            echo "# Diana CLI" >> "$shell_rc"
            echo "$export_line" >> "$shell_rc"
            info "Added to PATH in $shell_rc"
            info "Run: source $shell_rc  (or open a new terminal)"
        else
            info "PATH already configured in $shell_rc"
        fi
    else
        warn "Could not detect shell config file."
        warn "Add this to your shell profile manually:"
        echo "  $export_line"
    fi
}

# Check if already in PATH
if ! echo "$PATH" | grep -q '.diana/bin'; then
    add_to_path
else
    info "Already in PATH"
fi

echo ""
echo -e "${GREEN}Diana CLI installed successfully!${NC}"
echo ""
echo "  Run:  diana --help"
echo ""
