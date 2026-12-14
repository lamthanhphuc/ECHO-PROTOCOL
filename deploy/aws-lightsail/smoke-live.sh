#!/usr/bin/env bash
set -euo pipefail
api=${API_URL:?Set API_URL to the verified API HTTPS origin}
web=${WEB_URL:?Set WEB_URL to the matching Web HTTPS origin}
for origin in "$api" "$web"; do
    [[ "$origin" =~ ^https://[A-Za-z0-9.-]+(:[0-9]{1,5})?$ ]] || {
        echo "Expected an HTTPS origin without credentials, path or query" >&2
        exit 2
    }
done
health=$(mktemp)
trap 'rm -f "$health" "$health.headers"' EXIT
probe() {
    local status
    status=$(curl -fsS --connect-timeout 5 --max-time 15 --retry 3 --retry-delay 2 \
        --header "Origin: http://localhost" --dump-header "$health.headers" --output "$health" --write-out '%{http_code}' "$1")
    if [[ "$status" != 200 ]]; then
        echo "$2 returned HTTP $status" >&2
        exit 1
    fi
    if [[ ! -s "$health.headers" ]] || grep -qi '^Access-Control-Allow-Origin:' "$health.headers"; then
        echo "$2 missing headers or unexpected cross-origin access" >&2
        exit 1
    fi
    if [[ "$2" != login ]]; then
        python3 - "$health" "$2" <<'PY'
import json, sys
with open(sys.argv[1], encoding="utf-8") as stream:
    data = json.load(stream)
probe = sys.argv[2]
if probe == "web":
    if data.get("service") != "EchoProtocol.Web" or data.get("status") != "ok":
        sys.exit("Unexpected Web health response")
else:
    if data.get("service") != "EchoProtocol.Api" or data.get("status") != "Healthy":
        sys.exit("Unexpected API health response")
    expected = {"liveness": (), "dependencies": ("postgresql", "mongodb"),
                "readiness": ("postgresql", "mongodb", "schema")}
    for name in expected[probe]:
        if data.get("checks", {}).get(name) != "Healthy":
            sys.exit(f"{name} missing or unhealthy")
PY
    fi
    echo "$2 OK"
}
probe "$api/health/live" liveness
probe "$api/health" dependencies
probe "$api/health/ready" readiness
probe "$web/api/health" web
probe "$web/login" login
