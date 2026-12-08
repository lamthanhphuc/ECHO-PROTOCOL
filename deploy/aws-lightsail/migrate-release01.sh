#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 2 || ! "$1" =~ ^sha256:[0-9a-f]{64}$ ]]; then
    echo "Usage: migrate-release01.sh <verified-backend-image-id> <reviewed Docker Compose options>" >&2
    exit 2
fi

expected_image_id=$1
shift
compose=(docker compose "$@")
backend_image=$("${compose[@]}" config --format json |
    python3 -c 'import json,sys; print(json.load(sys.stdin)["services"]["backend"]["image"])')
actual_image_id=$(docker image inspect "$backend_image" --format '{{.Id}}')
if [[ "$actual_image_id" != "$expected_image_id" ]]; then
    echo "Backend image differs from the verified Release 01 artifact." >&2
    exit 1
fi

exec "${compose[@]}" run --rm --no-deps --pull never backend migrate-release
