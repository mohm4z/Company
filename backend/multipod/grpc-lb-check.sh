#!/usr/bin/env sh
# Phase I1 exit check (docs/plans/INTEGRATION-PLAN.md §5.3): gRPC calls spread over EVERY pod of the target, never one pod per
# HTTP/2 connection. Runs on docker-compose.multipod.yml: 3 replicas of sales-api, 2 callers (grpc-probe, which calls
# sales.internal.v1.SalesInternal/Ping through BB.Grpc with dns:///sales-api:8081 and a service token).
#
#   1. spread      3,000 calls from 2 callers -> every Sales pod gets 25-42 %
#   2. scale-out   Sales 2 -> 3 under load    -> the new pod gets calls within 20 s of being up, callers not restarted
#   3. stop        one Sales pod stopped under load      -> no failed (idempotent) call
#   4. rolling     every Sales pod restarted in turn under load -> no failed (idempotent) call
#   0. auth        service-token checks against the real Identity (primary/second secret, refusals)
#
# Needs Oracle, Kafka and Redis running (see docker-compose.multipod.yml). Usage, from backend/:
#   sh multipod/grpc-lb-check.sh            # all checks
#   sh multipod/grpc-lb-check.sh spread     # one of: auth spread scale stop rolling
set -u
project=company-multipod
compose="docker compose -f docker-compose.multipod.yml --profile grpc-probe"
failed=0
ts() { date -u +%H:%M:%S; }
secs() { echo "$1" | awk -F'[:.]' '{ printf "%.3f", $1*3600 + $2*60 + $3 + ($4 == "" ? 0 : $4/1000) }'; }
sales_ids() { docker ps --filter "label=com.docker.compose.project=$project" --filter "label=com.docker.compose.service=sales-api" --format '{{.ID}}' | sort; }
# Container id (12) -> compose name, so pods print as names.
names() { docker ps -a --filter "label=com.docker.compose.project=$project" --format '{{.ID}} {{.Names}}'; }

wait_listening() { # container, since (RFC3339) -> prints the UTC time it started listening on 8081
  i=0
  while [ $i -lt 120 ]; do
    line=$(docker logs -t --since "$2" "$1" 2>&1 | grep -m1 "Now listening on: http://\[::\]:8081")
    if [ -n "$line" ]; then echo "$line" | cut -c12-23; return 0; fi
    i=$((i + 1)); sleep 0.5
  done
  echo "never"; return 1
}

probe() { # name, then -e settings
  name=$1; shift
  docker rm -f "$name" > /dev/null 2>&1
  $compose run -d --no-deps --name "$name" "$@" grpc-probe > /dev/null
}

collect() { # probe names -> per-pod totals and failures
  for name in "$@"; do docker wait "$name" > /dev/null; done
  for name in "$@"; do docker logs "$name" 2>&1 | grep -E "^(POD|TOTAL|FAIL)" | sed "s/^/$name /"; done > /tmp/grpc-lb-$$.txt
  cat /tmp/grpc-lb-$$.txt | grep " TOTAL "
  grep " FAIL " /tmp/grpc-lb-$$.txt | head -5
  names > /tmp/grpc-lb-names-$$.txt
  awk 'NR==FNR { n[$1]=$2; next } $2=="POD" { c[$3]+=$4; t+=$4 } END { for (p in c) printf "  %-28s %5d calls  %5.1f %%\n", (p in n ? n[p] : p), c[p], 100*c[p]/t }' \
    /tmp/grpc-lb-names-$$.txt /tmp/grpc-lb-$$.txt | sort
  for name in "$@"; do docker rm "$name" > /dev/null; done
}

failures() { awk '$2=="TOTAL" { split($4, f, "="); s+=f[2] } END { print s+0 }' /tmp/grpc-lb-$$.txt; }

up() {
  echo "$(ts) build and start identity-api and 3 x sales-api"
  $compose build identity-api sales-api grpc-probe > /dev/null || exit 1
  # Seeds the machine clients (and web-bff's client), like the Helm migration Job.
  $compose run --rm identity-api --migrate > /dev/null 2>&1 || { echo "identity migrate/seed failed"; exit 1; }
  $compose up -d identity-api > /dev/null 2>&1
  $compose up -d --no-recreate --scale sales-api=3 sales-api > /dev/null 2>&1
  for id in $(sales_ids); do wait_listening "$id" "2000-01-01T00:00:00Z" > /dev/null; done
  sleep 3
}

check_auth() {
  echo "== 0. auth: service tokens against the real Identity"
  probe grpc-probe-auth -e Probe__Mode=auth
  docker wait grpc-probe-auth > /dev/null
  docker logs grpc-probe-auth 2>&1 | grep "^AUTH"
  docker logs grpc-probe-auth 2>&1 | grep -q "AUTH RESULT failed=0" || failed=$((failed + 1))
  docker rm grpc-probe-auth > /dev/null
}

check_spread() {
  echo "== 1. spread: 2 callers x 1,500 calls over 3 Sales pods (each must get 25-42 %)"
  probe grpc-probe-a -e Probe__Mode=count -e Probe__Calls=1500 -e Probe__Concurrency=8
  probe grpc-probe-b -e Probe__Mode=count -e Probe__Calls=1500 -e Probe__Concurrency=8
  out=$(collect grpc-probe-a grpc-probe-b); echo "$out"
  bad=$(echo "$out" | awk '/ %$/ { p=$(NF-1); if (p < 25 || p > 42) print }' | wc -l)
  pods=$(echo "$out" | grep -c ' %$')
  [ "$pods" -eq 3 ] && [ "$bad" -eq 0 ] && [ "$(failures)" -eq 0 ] && echo "PASS spread" || { echo "FAIL spread"; failed=$((failed + 1)); }
}

check_scale() {
  echo "== 2. scale-out: Sales 2 -> 3 under load, callers keep running"
  $compose up -d --no-recreate --scale sales-api=2 sales-api > /dev/null 2>&1
  sleep 5
  before=$(sales_ids)
  probe grpc-probe-a -e Probe__Mode=load -e Probe__Duration=00:01:20
  probe grpc-probe-b -e Probe__Mode=load -e Probe__Duration=00:01:20
  sleep 20
  scaled_at=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  echo "$(ts) scale sales-api to 3"
  $compose up -d --no-recreate --scale sales-api=3 sales-api > /dev/null 2>&1
  new=$(sales_ids | grep -v -F "$before" | head -1)
  ready=$(wait_listening "$new" "$scaled_at")
  echo "$(ts) new pod $new listening at $ready"
  out=$(collect grpc-probe-a grpc-probe-b); echo "$out"
  first=$(grep " POD $new" /tmp/grpc-lb-$$.txt | awk '{ print $5 }' | sort | head -1)
  scaled=$(echo "$scaled_at" | cut -c12-19)
  if [ -n "$first" ] && [ "$ready" != "never" ]; then
    after_ready=$(awk -v a="$(secs "$first")" -v b="$(secs "$ready")" 'BEGIN { printf "%.1f", a - b }')
    after_scale=$(awk -v a="$(secs "$first")" -v b="$(secs "$scaled")" 'BEGIN { printf "%.1f", a - b }')
    echo "  first call on the new pod at $first: ${after_ready} s after it listened, ${after_scale} s after the scale command"
    awk -v d="$after_ready" 'BEGIN { exit !(d <= 20) }' && [ "$(failures)" -eq 0 ] && echo "PASS scale-out" || { echo "FAIL scale-out"; failed=$((failed + 1)); }
  else
    echo "FAIL scale-out: the new pod got no call"; failed=$((failed + 1))
  fi
}

check_stop() {
  echo "== 3. stop one Sales pod under load (idempotent Ping: no call may fail)"
  probe grpc-probe-a -e Probe__Mode=load -e Probe__Duration=00:00:45
  probe grpc-probe-b -e Probe__Mode=load -e Probe__Duration=00:00:45
  sleep 15
  victim=$(sales_ids | head -1)
  echo "$(ts) docker stop $victim (SIGTERM, graceful)"
  docker stop -t 30 "$victim" > /dev/null
  echo "$(ts) stopped"
  out=$(collect grpc-probe-a grpc-probe-b); echo "$out"
  [ "$(failures)" -eq 0 ] && echo "PASS stop" || { echo "FAIL stop"; failed=$((failed + 1)); }
  docker start "$victim" > /dev/null
  wait_listening "$victim" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > /dev/null
}

check_rolling() {
  echo "== 4. rolling restart of every Sales pod under load (no call may fail)"
  probe grpc-probe-a -e Probe__Mode=load -e Probe__Duration=00:02:30
  probe grpc-probe-b -e Probe__Mode=load -e Probe__Duration=00:02:30
  sleep 10
  for id in $(sales_ids); do
    since=$(date -u +%Y-%m-%dT%H:%M:%SZ)
    echo "$(ts) restart $id"
    docker restart -t 30 "$id" > /dev/null
    echo "$(ts) listening again at $(wait_listening "$id" "$since")"
    sleep 15
  done
  out=$(collect grpc-probe-a grpc-probe-b); echo "$out"
  [ "$(failures)" -eq 0 ] && echo "PASS rolling" || { echo "FAIL rolling"; failed=$((failed + 1)); }
}

[ $# -gt 0 ] || set -- auth spread scale stop rolling
up
for check in "$@"; do "check_$check"; done
rm -f /tmp/grpc-lb-$$.txt /tmp/grpc-lb-names-$$.txt
echo "$(ts) done, failed checks: $failed"
exit $failed
