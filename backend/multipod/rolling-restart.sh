#!/usr/bin/env sh
# Rolling restart of docker-compose.multipod.yml deployments, one pod at a time, like `kubectl rollout restart`:
# stop the pod (SIGTERM, graceful), start it, wait until /health/ready answers, then the next pod.
# Usage, from backend/:   sh multipod/rolling-restart.sh web-bff notification-api inventory-api sales-api workflow-api
set -u
project=company-multipod
[ $# -gt 0 ] || set -- web-bff notification-api inventory-api sales-api workflow-api
ts() { date -u +%H:%M:%S; }
for service in "$@"; do
  for name in $(docker ps -a --filter "label=com.docker.compose.project=$project" \
                 --filter "label=com.docker.compose.service=$service" --format '{{.Names}}' | sort); do
    echo "$(ts) restart $name"
    docker restart -t 30 "$name" > /dev/null
    i=0
    until ip=$(docker inspect -f "{{with index .NetworkSettings.Networks \"$project\"}}{{.IPAddress}}{{end}}" "$name") \
          && [ -n "$ip" ] \
          && docker exec ${project}-nginx-1 wget -q -T 2 -O /dev/null "http://$ip:8080/health/ready" 2>/dev/null; do
      i=$((i + 1)); [ $i -gt 120 ] && { echo "$(ts) $name not ready after 60 s"; exit 1; }
      sleep 0.5
    done
    echo "$(ts) ready   $name ($ip)"
  done
done
