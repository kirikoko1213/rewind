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

export FC_SYNC_ADDR="${FC_SYNC_ADDR:-127.0.0.1:18766}"
export FC_SYNC_DB="${FC_SYNC_DB:-$PWD/data/usb-play.sqlite}"
export FC_ROM_DIR="${FC_ROM_DIR:-$PWD/data/roms}"
export FC_LOCAL_DEV=1

prepare_debug=false
case "${1:-}" in
    --prepare-debug) prepare_debug=true ;;
    "") ;;
    *) printf '用法：%s [--prepare-debug]\n' "$0" >&2; exit 2 ;;
esac

if [[ -z "${FC_SYNC_ACCOUNTS:-}" ]]; then
    token_file=data/usb-test.token
    if [[ ! -f "$token_file" ]]; then
        (set -o noclobber; openssl rand -hex 32 > "$token_file")
    fi
    token="$(<"$token_file")"
    if [[ ! "$token" =~ ^[A-Za-z0-9_-]{32,128}$ ]]; then
        printf '无效的访问令牌文件：%s\n' "$token_file" >&2
        exit 1
    fi

    # A previous USB test server may already be serving this account.
    if [[ "$prepare_debug" == false && -z "${FC_CATALOG_MYSQL_DSN:-}" && "$FC_SYNC_ADDR" =~ ^127\.0\.0\.1:[0-9]+$ ]] && command -v curl >/dev/null &&
        printf 'Authorization: Bearer %s\n' "$token" |
            curl --noproxy '*' --silent --fail --max-time 2 --header @- \
                "http://$FC_SYNC_ADDR/v1/account" > /dev/null; then
        printf 'FC 后端已在 http://%s 运行。\n' "$FC_SYNC_ADDR"
        exit 0
    fi

    printf -v FC_SYNC_ACCOUNTS '{"phone-test":"%s"}' "$token"
    export FC_SYNC_ACCOUNTS
fi

if [[ "$prepare_debug" == true ]]; then
    env_file="$(mktemp data/vscode-debug.env.XXXXXX)"
    for name in FC_LOCAL_DEV FC_SYNC_ADDR FC_SYNC_DB FC_ROM_DIR FC_SYNC_ACCOUNTS \
        FC_CATALOG_MYSQL_DSN FC_ADMIN_TOKEN FC_OSS_BUCKET FC_OSS_REGION \
        OSS_ACCESS_KEY_ID OSS_ACCESS_KEY_SECRET OSS_SESSION_TOKEN \
        FC_OSS_ENDPOINT FC_OSS_USE_CNAME FC_OSS_DOWNLOAD_ENDPOINT FC_OSS_DOWNLOAD_USE_CNAME; do
        if [[ ${!name+x} ]]; then
            value="${!name}"
            printf "%s='%s'\n" "$name" "${value//$'\n'/ }"
        fi
    done > "$env_file"
    mv -- "$env_file" data/vscode-debug.env
    exit 0
fi

printf '游戏目录 %s\n数据库 %s\n' "$FC_ROM_DIR" "$FC_SYNC_DB"
go build -o data/fc-sync-local .
exec ./data/fc-sync-local
