#!/usr/bin/env bash
# One-shot setup of Elasticsearch and Kibana for the Company technical logs (docs/plans/LOGGING-PLAN.md §8).
# Run by the company-elastic-setup container on every `docker compose -f docker-compose.observability.yml up`.
#
# Idempotent: every object carries a hash of its definition (_meta.setup_hash / metadata.setup_hash); an object whose
# hash already matches is left alone ("unchanged"), anything else is created or replaced ("updated"). So a second `up`
# changes nothing in Elasticsearch, and editing a file here and running `up` again applies exactly that change.
# The Kibana saved objects are imported with overwrite, which gives the same objects again.
set -euo pipefail

ES_URL="${ES_URL:-http://elasticsearch:9200}"
KIBANA_URL="${KIBANA_URL:-http://kibana:5601}"
: "${ELASTIC_PASSWORD:?ELASTIC_PASSWORD is required}"
: "${KIBANA_SYSTEM_PASSWORD:?KIBANA_SYSTEM_PASSWORD is required}"
: "${LOGS_WRITER_PASSWORD:?LOGS_WRITER_PASSWORD is required}"
LOGS_RETENTION_DAYS="${LOGS_RETENTION_DAYS:-14}"
DIR="$(cd "$(dirname "$0")" && pwd)"
ES_DIR="$DIR/elasticsearch"

if ! [[ "$LOGS_RETENTION_DAYS" =~ ^[1-9][0-9]*$ ]]; then
  echo "LOGS_RETENTION_DAYS must be a positive whole number of days, got '$LOGS_RETENTION_DAYS'" >&2
  exit 1
fi

log() { echo "[elastic-setup] $*"; }

# curl as the elastic superuser; prints the body, fails on HTTP >= 400 (body still printed to stderr).
es() {
  local method="$1" path="$2" body="${3:-}" out status
  out="$(mktemp)"
  if [[ -n "$body" ]]; then
    status="$(curl -sS -o "$out" -w '%{http_code}' -u "elastic:$ELASTIC_PASSWORD" -X "$method" "$ES_URL$path" \
      -H 'Content-Type: application/json' --data-binary "$body")"
  else
    status="$(curl -sS -o "$out" -w '%{http_code}' -u "elastic:$ELASTIC_PASSWORD" -X "$method" "$ES_URL$path")"
  fi
  if (( status >= 400 )); then
    echo "$method $path -> HTTP $status: $(cat "$out")" >&2
    rm -f "$out"
    return 1
  fi
  cat "$out"
  rm -f "$out"
}

# Status code only, for existence checks (404 is an answer, not an error).
es_status() {
  curl -sS -o /dev/null -w '%{http_code}' -u "$2" "$ES_URL$1"
}

# Renders a definition file: retention placeholder, then the hash of the result, then the password (never hashed).
render() {
  local file="$1" password="${2:-}" text hash
  text="$(sed "s/__RETENTION_DAYS__/$LOGS_RETENTION_DAYS/g" "$file")"
  hash="$(printf '%s' "$text" | sha256sum | cut -c1-16)"
  text="${text//__SETUP_HASH__/$hash}"
  [[ -n "$password" ]] && text="${text//__PASSWORD__/$password}"
  RENDERED="$text"
  RENDERED_HASH="$hash"
}

# apply <label> <GET/PUT path> <file>: PUT the rendered file unless the current object already has its hash.
apply() {
  local label="$1" path="$2" file="$3" current
  render "$file"
  current="$(es GET "$path" 2>/dev/null || true)"
  if [[ "$current" == *"\"setup_hash\":\"$RENDERED_HASH\""* ]]; then
    log "$label: unchanged"
  else
    es PUT "$path" "$RENDERED" > /dev/null
    log "$label: updated"
  fi
}

log "waiting for Elasticsearch at $ES_URL"
for i in $(seq 1 60); do
  if curl -fsS -o /dev/null -u "elastic:$ELASTIC_PASSWORD" "$ES_URL/_cluster/health?wait_for_status=yellow&timeout=5s"; then
    break
  fi
  if (( i == 60 )); then echo "Elasticsearch did not become ready" >&2; exit 1; fi
  sleep 5
done

# 1. Password of the built-in kibana_system user (Kibana's own connection to Elasticsearch).
if [[ "$(es_status /_security/_authenticate "kibana_system:$KIBANA_SYSTEM_PASSWORD")" == "200" ]]; then
  log "kibana_system password: unchanged"
else
  es POST /_security/user/kibana_system/_password "{\"password\":\"$KIBANA_SYSTEM_PASSWORD\"}" > /dev/null
  log "kibana_system password: updated"
fi

# 2. ILM policy, 3. component and index templates (the component template must exist before the index template).
apply "ILM policy company-logs (delete after ${LOGS_RETENTION_DAYS}d)" /_ilm/policy/company-logs "$ES_DIR/ilm-policy.json"
apply "component template company-logs@custom" /_component_template/company-logs@custom "$ES_DIR/component-template.json"
apply "index template company-logs" /_index_template/company-logs "$ES_DIR/index-template.json"

# 4. Writer role and user (services), 5. reader role (support, later).
apply "role company_logs_writer" /_security/role/company_logs_writer "$ES_DIR/role-logs-writer.json"
apply "role company_logs_reader" /_security/role/company_logs_reader "$ES_DIR/role-logs-reader.json"

render "$ES_DIR/user-logs-writer.json" "$LOGS_WRITER_PASSWORD"
current="$(es GET /_security/user/company-logs-writer 2>/dev/null || true)"
if [[ "$current" == *"\"setup_hash\":\"$RENDERED_HASH\""* ]] &&
   [[ "$(es_status /_security/_authenticate "company-logs-writer:$LOGS_WRITER_PASSWORD")" == "200" ]]; then
  log "user company-logs-writer: unchanged"
else
  es PUT /_security/user/company-logs-writer "$RENDERED" > /dev/null
  log "user company-logs-writer: updated"
fi

# 6. Kibana: data view "Company logs" and the saved searches.
log "waiting for Kibana at $KIBANA_URL"
for i in $(seq 1 90); do
  if curl -fsS -u "elastic:$ELASTIC_PASSWORD" "$KIBANA_URL/api/status" 2>/dev/null | grep -q '"overall":{"level":"available"'; then
    break
  fi
  if (( i == 90 )); then echo "Kibana did not become available" >&2; exit 1; fi
  sleep 5
done

out="$(mktemp)"
status="$(curl -sS -o "$out" -w '%{http_code}' -u "elastic:$ELASTIC_PASSWORD" -X POST \
  "$KIBANA_URL/api/saved_objects/_import?overwrite=true" -H 'kbn-xsrf: company-elastic-setup' \
  -F "file=@$DIR/kibana/saved-objects.ndjson")"
if (( status >= 400 )) || ! grep -q '"success":true' "$out"; then
  echo "Kibana saved objects import failed (HTTP $status): $(cat "$out")" >&2
  exit 1
fi
log "Kibana saved objects: imported ($(grep -o '"successCount":[0-9]*' "$out" | cut -d: -f2) objects, overwrite)"
rm -f "$out"

log "done"
