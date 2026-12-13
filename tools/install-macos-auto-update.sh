#!/bin/bash
# Sets up automatic MagicCSV updates on this Mac: every 10 minutes (and at login) a LaunchAgent
# installs the newest build of main from the "mac-latest" GitHub pre-release.
# Run it once:   bash tools/install-macos-auto-update.sh
# Remove it:     bash tools/install-macos-auto-update.sh --uninstall
set -euo pipefail

label="com.clintperry.magiccsv.updater"
support="$HOME/Library/Application Support/MagicCSV/updater"
script="$support/macos-auto-update.sh"
plist="$HOME/Library/LaunchAgents/$label.plist"
log="$HOME/Library/Logs/MagicCSV-updater.log"
domain="gui/$(id -u)"

launchctl bootout "$domain/$label" >/dev/null 2>&1 || true

if [[ "${1:-}" == "--uninstall" ]]; then
  rm -f "$plist" "$script"
  echo "MagicCSV automatic updates are turned off."
  exit 0
fi

source_dir=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$support" "$HOME/Library/LaunchAgents" "$HOME/Library/Logs"
if [[ -f "$source_dir/macos-auto-update.sh" ]]; then
  cp "$source_dir/macos-auto-update.sh" "$script"
else
  curl -fsSL "https://raw.githubusercontent.com/clintperry/MagicCSV/main/tools/macos-auto-update.sh" -o "$script"
fi
chmod 755 "$script"

cat > "$plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>$label</string>
  <key>ProgramArguments</key>
  <array>
    <string>/bin/bash</string>
    <string>$script</string>
  </array>
  <key>RunAtLoad</key>
  <true/>
  <key>StartInterval</key>
  <integer>600</integer>
  <key>StandardOutPath</key>
  <string>$log</string>
  <key>StandardErrorPath</key>
  <string>$log</string>
</dict>
</plist>
PLIST

plutil -lint "$plist" >/dev/null
launchctl bootstrap "$domain" "$plist"
echo "MagicCSV automatic updates are on. Log: $log"
