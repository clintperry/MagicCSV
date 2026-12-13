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
trap 'rm -rf "$workdir"' EXIT

rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$publish_dir/MagicCSV" "$app/Contents/MacOS/MagicCSV"
chmod 755 "$app/Contents/MacOS/MagicCSV"

icon="$PWD/src/MagicCSV.App/Assets/AppIcon.icon"
actool --compile "$app/Contents/Resources" \
  --platform macosx \
  --minimum-deployment-target 10.15 \
  --app-icon AppIcon \
  --output-partial-info-plist "$workdir/PartialInfo.plist" \
  --errors --warnings --notices \
  "$icon"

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
  <key>CFBundleIconName</key>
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
  <key>NSHumanReadableCopyright</key>
  <string>Copyright (c) 2026 clintperry</string>
  <!-- Lets Finder offer MagicCSV under Open With and open files dropped on its Dock icon. -->
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key>
      <string>CSV Document</string>
      <key>CFBundleTypeRole</key>
      <string>Editor</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>csv</string>
      </array>
      <key>LSItemContentTypes</key>
      <array>
        <string>public.comma-separated-values-text</string>
      </array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key>
      <string>Tab-Separated Values Document</string>
      <key>CFBundleTypeRole</key>
      <string>Editor</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>tsv</string>
        <string>tab</string>
      </array>
      <key>LSItemContentTypes</key>
      <array>
        <string>public.tab-separated-values-text</string>
      </array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key>
      <string>Plain Text Document</string>
      <key>CFBundleTypeRole</key>
      <string>Editor</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>LSItemContentTypes</key>
      <array>
        <string>public.plain-text</string>
      </array>
    </dict>
  </array>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
PLIST

plutil -lint "$app/Contents/Info.plist"
ditto -c -k --sequesterRsrc --keepParent "$app" "$output_dir/MagicCSV-macos-arm64.zip"
hdiutil create -volname MagicCSV -srcfolder "$app" -ov -format UDZO "$output_dir/MagicCSV-macos-arm64.dmg" >/dev/null
