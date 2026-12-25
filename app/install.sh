#!/bin/bash
# Build (in the repository) and install the preset editor for this user:
#   ~/.local/bin/wi-preset-editor, its icon, and an app-menu entry. Nothing system-wide.
# Builds on this system, or in a distrobox named "wi-build" if there is one (for immutable systems).
# Runtime needs only WebKitGTK 4.1 (libwebkit2gtk-4.1), which the host has.
set -euo pipefail
cd "$(dirname "$0")"
APP="$PWD"
BIN=target/release/wi-preset-editor ICON=icons/icon.png
if [ -f wi-preset-editor ]; then      # the downloaded package: already built
  BIN=wi-preset-editor ICON=icon.png
elif [ "${1:-}" != "--no-build" ]; then
  if command -v distrobox >/dev/null && distrobox list 2>/dev/null | grep -qw wi-build; then
    distrobox enter wi-build -- sh -c "cd '$APP' && cargo build --release"
  else
    cargo build --release
  fi
fi
install -Dm755 "$BIN" ~/.local/bin/wi-preset-editor
install -Dm644 "$ICON" ~/.local/share/icons/hicolor/256x256/apps/wi-preset-editor.png
mkdir -p ~/.local/share/applications
cat > ~/.local/share/applications/wi-preset-editor.desktop <<EOF
[Desktop Entry]
Type=Application
Name=WI Preset Editor
Comment=Wicked Island character preset editor
Exec=$HOME/.local/bin/wi-preset-editor
Icon=wi-preset-editor
Categories=Game;Utility;
Terminal=false
EOF
update-desktop-database ~/.local/share/applications 2>/dev/null || true
echo "installed: ~/.local/bin/wi-preset-editor (app menu: WI Preset Editor)"
