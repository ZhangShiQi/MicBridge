#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")"
if (( $# > 1 )); then
    echo "用法: bash install-iphone.sh [iPhone 名称或 UDID]" >&2
    exit 2
fi

# Use the full Xcode even if xcode-select points at CommandLineTools.
if [[ -z "${DEVELOPER_DIR:-}" ]] && ! xcrun --find devicectl >/dev/null 2>&1; then
    export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
fi
if ! xcrun --find devicectl >/dev/null 2>&1; then
    echo "找不到 devicectl。请将 DEVELOPER_DIR 设为 Xcode 16.2 的 Contents/Developer 路径。" >&2
    exit 1
fi

devices=$(xcrun xcdevice list --timeout 8)
device=$(printf '%s' "$devices" | xcrun python3 -c '
import json, sys

phones = [d for d in json.load(sys.stdin)
          if d.get("available") and not d.get("simulator")
          and d.get("modelCode", "").startswith("iPhone")]
requested = sys.argv[1]
matches = [d for d in phones if not requested or requested in (d["identifier"], d["name"])]
if len(matches) != 1:
    if not phones:
        sys.exit("没有找到可用的 iPhone。请连接并解锁手机，确认它已信任这台 Mac。")
    print("请使用下列设备的 UDID 重新运行脚本：", file=sys.stderr)
    for d in phones:
        print(d["name"], d["identifier"], file=sys.stderr)
    sys.exit(1)
print(matches[0]["identifier"])
' "${1:-}")

build_dir="$HOME/Library/Developer/Xcode/DerivedData/MicBridgePhone-CLI-$device"
xcrun xcodebuild -project MicBridgePhone.xcodeproj -scheme MicBridgePhone \
    -configuration Debug -destination "platform=iOS,id=$device" \
    -derivedDataPath "$build_dir" -allowProvisioningUpdates build

app="$build_dir/Build/Products/Debug-iphoneos/MicBridgePhone.app"
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app/Info.plist")
xcrun devicectl device install app --device "$device" "$app"
echo "MicBridge 已安装，正在启动。"
xcrun devicectl device process launch --device "$device" "$bundle_id"
