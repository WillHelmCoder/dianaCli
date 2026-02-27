#!/bin/bash

# NETBrain Build Script
# Usage: ./build.sh [command]
# Commands: restore, build, test, pack, clean, all

set -e

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

# Colors
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m' # No Color

print_header() {
    echo ""
    echo -e "${BLUE}╔══════════════════════════════════════════════════════════╗${NC}"
    echo -e "${BLUE}║                    NETBrain Build                        ║${NC}"
    echo -e "${BLUE}╚══════════════════════════════════════════════════════════╝${NC}"
    echo ""
}

print_success() {
    echo -e "${GREEN}✓ $1${NC}"
}

print_error() {
    echo -e "${RED}✗ $1${NC}"
}

print_info() {
    echo -e "${YELLOW}→ $1${NC}"
}

restore() {
    print_info "Restoring NuGet packages..."
    dotnet restore
    print_success "Packages restored"
}

build() {
    print_info "Building solution..."
    dotnet build --configuration Release --no-restore
    print_success "Build completed"
}

test() {
    print_info "Running tests..."
    dotnet test --configuration Release --no-build --verbosity normal
    print_success "Tests completed"
}

pack() {
    print_info "Packing CLI tool..."
    dotnet pack src/NETBrain.CLI/NETBrain.CLI.csproj --configuration Release --output ./nupkg
    print_success "Package created in ./nupkg"
}

clean() {
    print_info "Cleaning build artifacts..."
    dotnet clean
    rm -rf src/*/bin src/*/obj
    rm -rf nupkg
    print_success "Clean completed"
}

install_tool() {
    print_info "Installing NETBrain CLI as global tool..."
    dotnet tool install --global --add-source ./nupkg NETBrain.CLI
    print_success "Tool installed. Use 'netbrain --help' to get started"
}

build_dashboard() {
    print_info "Building dashboard..."
    cd dashboard
    npm install
    npm run build
    cd ..
    print_success "Dashboard built"
}

run_server() {
    print_info "Starting NETBrain server..."
    dotnet run --project src/NETBrain.Server --urls http://localhost:5000
}

run_dashboard() {
    print_info "Starting dashboard..."
    cd dashboard
    npm run dev
}

# Main
print_header

case "${1:-all}" in
    restore)
        restore
        ;;
    build)
        restore
        build
        ;;
    test)
        restore
        build
        test
        ;;
    pack)
        restore
        build
        pack
        ;;
    clean)
        clean
        ;;
    install)
        pack
        install_tool
        ;;
    dashboard)
        build_dashboard
        ;;
    server)
        run_server
        ;;
    dev)
        print_info "Starting development mode..."
        print_info "Server will start on http://localhost:5000"
        print_info "Dashboard will start on http://localhost:5173"
        # Run both in parallel
        trap 'kill %1 %2' EXIT
        dotnet run --project src/NETBrain.Server --urls http://localhost:5000 &
        cd dashboard && npm run dev &
        wait
        ;;
    all)
        clean
        restore
        build
        test
        pack
        build_dashboard
        print_success "Full build completed!"
        echo ""
        echo "Next steps:"
        echo "  1. Install the tool: ./build.sh install"
        echo "  2. Start the server: ./build.sh server"
        echo "  3. Or start both: ./build.sh dev"
        ;;
    *)
        echo "Usage: ./build.sh [command]"
        echo ""
        echo "Commands:"
        echo "  restore   - Restore NuGet packages"
        echo "  build     - Build the solution"
        echo "  test      - Run tests"
        echo "  pack      - Create NuGet package"
        echo "  clean     - Clean build artifacts"
        echo "  install   - Install CLI as global tool"
        echo "  dashboard - Build the web dashboard"
        echo "  server    - Run the server"
        echo "  dev       - Run server and dashboard in parallel"
        echo "  all       - Full build (default)"
        ;;
esac
