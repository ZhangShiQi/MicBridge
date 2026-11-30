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
import json, shlex, sys

phones = [d for d in json.load(sys.stdin)
          if d.get("available") and not d.get("simulator")
          and d.get("modelCode", "").startswith("iPhone")]
phones = list({d["identifier"].casefold(): d for d in phones}.values())
requested = sys.argv[1].strip().strip("“”").strip().casefold()
matches = [d for d in phones if not requested or requested in
           (d["identifier"].casefold(), d["name"].casefold(),
            (d["name"] + " " + d["identifier"]).casefold())]
if len(matches) != 1:
    if not phones:
        sys.exit("没有找到可用的 iPhone。请连接并解锁手机，确认它已信任这台 Mac。")
    if requested and not matches:
        print("没有匹配到输入的设备名或 UDID。", file=sys.stderr)
    else:
        print("有多台匹配的 iPhone。", file=sys.stderr)
    for d in phones:
        print(d["name"] + "，请执行：", file=sys.stderr)
        print("  bash install-iphone.sh " + shlex.quote(d["identifier"]), file=sys.stderr)
    sys.exit(1)
print(matches[0]["identifier"])
' "${1:-}")

build_dir="$HOME/Library/Developer/Xcode/DerivedData/MicBridgePhone-CLI-$device"
signing=()
if [[ -n "${MICBRIDGE_SIGNING_PROJECT:-}" ]]; then
    settings=$(xcrun xcodebuild -project "$MICBRIDGE_SIGNING_PROJECT" -target MicBridgePhone \
        -configuration Debug -sdk iphoneos -showBuildSettings)
    team=$(awk '$1 == "DEVELOPMENT_TEAM" {print $3; exit}' <<< "$settings")
    bundle=$(awk '$1 == "PRODUCT_BUNDLE_IDENTIFIER" {print $3; exit}' <<< "$settings")
    if [[ -z "$team" || -z "$bundle" ]]; then
        echo "旧工程中未找到完整的 Team 或 Bundle Identifier，请检查 MICBRIDGE_SIGNING_PROJECT。" >&2
        exit 1
    fi
    signing=("DEVELOPMENT_TEAM=$team" "PRODUCT_BUNDLE_IDENTIFIER=$bundle")
fi
echo "正在编译工程：$PWD/MicBridgePhone.xcodeproj"
xcrun xcodebuild -project MicBridgePhone.xcodeproj -scheme MicBridgePhone \
    -configuration Debug -destination "platform=iOS,id=$device" \
    -derivedDataPath "$build_dir" -allowProvisioningUpdates ${signing[@]+"${signing[@]}"} build

app="$build_dir/Build/Products/Debug-iphoneos/MicBridgePhone.app"
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app/Info.plist")
version=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$app/Info.plist")
build=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$app/Info.plist")
xcrun devicectl device install app --device "$device" "$app"
echo "已安装 MicBridge $version ($build) · $bundle_id，正在启动。"
xcrun devicectl device process launch --device "$device" "$bundle_id"
