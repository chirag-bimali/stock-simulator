#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
pg=$(pg_config --bindir)
root=$(mktemp -d "${TMPDIR:?}/dh.XXXXXX")
cleanup() {
  if [[ -f "$root/data/postmaster.pid" ]]; then "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U demo_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" -o "-F -c listen_addresses='' -k '$root'" -w start >/dev/null
export PGHOST="$root" PGDATABASE=postgres PGUSER=demo_test PGPORT=5432
psql=(psql -X -v ON_ERROR_STOP=1 -q)
dotnet=${DOTNET:-dotnet}
"$dotnet" build -p:NuGetAudit=false --disable-build-servers -m:1
harness() { "$dotnet" bin/Debug/net8.0/DemoHistory.dll "$root" "$1"; }
harness setup

snapshot() { pg_dump --data-only --schema=public --no-owner --restrict-key=demoHistoryTest | sha256sum; }
initial=$(snapshot)
script=../../demo-history/backfill.sql
[[ -f "$script" ]] || { echo 'FAIL: no opt-in backfill for active stock'; exit 1; }
backfill() { "${psql[@]}" -v end_utc=2025-03-01T00:00:00Z -f "$script" >/dev/null; }
check() { [[ $("${psql[@]}" -Atc "$1") == t ]] || { echo "FAIL: $1"; exit 1; }; }
harness unpublished
"${psql[@]}" -f ../../demo-history/schema.sql -f interrupt.sql
if backfill 2>"$root/interrupted.log"; then echo 'FAIL: expected fixture interruption'; exit 1; fi
check 'select count(*)=10080 from demo_history.minute'
harness unpublished
sample() { "${psql[@]}" -Atc "select * from demo_history.minute where stock_id=1 and at<'2023-03-02Z' order by at" | sha256sum; }
first_day=$(sample)
"${psql[@]}" -c "ALTER TABLE demo_history.minute DROP CONSTRAINT stop_fixture; DELETE FROM demo_history.minute WHERE at<'2023-03-02Z';"
backfill
[[ $(sample) == "$first_day" ]] || { echo 'FAIL: retry produced different prices'; exit 1; }
coverage() {
  check "select every(case when active then rows=1052640 and first_at='$1' and last_at='$2' else rows=0 end) from (select s.\"IsActive\" active,count(m.at) rows,min(m.at) first_at,max(m.at) last_at from \"Stocks\" s left join demo_history.minute m on m.stock_id=s.\"Id\" group by s.\"Id\") t"
}
coverage 2023-03-01T00:00Z 2025-02-28T23:59Z
[[ $(snapshot) == "$initial" ]] || { echo 'FAIL: first generation changed exchange data'; exit 1; }
harness later
original=$(snapshot)
backfill
coverage 2023-03-01T00:00Z 2025-02-28T23:59Z
check 'select every(previous is null or previous=o) and every(l>0 and l<=least(o,c) and h>=greatest(o,c) and v>0) from (select *,lag(c) over(partition by stock_id order by at) previous from demo_history.minute) b'
"${psql[@]}" -c 'select s."Symbol",count(*),sum(v),min(at),max(at) from demo_history.minute join "Stocks" s on stock_id=s."Id" group by s."Symbol" order by s."Symbol"'
backfill
[[ $(snapshot) == "$original" ]] || { echo 'FAIL: exchange data changed'; exit 1; }
harness api
"${psql[@]}" -v end_utc=2025-03-01T00:01:00Z -f "$script" >/dev/null
coverage 2023-03-01T00:01Z 2025-03-01T00:00Z
harness edges
[[ $(snapshot) == "$original" ]] || { echo 'FAIL: rolling publication changed exchange data'; exit 1; }
echo 'PASS: full coverage for every active listing; inactive excluded; identical financial snapshots before and after generation, retry and refresh'
