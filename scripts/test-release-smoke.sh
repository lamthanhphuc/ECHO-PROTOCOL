#!/usr/bin/env bash
# Test the operator gate without a network call.
set -euo pipefail
cd "$(dirname "$0")/.."
export API_URL=https://api.invalid WEB_URL=https://web.invalid
export PYTHONOPTIMIZE=1

curl() {
    local headers="" output="" url="${!#}" code=200
    while (($#)); do
        if [[ "$1" == --dump-header ]]; then headers=$2; fi
        if [[ "$1" == --output ]]; then output=$2; fi
        shift
    done
    echo "HTTP/2 200" > "$headers"
    if [[ "$case_name" == cors && "$url" == */health/live ]]; then
        echo "access-control-allow-origin: http://localhost" >> "$headers"
    fi
    local db=Healthy schema=Healthy
    if [[ "$case_name" == database ]]; then db=Unhealthy; fi
    if [[ "$case_name" == schema ]]; then schema=Unhealthy; fi
    case "$url" in
        https://api.invalid/health/live)
            echo '{"status":"Healthy","service":"EchoProtocol.Api"}' > "$output" ;;
        https://api.invalid/health|https://api.invalid/health/ready)
            printf '{"status":"Healthy","service":"EchoProtocol.Api","checks":{"postgresql":"Healthy","mongodb":"%s","schema":"%s"}}' "$db" "$schema" > "$output"
            if [[ "$url" == */ready && "$case_name" == unavailable ]]; then code=503; fi ;;
        https://web.invalid/api/health)
            echo '{"status":"ok","service":"EchoProtocol.Web"}' > "$output"
            if [[ "$case_name" == wrong_service ]]; then echo '{}' > "$output"; fi ;;
        https://web.invalid/login)
            if [[ "$case_name" == redirect ]]; then code=302; fi ;;
        *) return 2 ;;
    esac
    echo "$code"
}

# Invoke in a separate shell so a conditional in this harness cannot disable errexit in the probe.
export -f curl
export case_name=healthy
bash deploy/aws-lightsail/smoke-live.sh
for case_name in database schema unavailable wrong_service redirect cors; do
    if bash deploy/aws-lightsail/smoke-live.sh >/dev/null 2>&1; then
        echo "Failed to reject $case_name" >&2
        exit 1
    fi
    echo "Rejected $case_name"
done
if API_URL=http://api.invalid bash deploy/aws-lightsail/smoke-live.sh >/dev/null 2>&1; then
    exit 1
fi
echo "Rejected non-HTTPS origin"
