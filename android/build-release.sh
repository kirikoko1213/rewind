#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
if [[ -f release.env ]]; then
    set -a
    source ./release.env
    set +a
fi

: "${REWIND_ANDROID_KEYSTORE:?请在 android/release.env 配置正式版签名文件}"
: "${REWIND_ANDROID_KEYSTORE_PASSWORD:?请配置签名文件密码}"
: "${REWIND_ANDROID_KEY_ALIAS:?请配置签名密钥别名}"
: "${REWIND_ANDROID_KEY_PASSWORD:?请配置签名密钥密码}"
: "${REWIND_CLOUD_BASE_URL:?请在 android/release.env 配置游戏后端地址}"

./gradlew :app:assembleRelease "$@"
printf '正式版 APK 位于 %s/outputs/apk/release/app-release.apk\n' "${REWIND_ANDROID_BUILD_DIRECTORY:-android/app/build}"
