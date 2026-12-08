#!/bin/sh
set -eu

repo_dir=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
dotnet_bin=${DOTNET:-$(command -v dotnet || true)}
if [ -z "$dotnet_bin" ] && [ -x /usr/local/share/dotnet/dotnet ]; then
    dotnet_bin=/usr/local/share/dotnet/dotnet
fi
if [ -z "$dotnet_bin" ]; then
    echo "Install the .NET 10 SDK, or set DOTNET to its executable path." >&2
    exit 1
fi
case "${1:-$(uname -m)}" in
    arm64|osx-arm64) runtime=osx-arm64 ;;
    x86_64|osx-x64) runtime=osx-x64 ;;
    *) echo "Usage: $0 [arm64|x86_64]" >&2; exit 1 ;;
esac
app_dir="$repo_dir/artifacts/BBSFWTool-$runtime.app"
mkdir -p "$app_dir/Contents/MacOS"
"$dotnet_bin" publish "$repo_dir/src/tool-portable/Desktop/BBSFW.Desktop.csproj" \
    -c Release -r "$runtime" --self-contained true \
    -p:PublishSingleFile=false -p:PublishTrimmed=false \
    -o "$app_dir/Contents/MacOS"
cat > "$app_dir/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>BBS-FW Configuration</string>
  <key>CFBundleDisplayName</key><string>BBS-FW Configuration</string>
  <key>CFBundleIdentifier</key><string>org.bbs-fw.configuration</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>CFBundleShortVersionString</key><string>1.5.99</string>
  <key>CFBundleExecutable</key><string>BBSFWTool</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
</dict></plist>
PLIST
/usr/bin/codesign --force --deep --sign - "$app_dir"
echo "Built: $app_dir"
