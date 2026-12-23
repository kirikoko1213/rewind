#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
if [[ ${1:-} != --help && ${1:-} != -h ]]; then
    set -a
    if [[ -f ../oss.env ]]; then source ../oss.env; fi
    source ./release.env
    set +a
fi

cd ../backend
exec go run ./cmd/publish-android "$@"
