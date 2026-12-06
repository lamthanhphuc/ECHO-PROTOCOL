#!/usr/bin/env bash
set -euo pipefail

schema=$1
mongo_db=$2
[[ "$schema" =~ ^m4_[a-f0-9]+$ && "$mongo_db" =~ ^[A-Za-z0-9_]+$ ]]
[[ "${ECHO_BM04_SOURCE_POSTGRES}" =~ ^[a-f0-9]{64}$ ]]
out="$GITHUB_WORKSPACE/TestResults/bm04-restore"
mkdir -p "$out"
exec > >(tee "$out/restore.log") 2>&1
set -x

pg_target=""
mongo_target=""
cleanup() {
    if [[ -n "$pg_target" ]]; then docker rm -f "$pg_target" >/dev/null; fi
    if [[ -n "$mongo_target" ]]; then docker rm -f "$mongo_target" >/dev/null; fi
}
trap cleanup EXIT
pg_target=$(docker run -d -e POSTGRES_HOST_AUTH_METHOD=trust -e POSTGRES_DB=echo_restore postgres:16)
mongo_target=$(docker run -d -e GLIBC_TUNABLES=glibc.pthread.rseq=1 mongo:8)
for attempt in {1..45}; do
    if docker exec "$pg_target" pg_isready -h 127.0.0.1 -U postgres -d echo_restore &&
       docker exec "$mongo_target" mongosh --quiet --eval 'db.adminCommand({ping:1}).ok'; then
        break
    fi
    sleep 1
done

pg_snapshot() {
    docker exec -i "$1" psql -X -v ON_ERROR_STOP=1 -qAt -U postgres -d "$2" <<SQL
SET search_path TO "$schema";
SELECT 'users', count(*), jsonb_agg("Id" ORDER BY "Id") FROM "Users";
SELECT 'wallets', count(*), jsonb_agg(jsonb_build_array("Id","UserId","Balance") ORDER BY "Id") FROM "Wallets";
SELECT 'ledger', count(*), jsonb_agg(jsonb_build_array("Id","WalletId","ReferenceId","Amount","BalanceBefore","BalanceAfter") ORDER BY "Id") FROM "WalletTransactions";
SELECT 'ownership', count(*), jsonb_agg(jsonb_build_array("InventoryItemId","UserId","ShopItemId","PurchaseId") ORDER BY "InventoryItemId") FROM "InventoryItems";
SELECT 'results', count(*), jsonb_agg(jsonb_build_array("MatchId","Outcome","RewardStatus") ORDER BY "MatchId") FROM "MatchResults";
SQL
}

mongo_snapshot() {
    docker exec "$1" mongosh "$mongo_db" --quiet --eval '
      const events = db.telemetry_events.find().sort({_id: 1}).toArray();
      if (events.length !== 2) quit(1);
      print(EJSON.stringify({ count: events.length, documents: events }));
    '
}

pg_snapshot "$ECHO_BM04_SOURCE_POSTGRES" echo_protocol_test > "$out/postgres-before.txt"
mongo_snapshot aed_mongo_ci > "$out/mongo-before.json"
awk -F'|' 'NF < 3 || $2 < 1 {exit 1} END {if (NR != 5) exit 1}' "$out/postgres-before.txt"

docker exec "$ECHO_BM04_SOURCE_POSTGRES" pg_dump -U postgres -d echo_protocol_test \
    --schema="$schema" --format=custom --no-owner --no-acl > "$out/postgres.dump"
docker exec aed_mongo_ci mongodump --db "$mongo_db" --archive > "$out/mongo.archive"
(cd "$out"; sha256sum postgres.dump mongo.archive > archive-sha256.txt)

docker exec -i "$pg_target" pg_restore -U postgres -d echo_restore \
    --exit-on-error --no-owner --no-acl < "$out/postgres.dump"
docker exec -i "$mongo_target" mongorestore --nsInclude="$mongo_db.*" --stopOnError --archive < "$out/mongo.archive"
pg_snapshot "$pg_target" echo_restore > "$out/postgres-after.txt"
mongo_snapshot "$mongo_target" > "$out/mongo-after.json"
diff -u "$out/postgres-before.txt" "$out/postgres-after.txt" > "$out/postgres.diff"
diff -u "$out/mongo-before.json" "$out/mongo-after.json" > "$out/mongo.diff"
printf '%s\n' 'TC-NFR-09-01: zero selected mismatches in PostgreSQL and MongoDB.' | tee "$out/result.txt"
