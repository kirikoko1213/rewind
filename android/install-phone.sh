#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

adb_bin=""
for sdk_dir in "${ANDROID_HOME:-}" "${ANDROID_SDK_ROOT:-}" "$HOME/Library/Android/sdk" "$HOME/Android/Sdk"; do
    if [[ -n "$sdk_dir" && -x "$sdk_dir/platform-tools/adb" ]]; then
        adb_bin="$sdk_dir/platform-tools/adb"
        export ANDROID_HOME="$sdk_dir"
        break
    fi
done
if [[ -z "$adb_bin" ]]; then
    adb_bin=$(command -v adb) || {
        printf '找不到 ADB，请安装 Android SDK Platform-Tools 或设置 ANDROID_HOME。\n' >&2
        exit 1
    }
fi

device=(-d)
if [[ -n "${ANDROID_SERIAL:-}" ]]; then
    device=(-s "$ANDROID_SERIAL")
fi

if ! serial=$("$adb_bin" "${device[@]}" get-serialno) || [[ -z "$serial" || "$serial" == unknown ]] ||
    [[ $("$adb_bin" -s "$serial" get-state) != device ]]; then
    printf '请通过 USB 连接手机，打开 USB 调试并在手机上授权。多台设备时可设置 ANDROID_SERIAL。\n' >&2
    exit 1
fi

./build-release.sh "$@"

"$adb_bin" -s "$serial" install -r "$PWD/app/build/outputs/apk/release/app-release.apk"
printf 'Rewind 正式版已安装到 %s。\n' "$serial"
