#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
env_file="${REWIND_DEPLOY_ENV:-deploy/.env}"
if [[ ! -f "$env_file" ]]; then
    printf '请先复制 deploy/.env.example 到 %s 并填写部署配置。\n' "$env_file" >&2
    exit 1
fi

compose=(docker compose --env-file "$env_file" -f docker-compose.yml)
"${compose[@]}" config --quiet
case "${1:-up}" in
    up)
        "${compose[@]}" pull backend
        if ! "${compose[@]}" up -d --no-build --pull never --wait --wait-timeout 90; then
            "${compose[@]}" ps
            "${compose[@]}" logs --tail 60 backend
            exit 1
        fi
        "${compose[@]}" ps
        ;;
    status) "${compose[@]}" ps ;;
    logs) "${compose[@]}" logs --tail 100 -f backend ;;
    *) printf '用法：%s [up|status|logs]\n' "$0" >&2; exit 2 ;;
esac
