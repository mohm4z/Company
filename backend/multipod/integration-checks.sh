#!/usr/bin/env sh
# Phase I9 many-pod checks of the Integration service (docs/plans/INTEGRATION-PLAN.md §5.3, §15, §18 I9) on
# docker-compose.multipod.yml: integration-api x3 (x2 before the scale-out), integration-worker x2,
# integration-gateway x2, sales-api x3, the mock partner, and two callers (grpc-probe) that call
# integration.v1.PartyVerification/Verify the way Sales does (Platform.Integration.Client, Sales' machine client).
# Per-pod numbers come from each integration-api pod's own grpc_server_calls_total{pod}.
#
#   1. spread    3,000 calls from 2 callers           -> every Integration.Api pod answers 25-42 %
#   2. scale     integration-api 2 -> 3 under load    -> the new pod answers calls within 20 s of listening
#   3. stop      one integration-api pod stopped (SIGTERM) under load -> no failed call
#   4. rolling   every integration-api pod restarted in turn under load -> no failed call
#   5. apidown   every integration-api pod stopped for 20 s -> Sales' calls to Integration fail (Unavailable, or
#                Timeout at their deadline, never later; instantly once the client's circuit is open) while Sales keeps
#                serving its own gRPC (Ping, no failure); calls succeed again once Integration is back
#   6. webhooks  600 partner webhooks, each Gateway pod killed (SIGKILL) in turn mid-run -> every event stored exactly
#                once and processed; the partner resends what failed, with the same event id
#   7. oracle    company-oracle stopped for 30 s and started under load -> what callers see, and how long until the
#                calls succeed again (readiness drops on every Integration host while Oracle is down)
#
# Needs Oracle, Kafka and Redis running, Identity seeded (multipod/grpc-lb-check.sh does it) and the mockpartner
# connection's base URL set to http://mockpartner:8080. Usage, from backend/:
#   sh multipod/integration-checks.sh                 # all checks
#   sh multipod/integration-checks.sh stop rolling    # some of: spread scale stop rolling apidown webhooks oracle
set -u
project=company-multipod
compose="docker compose -f docker-compose.multipod.yml --profile grpc-probe"
out_dir=${OUT_DIR:-/tmp}
failed=0
ts() { date -u +%H:%M:%S; }
secs() { echo "$1" | awk -F'[:.]' '{ printf "%.3f", $1*3600 + $2*60 + $3 + ($4 == "" ? 0 : $4/1000) }'; }
ids() { docker ps --filter "label=com.docker.compose.project=$project" --filter "label=com.docker.compose.service=$1" --format '{{.ID}}' | sort; }
names() { docker ps -a --filter "label=com.docker.compose.project=$project" --format '{{.ID}} {{.Names}}'; }
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1"; failed=$((failed + 1)); }

wait_listening() { # container, since (RFC3339) -> the UTC time it started listening on the gRPC port 8081
  i=0
  while [ $i -lt 240 ]; do
    line=$(docker logs -t --since "$2" "$1" 2>&1 | grep -m1 "Now listening on: http://\[::\]:8081")
    if [ -n "$line" ]; then echo "$line" | cut -c12-23; return 0; fi
    i=$((i + 1)); sleep 0.5
  done
  echo "never"; return 1
}

probe() { # name, then -e settings
  name=$1; shift
  docker rm -f "$name" > /dev/null 2>&1
  $compose run -d --no-deps --name "$name" -e Grpc__Clients__integration__Address=dns:///integration-api:8081 \
    -e ServiceClient__ClientId=sales-api -e ServiceClient__ClientSecret=sales-api-dev-secret "$@" grpc-probe > /dev/null
}

collect() { # probe names -> their lines in $out_dir/int-<name>.txt, exit codes
  for name in "$@"; do
    code=$(docker wait "$name")
    echo "$code" > "$out_dir/int-$name.exit"
    docker logs "$name" > "$out_dir/int-$name.txt" 2>&1
    echo "  $name exit $code: $(grep -E '^(TOTAL|RESULT)' "$out_dir/int-$name.txt" | tail -1 | cut -c1-400)"
    grep -E "^FAIL" "$out_dir/int-$name.txt" | head -3 | sed 's/^/    /'
    docker rm "$name" > /dev/null
  done
}

pods_of() { # probe name -> "  <container name> <calls> <first answered>" from its POD lines
  names > "$out_dir/int-names.txt"
  awk 'NR==FNR { n[$1]=$2; next } $1=="POD" { printf "  %-40s %6d calls  first %s\n", ($2 in n ? n[$2] : $2), $3, $4 }' "$out_dir/int-names.txt" "$out_dir/int-$1.txt"
}

failed_calls() { # probe names -> failed calls in total
  for name in "$@"; do grep -E '^TOTAL' "$out_dir/int-$name.txt" | sed 's/.*failed=\([0-9]*\).*/\1/'; done | awk '{ s += $1 } END { print s + 0 }'
}

up() {
  echo "$(ts) start integration-api x3, integration-worker x2, integration-gateway x2, sales-api x3, mockpartner"
  # The job tables (HF_, JOB_*) and the schema: the worker's --migrate, like the Helm migration Job.
  $compose run --rm --no-deps integration-worker --migrate > "$out_dir/int-migrate.txt" 2>&1 || { echo "integration-worker --migrate failed"; tail -20 "$out_dir/int-migrate.txt"; exit 1; }
  $compose up -d identity-api mockpartner > /dev/null 2>&1
  $compose up -d --no-recreate --scale sales-api=3 --scale integration-api=3 --scale integration-worker=2 --scale integration-gateway=2 \
    sales-api integration-api integration-worker integration-gateway > /dev/null 2>&1
  for id in $(ids integration-api) $(ids sales-api); do wait_listening "$id" "2000-01-01T00:00:00Z" > /dev/null; done
  sleep 5
}

check_spread() {
  echo "== 1. spread: 2 callers x 1,500 Verify calls over 3 Integration.Api pods (each must answer 25-42 %)"
  $compose up -d --no-recreate --scale integration-api=3 integration-api > /dev/null 2>&1; sleep 3
  probe int-probe-a -e Probe__Mode=integration -e Probe__Calls=1500 -e Probe__Concurrency=8
  probe int-probe-b -e Probe__Mode=integration -e Probe__Calls=1500 -e Probe__Concurrency=8
  collect int-probe-a int-probe-b
  # Both measured every pod's counter around their own run; the later one's window holds both callers' calls.
  best=$(for n in int-probe-a int-probe-b; do awk -v n=$n '$1=="POD" { s += $3 } END { print s + 0, n }' "$out_dir/int-$n.txt"; done | sort -n | tail -1)
  total=${best% *}; name=${best#* }
  names > "$out_dir/int-names.txt"
  awk -v t="$total" 'NR==FNR { n[$1]=$2; next } $1=="POD" { printf "  %-40s %6d calls  %5.1f %%\n", ($2 in n ? n[$2] : $2), $3, 100*$3/t }' "$out_dir/int-names.txt" "$out_dir/int-$name.txt" | tee "$out_dir/int-spread.txt"
  bad=$(awk '{ p=$(NF-1); if (p < 25 || p > 42) print }' "$out_dir/int-spread.txt" | wc -l)
  pods=$(wc -l < "$out_dir/int-spread.txt")
  echo "  $total calls answered in the window"
  [ "$pods" -eq 3 ] && [ "$bad" -eq 0 ] && [ "$total" -ge 3000 ] && [ "$(failed_calls int-probe-a int-probe-b)" -eq 0 ] && pass spread || fail spread
}

check_scale() {
  echo "== 2. scale-out: integration-api 2 -> 3 under load, callers keep running"
  $compose up -d --no-recreate --scale integration-api=2 integration-api > /dev/null 2>&1
  sleep 5
  before=$(ids integration-api)
  probe int-probe-a -e Probe__Mode=integration-load -e Probe__Duration=00:01:20
  probe int-probe-b -e Probe__Mode=integration-load -e Probe__Duration=00:01:20
  sleep 20
  scaled_at=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  echo "$(ts) scale integration-api to 3"
  $compose up -d --no-recreate --scale integration-api=3 integration-api > /dev/null 2>&1
  new=$(ids integration-api | grep -v -F "$before" | head -1)
  ready=$(wait_listening "$new" "$scaled_at")
  echo "$(ts) new pod $(docker inspect -f '{{.Name}}' "$new") listening at $ready"
  collect int-probe-a int-probe-b
  pods_of int-probe-b
  first=$(awk -v id="$new" '$1=="POD" && $2==id { print $4 }' "$out_dir/int-int-probe-b.txt" "$out_dir/int-int-probe-a.txt" | sort | head -1)
  if [ -n "$first" ] && [ "$first" != "-" ] && [ "$ready" != "never" ]; then
    d=$(awk -v a="$(secs "$first")" -v b="$(secs "$ready")" 'BEGIN { printf "%.1f", a - b }')
    echo "  first answered call on the new pod seen at $first: $d s after it listened (1 s resolution)"
    awk -v d="$d" 'BEGIN { exit !(d <= 20) }' && [ "$(failed_calls int-probe-a int-probe-b)" -eq 0 ] && pass scale-out || fail scale-out
  else
    fail "scale-out: the new pod answered no call"
  fi
}

check_stop() {
  echo "== 3. stop one integration-api pod under load (no call may fail)"
  probe int-probe-a -e Probe__Mode=integration-load -e Probe__Duration=00:00:45
  probe int-probe-b -e Probe__Mode=integration-load -e Probe__Duration=00:00:45
  sleep 15
  victim=$(ids integration-api | head -1)
  echo "$(ts) docker stop $(docker inspect -f '{{.Name}}' "$victim") (SIGTERM, graceful)"
  docker stop -t 30 "$victim" > /dev/null
  echo "$(ts) stopped"
  collect int-probe-a int-probe-b
  pods_of int-probe-b
  [ "$(failed_calls int-probe-a int-probe-b)" -eq 0 ] && pass stop || fail stop
  since=$(date -u +%Y-%m-%dT%H:%M:%SZ); docker start "$victim" > /dev/null; wait_listening "$victim" "$since" > /dev/null
}

check_rolling() {
  echo "== 4. rolling restart of every integration-api pod under load (no call may fail)"
  probe int-probe-a -e Probe__Mode=integration-load -e Probe__Duration=00:02:30
  probe int-probe-b -e Probe__Mode=integration-load -e Probe__Duration=00:02:30
  sleep 10
  for id in $(ids integration-api); do
    since=$(date -u +%Y-%m-%dT%H:%M:%SZ)
    echo "$(ts) restart $(docker inspect -f '{{.Name}}' "$id")"
    docker restart -t 30 "$id" > /dev/null
    echo "$(ts) listening again at $(wait_listening "$id" "$since")"
    sleep 15
  done
  collect int-probe-a int-probe-b
  [ "$(failed_calls int-probe-a int-probe-b)" -eq 0 ] && pass rolling || fail rolling
}

check_apidown() {
  echo "== 5. Integration.Api down for 20 s while Sales serves (Sales' calls to Integration fail fast; Sales' own gRPC keeps working)"
  # A failed call may take at most its deadline (Grpc:Clients:integration:Timeout of the client, 5 s here) and must not
  # hang beyond it. The client's circuit breaker opens once failures pass half of its 30 s window and then answers at
  # once; it stays open its BreakDuration (15 s) after Integration is back, so the run lasts long enough to see that.
  probe int-probe-a -e Probe__Mode=integration-load -e Probe__Duration=00:01:40 -e Probe__ExpectFailures=true -e Probe__FastFailMs=5500
  probe int-probe-s -e Probe__Mode=load -e Probe__Duration=00:01:40 -e ServiceClient__ClientId=grpc-probe -e ServiceClient__ClientSecret=grpc-probe-dev-secret
  sleep 15
  all=$(ids integration-api)
  echo "$(ts) docker stop every integration-api pod"
  docker stop -t 30 $all > /dev/null
  echo "$(ts) all stopped; 20 s"
  sleep 20
  since=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  docker start $all > /dev/null
  for id in $all; do wait_listening "$id" "$since" > /dev/null; done
  echo "$(ts) integration-api listening again"
  collect int-probe-a int-probe-s
  slowest=$(grep '^RESULT' "$out_dir/int-int-probe-a.txt" | sed 's/.*"slowestFailureMs":\([0-9]*\).*/\1/')
  outcomes=$(grep '^RESULT' "$out_dir/int-int-probe-a.txt" | sed 's/.*"outcomes":\({[^}]*}\).*/\1/')
  last_fail=$(grep '^FAIL' "$out_dir/int-int-probe-a.txt" | tail -1 | awk '{ print $2 }')
  echo "  Integration calls: $outcomes, slowest failure ${slowest} ms, last failure at $last_fail (back at $(ts) minus the wait)"
  echo "  Sales Ping while Integration was down: $(grep '^TOTAL' "$out_dir/int-int-probe-s.txt")"
  echo "  per second while down (outcomes, slowest call):"
  grep '^TICK' "$out_dir/int-int-probe-a.txt" | awk '{ print "    " $2, $3, $4 }' | grep -v '{"Success":[0-9]*} ' | head -40
  tail_ok=$(grep '^TICK' "$out_dir/int-int-probe-a.txt" | tail -5 | grep -c '^TICK [0-9:]* {"Success":[0-9]*} ')
  [ "$(grep '^TOTAL' "$out_dir/int-int-probe-s.txt" | sed 's/.*failed=\([0-9]*\).*/\1/')" = "0" ] && [ "${slowest:-99999}" -lt 5500 ] && [ "$tail_ok" -ge 3 ] && pass apidown || fail apidown
}

sql() { # INTEGRATION's own account, read only
  printf 'set heading off feedback off pagesize 0\n%s\nexit\n' "$1" | docker exec -i company-oracle sqlplus -s INTEGRATION/IntegrationDev123@//localhost:1521/FREEPDB1
}

check_webhooks() {
  echo "== 6. 600 partner webhooks; each Gateway pod killed (SIGKILL) in turn mid-run"
  $compose up -d --no-recreate --scale integration-gateway=2 integration-gateway > /dev/null 2>&1; sleep 5
  tag="i9gw$(date -u +%H%M%S)"
  probe int-probe-w -e Probe__Mode=webhooks -e Probe__Calls=600 -e Probe__Concurrency=4 -e Probe__Pause=00:00:00.150 -e Probe__Tag=$tag
  sleep 4
  # The mock partner keeps its connections to one Gateway pod; killing both in turn hits the one that carries them.
  for victim in $(ids integration-gateway); do
    echo "$(ts) docker kill $(docker inspect -f '{{.Name}}' "$victim")"
    docker kill "$victim" > /dev/null
    sleep 3
    docker start "$victim" > /dev/null 2>&1
    sleep 6
  done
  collect int-probe-w
  # The kills only count if they happened while the partner was still sending.
  echo "  partner sent from $(sed -n 's/.*"started":"\([^"]*\)".*/\1/p' "$out_dir/int-int-probe-w.txt") to $(sed -n 's/.*"ended":"\([^"]*\)".*/\1/p' "$out_dir/int-int-probe-w.txt")"
  grep -E '^RESEND' "$out_dir/int-int-probe-w.txt" | wc -l | sed 's/^/  resends: /'
  grep -E '^RESEND' "$out_dir/int-int-probe-w.txt" | head -4 | sed 's/^/    /'
  sleep 10 # the inbound pump maps stored messages within its poll interval
  echo "  stored rows by state for $tag:"
  sql "select state || ' ' || count(*) || ' rows, ' || count(distinct event_id) || ' event ids' from INT_INBOUND_MESSAGES where event_id like '$tag-%' group by state;" | sed 's/^/    /'
  rows=$(sql "select count(*) from INT_INBOUND_MESSAGES where event_id like '$tag-%';" | tr -d '[:space:]')
  distinct=$(sql "select count(distinct event_id) from INT_INBOUND_MESSAGES where event_id like '$tag-%';" | tr -d '[:space:]')
  processed=$(sql "select count(*) from INT_INBOUND_MESSAGES where event_id like '$tag-%' and state = 'Processed';" | tr -d '[:space:]')
  # Processed means mapped and put in the outbox; the events count only once the outbox has published them to Kafka.
  i=0
  until published=$(sql "select count(*) from OUTBOX_MESSAGES where message_key like 'mockpartner:$tag-%' and processed_at_utc is not null;" | tr -d '[:space:]'); [ "$published" = "600" ] || [ $i -ge 20 ]; do i=$((i + 1)); sleep 3; done
  events=$(sql "select count(*) from OUTBOX_MESSAGES where message_key like 'mockpartner:$tag-%';" | tr -d '[:space:]')
  echo "  rows $rows, distinct event ids $distinct, processed $processed, events $events, published to Kafka $published (expected 600 each)"
  [ "$rows" = "600" ] && [ "$distinct" = "600" ] && [ "$processed" = "600" ] && [ "$events" = "600" ] && [ "$published" = "600" ] && [ "$(cat "$out_dir/int-int-probe-w.exit")" = "0" ] && pass webhooks || fail webhooks
}

check_oracle() {
  echo "== 7. Oracle stopped for 30 s and started again under load"
  probe int-probe-a -e Probe__Mode=integration-load -e Probe__Duration=00:03:00
  sleep 15
  echo "$(ts) docker stop company-oracle"
  docker stop -t 60 company-oracle > /dev/null
  echo "$(ts) stopped; 30 s"
  sleep 30
  echo "$(ts) docker start company-oracle"
  docker start company-oracle > /dev/null
  i=0; until docker exec company-oracle healthcheck.sh > /dev/null 2>&1 || [ $i -ge 120 ]; do i=$((i + 1)); sleep 2; done
  echo "$(ts) Oracle healthy again"
  collect int-probe-a
  echo "  per second (outcomes):"
  grep '^TICK' "$out_dir/int-int-probe-a.txt" | awk '{ print "    " $2, $3 }' | uniq -f1 -c | head -40
  ok_at_end=$(grep '^TICK' "$out_dir/int-int-probe-a.txt" | tail -5 | grep -c '"Success"')
  [ "$ok_at_end" -ge 3 ] && pass "oracle (calls succeed again after the outage)" || fail oracle
}

[ $# -gt 0 ] || set -- spread scale stop rolling apidown webhooks oracle
up
for check in "$@"; do "check_$check"; done
echo "$(ts) done, failed checks: $failed"
exit $failed
