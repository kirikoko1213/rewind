#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
umask 077
mkdir -p data/roms

if [[ -f .env ]]; then
    set -a
    source ./.env
    set +a
fi

export REWIND_SYNC_ADDR="${REWIND_SYNC_ADDR:-127.0.0.1:18766}"
export REWIND_SYNC_DB="${REWIND_SYNC_DB:-$PWD/data/usb-play.sqlite}"
export REWIND_ROM_DIR="${REWIND_ROM_DIR:-$PWD/data/roms}"

prepare_debug=false
case "${1:-}" in
    --prepare-debug) prepare_debug=true ;;
    "") ;;
    *) printf '用法：%s [--prepare-debug]\n' "$0" >&2; exit 2 ;;
esac

if [[ "$prepare_debug" == true ]]; then
    env_file="$(mktemp data/vscode-debug.env.XXXXXX)"
    for name in REWIND_SYNC_ADDR REWIND_SYNC_DB REWIND_ROM_DIR \
        REWIND_CATALOG_MYSQL_DSN REWIND_ADMIN_TOKEN REWIND_OSS_BUCKET REWIND_OSS_REGION \
        OSS_ACCESS_KEY_ID OSS_ACCESS_KEY_SECRET OSS_SESSION_TOKEN \
        REWIND_OSS_ENDPOINT REWIND_OSS_USE_CNAME REWIND_OSS_DOWNLOAD_ENDPOINT REWIND_OSS_DOWNLOAD_USE_CNAME; do
        if [[ ${!name+x} ]]; then
            value="${!name}"
            printf "%s='%s'\n" "$name" "${value//$'\n'/ }"
        fi
    done > "$env_file"
    mv -- "$env_file" data/vscode-debug.env
    exit 0
fi

printf '游戏目录 %s\n数据库 %s\n' "$REWIND_ROM_DIR" "$REWIND_SYNC_DB"
go build -o data/rewind-server-local .
exec ./data/rewind-server-local
