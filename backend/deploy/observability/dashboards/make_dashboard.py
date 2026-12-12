import json, sys
# Writes company-services.json (the Grafana dashboard, round-3 A-08):  python make_dashboard.py company-services.json
out = sys.argv[1]
S = 'service=~"$service"'
RI = '$__rate_interval'
panels = []
y = 0
pid = 1
def row(title):
    global y, pid
    panels.append({"type": "row", "title": title, "id": pid, "collapsed": False, "gridPos": {"h": 1, "w": 24, "x": 0, "y": y}})
    pid += 1; y += 1
def ts(title, targets, unit="short", w=8, x=0, desc=""):
    global pid
    panels.append({
        "type": "timeseries", "title": title, "id": pid, "description": desc,
        "datasource": {"type": "prometheus", "uid": "${datasource}"},
        "gridPos": {"h": 8, "w": w, "x": x, "y": y},
        "fieldConfig": {"defaults": {"unit": unit, "custom": {"fillOpacity": 10, "lineWidth": 1}}, "overrides": []},
        "options": {"legend": {"displayMode": "table", "placement": "bottom", "calcs": ["lastNotNull", "max"]}, "tooltip": {"mode": "multi"}},
        "targets": [{"refId": chr(65 + i), "expr": e, "legendFormat": l, "datasource": {"type": "prometheus", "uid": "${datasource}"}} for i, (e, l) in enumerate(targets)],
    })
    pid += 1
def nextrow():
    global y
    y += 8

row("Requests")
ts("Requests / s by route", [(f'sum by (service, http_route) (rate(http_server_request_duration_seconds_count{{{S}}}[{RI}]))', "{{service}} {{http_route}}")], "reqps", desc="ASP.NET Core http.server.request.duration, per route template.")
ts("Latency p95 by route", [(f'histogram_quantile(0.95, sum by (le, service, http_route) (rate(http_server_request_duration_seconds_bucket{{{S}}}[{RI}])))', "{{service}} {{http_route}}")], "s", x=8)
ts("Errors (5xx) / s by route", [(f'sum by (service, http_route) (rate(http_server_request_duration_seconds_count{{{S}, http_response_status_code=~"5.."}}[{RI}]))', "{{service}} {{http_route}}"),
                                  (f'sum by (service) (rate(http_server_request_duration_seconds_count{{{S}, http_response_status_code=~"4.."}}[{RI}]))', "{{service}} 4xx (all routes)")], "reqps", x=16)
nextrow()
row("Runtime")
ts("CPU (cores)", [(f'sum by (service, pod) (rate(dotnet_process_cpu_time_seconds_total{{{S}}}[{RI}]))', "{{service}} {{pod}}")], "short", w=6)
ts("Working set", [(f'max by (service, pod) (dotnet_process_memory_working_set_bytes{{{S}}})', "{{service}} {{pod}}")], "bytes", w=6, x=6)
ts("GC heap after last collection", [(f'sum by (service, pod) (dotnet_gc_last_collection_heap_size_bytes{{{S}}})', "{{service}} {{pod}}")], "bytes", w=6, x=12)
ts("Thread pool queue", [(f'max by (service, pod) (dotnet_thread_pool_queue_length{{{S}}})', "{{service}} {{pod}}"),
                         (f'sum by (service, pod) (rate(dotnet_exceptions_total{{{S}}}[{RI}]))', "{{service}} {{pod}} exceptions/s")], "short", w=6, x=18)
nextrow()
row("Oracle connection pool")
ts("Pool connections", [(f'max by (service, pod) (odp_number_of_active_connections{{{S}}})', "{{service}} {{pod}} in use"),
                        (f'max by (service, pod) (odp_number_of_free_connections{{{S}}})', "{{service}} {{pod}} free"),
                        (f'max by (service, pod) (company_db_pool_max_size{{{S}}})', "{{service}} {{pod}} max")], "short", w=12,
   desc="ODP.NET odp.* gauges and the connection string's Max Pool Size.")
ts("Pool in use (ratio of max)", [(f'max by (service, pod) (odp_number_of_active_connections{{{S}}}) / max by (service, pod) (company_db_pool_max_size{{{S}}})', "{{service}} {{pod}}")], "percentunit", w=12, x=12)
nextrow()
row("Messaging")
ts("Outbox backlog", [(f'max by (service, outbox) (company_outbox_pending{{{S}}})', "{{service}} {{outbox}}")], "short", desc="Rows not sent to Kafka yet. Alert: OutboxBacklogGrowing.")
ts("Oldest unsent outbox row", [(f'max by (service, outbox) (company_outbox_oldest_pending_age_seconds{{{S}}})', "{{service}} {{outbox}}")], "s", x=8, desc="Alert: OutboxStuck above 5 min.")
ts("Kafka consumer lag", [(f'sum by (service, consumer_group, topic) (max by (service, consumer_group, topic, partition) (company_kafka_consumer_lag{{{S}}}))', "{{consumer_group}} {{topic}}")], "short", x=16,
   desc="Messages after each group's committed offset, summed over partitions. Alert: KafkaConsumerLagGrowing.")
nextrow()
row("Caches")
ts("Permission cache age", [(f'max by (service) (company_permission_cache_age_seconds{{{S}}})', "{{service}}")], "s", w=12,
   desc="Since the permission snapshots were last confirmed up to date. Alert: PermissionCacheStale.")
ts("Cache hit ratio", [(f'sum by (service) (rate(fusioncache_cache_hit_total{{{S}}}[{RI}])) / (sum by (service) (rate(fusioncache_cache_hit_total{{{S}}}[{RI}])) + sum by (service) (rate(fusioncache_cache_miss_total{{{S}}}[{RI}])))', "{{service}}")], "percentunit", w=12, x=12,
   desc="FusionCache hits / (hits + misses), memory and Redis together.")
nextrow()
row("Background jobs")
ts("Finished attempts (last hour)", [(f'sum by (service, definition, outcome) (increase(company_jobs_runs_total{{{S}}}[1h]))', "{{definition}} {{outcome}}")], "short",
   desc="Job attempts by outcome (succeeded, skipped, failed, timeout, cancelled). Alert: JobNotSucceeding.")
ts("Attempt duration p95 (last hour)", [(f'histogram_quantile(0.95, sum by (le, service, definition) (rate(company_jobs_run_duration_seconds_bucket{{{S}}}[1h])))', "{{definition}}")], "s", x=8)
ts("Queued, failed and job servers", [(f'max by (service) (company_jobs_queued{{{S}}})', "{{service}} queued"),
                                      (f'max by (service) (company_jobs_failed_current{{{S}}})', "{{service}} failed (no retry left)"),
                                      (f'max by (service) (company_jobs_servers{{{S}}})', "{{service}} servers")], "short", x=16,
   desc="Hangfire's numbers for the service's schema, read by every pod. Alerts: JobRunsFailed, JobServerMissing.")
nextrow()
row("Integration")
FAIL = 'outcome=~"Unavailable|Timeout|Forbidden|NotConfigured"'
ts("Integration calls / s by outcome", [(f'sum by (connection, operation, outcome) (rate(integration_calls_total{{{S}}}[{RI}]))', "{{connection}} {{operation}} {{outcome}}")], "reqps",
   desc="Sync, async attempts and inbound queries (integration_calls_total). Rejected and Invalid are answers; the failures are Unavailable, Timeout, Forbidden and NotConfigured.")
ts("Integration failure ratio", [(f'sum by (connection, operation) (rate(integration_calls_total{{{S}, {FAIL}}}[{RI}])) / sum by (connection, operation) (rate(integration_calls_total{{{S}}}[{RI}]))', "{{connection}} {{operation}}")], "percentunit", x=8,
   desc="Alert: IntegrationCallFailureRate above 20% for 10 min.")
ts("Integration call duration p95", [(f'histogram_quantile(0.95, sum by (le, connection, operation) (rate(integration_call_duration_seconds_bucket{{{S}}}[{RI}])))', "{{connection}} {{operation}}")], "s", x=16)
nextrow()
# The scrape sets `pod` (Kubernetes: the ServiceMonitor; locally `pod: local`), so BB.Grpc's own `pod` attribute arrives as
# `exported_pod`; label_replace prefers it. In Kubernetes both are the same pod.
GRPC = f'label_replace(sum by (service, pod, exported_pod) (rate(grpc_server_calls_total{{{S}}}[{RI}])), "pod", "$1", "exported_pod", "(.+)")'
ts("gRPC calls / s per answering pod", [(f'sum by (service, pod) ({GRPC})', "{{service}} {{pod}}")], "reqps",
   desc="grpc_server_calls_total per pod of each gRPC target: callers balance per call over every ready pod (docs/plans/INTEGRATION-PLAN.md §5.3), so the lines of one service should be close. Alert: GrpcPodImbalance (a pod above twice its peers' average for 15 min).")
ts("Circuit state", [(f'max by (connection, operation) (integration_circuit_state{{{S}}})', "{{connection}} {{operation}}")], "short", x=8,
   desc="Worst pod per (connection, operation): 0 closed, 1 open, 2 half-open, 3 isolated. Alert: IntegrationCircuitOpen (open for 5 min).")
ts("Async requests and inbound failures", [(f'max by (operation, state) (integration_async_pending{{{S}}})', "{{operation}} {{state}}"),
                                           (f'max by (service) (integration_inbound_failed_current{{{S}}})', "inbound Failed")], "short", x=16,
   desc="Counted by Integration.Worker every 30 s. Alerts: IntegrationAsyncRequestsFailed, IntegrationInboundFailed.")
nextrow()

dashboard = {
    "uid": "company-services",
    "title": "Company services",
    "description": "Requests, runtime, Oracle pool, outbox, Kafka lag, caches, background jobs and integration per service (round-3 A-08, docs/reference/METRICS.md). Generated; edit the generator, not this file.",
    "tags": ["company"],
    "schemaVersion": 39,
    "version": 1,
    "editable": True,
    "time": {"from": "now-1h", "to": "now"},
    "refresh": "30s",
    "templating": {"list": [
        {"name": "datasource", "type": "datasource", "query": "prometheus", "label": "Data source", "current": {}, "hide": 0},
        {"name": "service", "type": "query", "label": "Service", "datasource": {"type": "prometheus", "uid": "${datasource}"},
         "query": {"query": "label_values(target_info, service)", "refId": "service"}, "definition": "label_values(target_info, service)",
         "multi": True, "includeAll": True, "allValue": ".*", "refresh": 2, "sort": 1, "current": {"selected": True, "text": ["All"], "value": ["$__all"]}, "hide": 0},
    ]},
    "annotations": {"list": []},
    "panels": panels,
}
with open(out, "w", encoding="utf-8", newline="\n") as f:
    json.dump(dashboard, f, indent=2)
    f.write("\n")
print(len(panels), "panels")
