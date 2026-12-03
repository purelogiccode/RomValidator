#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 6 ]; then
    echo "usage: $0 <rid> <arch> <version> <publish-dir> <output-dir> <repo-root>" >&2
    exit 2
fi

rid="$1"
arch="$2"
version="$3"
publish_dir="$4"
output_dir="$5"
repo_root="$6"

appdir="$output_dir/ROM Validator.AppDir"
rm -rf "$appdir"

mkdir -p \
    "$appdir/usr/bin" \
    "$appdir/usr/share/applications" \
    "$appdir/usr/share/icons/hicolor/256x256/apps" \
    "$appdir/usr/share/doc/romvalidator"

install -m 0755 "$publish_dir/RomValidator" "$appdir/usr/bin/RomValidator"
install -m 0644 "$repo_root/RomValidator/icon/icon.png" "$appdir/romvalidator.png"
install -m 0644 "$repo_root/RomValidator/icon/icon.png" \
    "$appdir/usr/share/icons/hicolor/256x256/apps/romvalidator.png"

cat > "$appdir/romvalidator.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=ROM Validator
Exec=RomValidator
Icon=romvalidator
Comment=Validate ROM files against DAT files
Categories=Utility;FileTools;
Terminal=false
EOF

install -m 0644 "$appdir/romvalidator.desktop" \
    "$appdir/usr/share/applications/romvalidator.desktop"
install -m 0644 "$repo_root/LICENSE.txt" "$repo_root/ReadMe.md" "$repo_root/WhatsNew.md" \
    "$appdir/usr/share/doc/romvalidator/"

ln -s usr/bin/RomValidator "$appdir/AppRun"

tool="$output_dir/appimagetool-$arch.AppImage"
curl -fL --retry 3 --retry-delay 2 \
    -o "$tool" \
    "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$arch.AppImage"
chmod +x "$tool"

artifact="$output_dir/release_${version}_${rid}.AppImage"
ARCH="$arch" VERSION="$version" APPIMAGE_EXTRACT_AND_RUN=1 \
    "$tool" --no-appstream "$appdir" "$artifact"
chmod +x "$artifact"
rm -f "$tool"
rm -rf "$appdir"
