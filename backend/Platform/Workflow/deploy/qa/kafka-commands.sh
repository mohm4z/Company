#!/usr/bin/env bash
# Sends a command to Workflow over Kafka, as a client system does (topic workflow.commands.v1), on a cluster whose
# Kafka is Strimzi's. It makes a KafkaUser of its own, qa-workflow-client, that may only write that topic, and a pod
# with Kafka's own console producer; the user's password goes from its Secret into the pod, nobody types it.
#   kafka-commands.sh start  <business-key> [definition-key]     StartCase
#   kafka-commands.sh cancel <business-key> [definition-key]     CancelCase of the open case of that business key
#   kafka-commands.sh down                                       delete the pod and the user
# The answer is in the service: the case (GET /v1/cases), or a CommandRejected event on workflow.cases.v1.
# The commands name the client "qa": the service applies them only when that client is registered
# (Workflow__Clients__qa__MayActForPeople in the release's values) and owns the definition (its owner is "qa").
set -euo pipefail
export MSYS_NO_PATHCONV=1   # Git Bash on Windows: keep the pod's /paths as they are
K=${KUBECTL:-kubectl}
NS=${KAFKA_NS:-kafka}
CLUSTER=${KAFKA_CLUSTER:-company-kafka}
USER_NAME=qa-workflow-client
POD=qa-kafka-client
TOPIC=workflow.commands.v1

up() {
  "$K" apply -n "$NS" -f - >/dev/null <<EOF
apiVersion: kafka.strimzi.io/v1
kind: KafkaUser
metadata:
  name: $USER_NAME
  labels: { strimzi.io/cluster: $CLUSTER }
spec:
  authentication: { type: scram-sha-512 }
  authorization:
    type: simple
    acls:
      - resource: { type: topic, name: $TOPIC, patternType: literal }
        operations: [Write, Describe]
EOF
  "$K" -n "$NS" wait "kafkauser/$USER_NAME" --for=condition=Ready --timeout=120s >/dev/null
  if [ "$("$K" -n "$NS" get pod "$POD" -o jsonpath='{.status.phase}' 2>/dev/null)" = Running ]; then return; fi
  "$K" -n "$NS" delete pod "$POD" --ignore-not-found >/dev/null
  local image
  image=$("$K" -n "$NS" get pods -l "strimzi.io/cluster=$CLUSTER,strimzi.io/kind=Kafka" -o jsonpath='{.items[0].spec.containers[0].image}')
  "$K" apply -n "$NS" -f - >/dev/null <<EOF
apiVersion: v1
kind: Pod
metadata:
  name: $POD
  labels: { app.kubernetes.io/name: $POD, company/purpose: automated-tests }
spec:
  restartPolicy: Never
  containers:
    - name: kafka
      image: $image
      imagePullPolicy: IfNotPresent
      command: ["sleep", "3600"]
      env:
        - { name: KAFKA_PASSWORD, valueFrom: { secretKeyRef: { name: $USER_NAME, key: password } } }
      volumeMounts:
        - { name: ca, mountPath: /ca, readOnly: true }
  volumes:
    - name: ca
      secret: { secretName: $CLUSTER-cluster-ca-cert, items: [ { key: ca.crt, path: ca.crt } ] }
EOF
  "$K" -n "$NS" wait "pod/$POD" --for=condition=Ready --timeout=180s >/dev/null
}

# One record: headers message-id and event-type, the key, the JSON value. Ids are made in the pod.
send() {
  local type=$1 key=$2 bk=$3
  "$K" -n "$NS" exec "$POD" -- sh -c '
    type=$1; key=$2; bk=$3; cluster=$4; user=$5; topic=$6
    id() { cat /proc/sys/kernel/random/uuid; }
    umask 077
    cat > /tmp/client.properties <<P
security.protocol=SASL_SSL
sasl.mechanism=SCRAM-SHA-512
ssl.truststore.type=PEM
ssl.truststore.location=/ca/ca.crt
sasl.jaas.config=org.apache.kafka.common.security.scram.ScramLoginModule required username="$user" password="$KAFKA_PASSWORD";
P
    head="\"commandId\":\"$(id)\",\"client\":\"qa\",\"commandKey\":\"$key|$bk\""
    case $type in
      StartCase)  body="{$head,\"definitionKey\":\"$key\",\"businessKey\":\"$bk\",\"scope\":null,\"version\":null,\"variablesJson\":\"{}\",\"actingUserId\":null}" ;;
      CancelCase) body="{$head,\"caseId\":null,\"definitionKey\":\"$key\",\"businessKey\":\"$bk\",\"scope\":null,\"reason\":\"sent over Kafka by the test\",\"actingUserId\":null}" ;;
    esac
    printf "message-id:%s,event-type:%s\t%s\t%s\n" "$(id)" "$type" "$key|$bk" "$body" \
      | /opt/kafka/bin/kafka-console-producer.sh --bootstrap-server "$cluster-kafka-bootstrap:9093" --topic "$topic" \
          --producer.config /tmp/client.properties --property parse.headers=true --property parse.key=true 2>&1 \
      | grep -v -i -E "deprecated|^$" || true
    echo "sent $type $key|$bk"
  ' sh "$type" "$key" "$bk" "$CLUSTER" "$USER_NAME" "$TOPIC"
}

case ${1:-} in
  start)  up; send StartCase "${3:-qa.settlement}" "${2:?business key}" ;;
  cancel) up; send CancelCase "${3:-qa.settlement}" "${2:?business key}" ;;
  down)   "$K" -n "$NS" delete pod "$POD" --ignore-not-found; "$K" -n "$NS" delete kafkauser "$USER_NAME" --ignore-not-found ;;
  *)      sed -n '2,9p' "$0"; exit 1 ;;
esac
