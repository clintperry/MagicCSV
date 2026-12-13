#!/bin/bash
# Installs the newest MagicCSV build from the "mac-latest" GitHub pre-release into /Applications.
# Run by the LaunchAgent that tools/install-macos-auto-update.sh sets up; safe to run by hand.
set -euo pipefail

repo="clintperry/MagicCSV"
base="https://github.com/$repo/releases/download/mac-latest"
app="/Applications/MagicCSV.app"
state_dir="$HOME/Library/Application Support/MagicCSV/updater"
installed_file="$state_dir/installed-commit.txt"
mkdir -p "$state_dir"

log() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*"; }

latest=$(curl -fsSL "$base/commit.txt" | tr -d '[:space:]') || { log "No mac-latest build is available yet."; exit 0; }
[[ -n "$latest" ]] || { log "mac-latest has no commit.txt."; exit 0; }
installed=$(cat "$installed_file" 2>/dev/null || true)

if [[ "$latest" == "$installed" && -d "$app" ]]; then
  exit 0
fi

# Never replace the app while it is open: unsaved edits would be lost. Try again on the next run.
if pgrep -x MagicCSV >/dev/null 2>&1; then
  log "Update ${latest:0:7} is ready; waiting until MagicCSV is closed."
  exit 0
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
log "Downloading MagicCSV ${latest:0:7}..."
curl -fsSL "$base/MagicCSV-macos-arm64.zip" -o "$work/MagicCSV.zip"
ditto -x -k "$work/MagicCSV.zip" "$work"
[[ -d "$work/MagicCSV.app" ]] || { log "The download did not contain MagicCSV.app."; exit 1; }

# The build is unsigned: give it an ad-hoc signature and make sure Gatekeeper's quarantine flag isn't set.
codesign --force --deep --sign - "$work/MagicCSV.app" >/dev/null 2>&1 || true
xattr -dr com.apple.quarantine "$work/MagicCSV.app" 2>/dev/null || true

rm -rf "$app"
ditto "$work/MagicCSV.app" "$app"
# Re-register the app so Finder's "Open With" picks up its file types.
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$app" >/dev/null 2>&1 || true

printf '%s\n' "$latest" > "$installed_file"
version=$(curl -fsSL "$base/version.txt" 2>/dev/null | tr -d '[:space:]' || true)
log "Installed MagicCSV ${version:-} (${latest:0:7})."
osascript -e "display notification \"Version ${version:-${latest:0:7}} is installed.\" with title \"MagicCSV updated\"" >/dev/null 2>&1 || true
