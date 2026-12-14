#!/usr/bin/env bash
# Read-only check for the defense environment. No container recreation or writes.
set -euo pipefail
docker_read() { sudo -n docker "$@"; }
api=echo-protocol-backend-1
web=echo-protocol-web-1
if [[ ${1:-} == --health ]]; then
  df -h /
  df -i /
  free -m
  docker_read stats --no-stream --format '{{.Name}} CPU={{.CPUPerc}} memory={{.MemUsage}}'
  docker_read inspect --format '{{.Name}} log={{.HostConfig.LogConfig.Type}} size={{index .HostConfig.LogConfig.Config "max-size"}} files={{index .HostConfig.LogConfig.Config "max-file"}}' "$api" "$web"
  docker_read exec echo-protocol-postgres-1 sh -c 'pg_isready -q -U "$POSTGRES_USER" -d "$POSTGRES_DB"'
  docker_read exec echo-protocol-mongodb-1 mongosh --quiet --norc --eval '
    const h=db.hello(); if(h.setName!=="rs0" || !h.isWritablePrimary || h.logicalSessionTimeoutMinutes==null) quit(1)'
  for url in https://api.3.1.238.6.sslip.io/health/ready https://web.3.1.238.6.sslip.io/api/health; do
    [[ $(curl -sS -o /dev/null -w '%{response_code}' --max-time 8 "$url") == 200 ]]
  done
  for app in "$api" "$web"; do
    count=$(docker_read logs --since 5m --tail 500 "$app" 2>&1 |
      awk 'tolower($0) ~ /(^|[[:space:]])(fail:|crit:|error:|unhandled exception)/{n++}END{print n+0}')
    echo "$app sampled_errors=$count"
  done
  disk=$(df --output=pcent / | tail -1 | tr -dc 0-9)
  if (( disk >= 70 )); then echo "DISK_WARNING $disk%"; exit 2; fi
  echo HEALTH_OK
  exit 0
fi
docker_read inspect --format '{{.Config.Image}}' "$api" "$web"
docker_read exec echo-protocol-mongodb-1 mongosh --quiet --eval '
 const h=db.hello();
 printjson({replica:h.setName,primary:h.isWritablePrimary,sessions:h.logicalSessionTimeoutMinutes,wire:h.maxWireVersion,members:h.hosts?.length});
 if (!h.setName || !h.isWritablePrimary || h.logicalSessionTimeoutMinutes == null || !(h.maxWireVersion >= 7)) quit(1);'
for flag in MatchAuthority__AllowRewardedDemos MatchAuthority__RewardedDemosWithoutExpiry; do
  [[ "$(docker_read exec "$api" printenv "$flag")" == true ]] || { echo "Check $flag"; exit 1; }
done
echo ALWAYS_ENABLED
[[ "$(docker_read exec "$web" printenv WEB_PUBLIC_ORIGIN)" == "https://web.3.1.238.6.sslip.io" ]] || { echo "Check WEB_PUBLIC_ORIGIN"; exit 1; }
echo WEB_ORIGIN_OK
summary=$(docker_read exec -i echo-protocol-postgres-1 sh -c 'exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' <<'SQL'
BEGIN READ ONLY;
SET LOCAL statement_timeout='10s';
WITH ledger AS (
 SELECT "WalletId", "BalanceBefore", "BalanceAfter", "Amount",
 row_number() OVER win AS n, lag("BalanceAfter") OVER win AS prev
 FROM "WalletTransactions" WINDOW win AS (PARTITION BY "WalletId" ORDER BY "CreatedAtUtc","Id")
), sums AS (
 SELECT "WalletId",max("BalanceBefore") FILTER (WHERE n=1) AS opening,sum("Amount"::bigint) AS net,
 bool_or("BalanceBefore"::bigint+"Amount"<>"BalanceAfter") AS wrong,
 bool_or(prev<>"BalanceBefore") AS gap
 FROM ledger GROUP BY "WalletId"
)
SELECT json_build_object('wallets',count(*),'with_history',count(s."WalletId"),
 'no_history',count(*) FILTER(WHERE s."WalletId" IS NULL),
 'no_history_default_player',count(*) FILTER(WHERE s."WalletId" IS NULL AND u."Role"='PLAYER' AND w."Balance"=500),
 'no_history_zero_admin',count(*) FILTER(WHERE s."WalletId" IS NULL AND u."Role"='ADMIN' AND w."Balance"=0),
 'difference',count(*) FILTER(WHERE w."Balance"::bigint<>s.opening+s.net),
 'broken_row',count(*) FILTER(WHERE wrong),'sequence_gap',count(*) FILTER(WHERE gap))
FROM "Wallets" w LEFT JOIN sums s ON w."Id"=s."WalletId" LEFT JOIN "Users" u ON u."Id"=w."UserId";
ROLLBACK;
SQL
)
echo "$summary"
python3 -c 'import json,sys
s=json.load(sys.stdin)
if s["no_history"] != s["no_history_default_player"]+s["no_history_zero_admin"] or any(s[k] for k in ("difference","broken_row","sequence_gap")):
    sys.exit("Wallet review required")' <<< "$summary"
echo READ_ONLY_CHECK_OK
