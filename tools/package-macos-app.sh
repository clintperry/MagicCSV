#!/bin/bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
  echo "Usage: $0 <publish-directory> <output-directory> <version>" >&2
  exit 2
fi

publish_dir=$1
output_dir=$2
version=$3

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[A-Za-z0-9.-]+)?$ ]]; then
  echo "Version must start with three numeric components (for example 1.2.3)." >&2
  exit 2
fi

if [[ ! -x "$publish_dir/MagicCSV" ]]; then
  echo "Expected executable not found: $publish_dir/MagicCSV" >&2
  exit 1
fi

mkdir -p "$output_dir"
app="$output_dir/MagicCSV.app"
workdir=$(mktemp -d)
iconset="$workdir/AppIcon.iconset"
mkdir -p "$iconset"
trap 'rm -rf "$workdir"' EXIT

rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$publish_dir/MagicCSV" "$app/Contents/MacOS/MagicCSV"
chmod 755 "$app/Contents/MacOS/MagicCSV"

icon="$PWD/src/MagicCSV.App/Assets/magiccsv-macos-256.png"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$icon" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  double_size=$((size * 2))
  sips -z "$double_size" "$double_size" "$icon" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/AppIcon.icns"

short_version=${version%%-*}
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleExecutable</key>
  <string>MagicCSV</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>com.clintperry.magiccsv</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>MagicCSV</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>$short_version</string>
  <key>CFBundleVersion</key>
  <string>$short_version</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.productivity</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
PLIST

plutil -lint "$app/Contents/Info.plist"
ditto -c -k --sequesterRsrc --keepParent "$app" "$output_dir/MagicCSV-macos-arm64.zip"
hdiutil create -volname MagicCSV -srcfolder "$app" -ov -format UDZO "$output_dir/MagicCSV-macos-arm64.dmg" >/dev/null
