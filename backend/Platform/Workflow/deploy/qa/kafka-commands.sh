#!/usr/bin/env bash
# Sends a command to Workflow over Kafka, as a client system does (topic workflow.commands.v1), and waits for what the
# service answered, on a cluster whose Kafka is Strimzi's. It makes a KafkaUser of its own, qa-workflow-client, that
# may write that topic and read the answers on workflow.cases.v1, and a pod with Kafka's own console tools; the user's
# password goes from its Secret into the pod, nobody types it.
#   kafka-commands.sh start     <business-key> [definition-key]   StartCase; expects CaseStarted
#   kafka-commands.sh cancel    <business-key> [definition-key]   CancelCase of the open case; expects CaseCancelled
#   kafka-commands.sh forbidden <business-key> [definition-key]   StartCase in the name of a client that is not
#                                                                 registered; expects CommandRejected
#   kafka-commands.sh selftest                                    checks how answers are read; needs no cluster
#   kafka-commands.sh down                                        delete the pod and the user
# A run says "sent" only when the producer wrote the record (a refused write or a broker that cannot be reached ends
# the run), and ends well only when the expected answer came before the deadline: a CommandRejected that carries the
# CommandId of the command, or the event of the case (its business key and definition, written after the send).
# Exit: 0 the expected answer · 1 another answer · 2 no answer in time · 3 the record was not written · 4 the answers
# could not be read.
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
ANSWERS=workflow.cases.v1
STRANGER=qa-stranger                   # a client name no release registers
WAIT_MS=${ANSWER_WAIT_MS:-30000}       # how long the answers topic may stay silent before the run gives up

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
      - resource: { type: topic, name: $ANSWERS, patternType: literal }
        operations: [Read, Describe]
      - resource: { type: group, name: $USER_NAME, patternType: prefix }
        operations: [Read]
EOF
  # The operator has to have seen this very version of the user: its rights may be newer than the last run's.
  local generation
  generation=$("$K" -n "$NS" get "kafkauser/$USER_NAME" -o jsonpath='{.metadata.generation}')
  "$K" -n "$NS" wait "kafkauser/$USER_NAME" --for=jsonpath='{.status.observedGeneration}'="$generation" --timeout=120s >/dev/null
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

# In the pod: one record (headers message-id and event-type, the key, the JSON value; ids are made in the pod), then
# the answers topic from its beginning. It prints "SENT <command id> <the moment before the send, ms>" or
# "SEND-FAILED" with what the producer said, then one line for each record of the answers topic:
# CreateTime:<ms> <tab> headers <tab> key <tab> value.
exchange() {
  "$K" -n "$NS" exec "$POD" -- sh -c '
    type=$1; key=$2; bk=$3; cluster=$4; user=$5; topic=$6; client=$7; answers=$8; wait_ms=$9
    id() { cat /proc/sys/kernel/random/uuid; }
    umask 077
    cat > /tmp/client.properties <<P
security.protocol=SASL_SSL
sasl.mechanism=SCRAM-SHA-512
ssl.truststore.type=PEM
ssl.truststore.location=/ca/ca.crt
sasl.jaas.config=org.apache.kafka.common.security.scram.ScramLoginModule required username="$user" password="$KAFKA_PASSWORD";
P
    # A broker that cannot be reached fails the send in seconds, not after the client has tried for minutes.
    { cat /tmp/client.properties; printf "max.block.ms=20000\ndelivery.timeout.ms=20000\nrequest.timeout.ms=10000\n"; } > /tmp/producer.properties
    command=$(id)
    head="\"commandId\":\"$command\",\"client\":\"$client\",\"commandKey\":\"$key|$bk\""
    case $type in
      StartCase)  body="{$head,\"definitionKey\":\"$key\",\"businessKey\":\"$bk\",\"scope\":null,\"version\":null,\"variablesJson\":\"{}\",\"actingUserId\":null}" ;;
      CancelCase) body="{$head,\"caseId\":null,\"definitionKey\":\"$key\",\"businessKey\":\"$bk\",\"scope\":null,\"reason\":\"sent over Kafka by the test\",\"actingUserId\":null}" ;;
    esac
    before=$(( $(date +%s) * 1000 - 5000 ))
    said=$(printf "message-id:%s,event-type:%s\t%s\t%s\n" "$(id)" "$type" "$key|$bk" "$body" \
      | /opt/kafka/bin/kafka-console-producer.sh --bootstrap-server "$cluster-kafka-bootstrap:9093" --topic "$topic" \
          --producer.config /tmp/producer.properties --sync --property parse.headers=true --property parse.key=true 2>&1)
    status=$?
    said=$(printf "%s\n" "$said" | grep -v -i -E "deprecated|^[> ]*$")
    if [ "$status" -ne 0 ] || printf "%s\n" "$said" | grep -q -i -E "error|exception|not authorized"; then
      echo "SEND-FAILED $status"
      printf "%s\n" "$said"
      exit 3
    fi
    echo "SENT $command $before"
    limit=""
    if command -v timeout >/dev/null 2>&1; then limit="timeout $(( wait_ms / 1000 + 120 ))"; fi
    $limit /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server "$cluster-kafka-bootstrap:9093" --topic "$answers" \
      --consumer.config /tmp/client.properties --group "$user-$command" --from-beginning --timeout-ms "$wait_ms" \
      --property print.timestamp=true --property print.headers=true --property print.key=true 2>/tmp/consumer.err
    grep -i -E "not authorized|AuthorizationException|AuthenticationException|SSLHandshakeException" /tmp/consumer.err | head -3 | sed "s/^/READ-FAILED /"
    exit 0
  ' sh "$1" "$2" "$3" "$CLUSTER" "$USER_NAME" "$TOPIC" "$4" "$ANSWERS" "$WAIT_MS"
}

# Reads what exchange prints and says in one line what became of the command:
#   send-failed · rejected <event> · applied <event> · read-failed · none <command id>
# A rejection is known by the CommandId; the event of a case by its type, business key and definition, and only when it
# was written after the send: an older case of the same business key is not an answer.
verdict() {
  awk -F'\t' -v event="$1" -v bk="$2" -v key="$3" '
    /^SEND-FAILED/ { failed = 1; print "send-failed"; next }
    failed         { print "  " $0 > "/dev/stderr"; next }
    /^SENT /       { split($0, sent, " "); id = sent[2]; before = sent[3] + 0; next }
    /^READ-FAILED/ { print "  " $0 > "/dev/stderr"; unread = 1; next }
    id == ""       { next }
    {
      split($1, stamp, ":")
      if (stamp[2] + 0 < before) next
      if (index($0, "event-type:CommandRejected") && index($0, "\"commandId\":\"" id "\"")) { print "rejected " $NF; done = 1; exit }
      if (index($0, "event-type:" event) && index($0, "\"businessKey\":\"" bk "\"") && index($0, "\"definitionKey\":\"" key "\"")) { print "applied " $NF; done = 1; exit }
    }
    END {
      if (done || failed) exit
      if (id == "") print "send-failed"; else if (unread) print "read-failed"; else print "none " id
    }'
}

# send <type> <definition-key> <business-key> <client> <event of the case> <expected: applied|rejected>
send() {
  local type=$1 key=$2 bk=$3 client=$4 event=$5 expected=$6 answer
  # The reader stops at the first answer, which ends the pod's side of the pipe: what the pipe returns says nothing.
  answer=$(exchange "$type" "$key" "$bk" "$client" | verdict "$event" "$bk" "$key") || true
  case $answer in
    "$expected "*) echo "sent $type $key|$bk as $client: $answer" ;;
    send-failed)   echo "$type $key|$bk: the record was not written to $TOPIC" >&2; return 3 ;;
    read-failed)   echo "$type $key|$bk: sent, but $ANSWERS could not be read" >&2; return 4 ;;
    none*)         echo "$type $key|$bk: sent, no answer on $ANSWERS in time (command ${answer#none })" >&2; return 2 ;;
    *)             echo "$type $key|$bk as $client: expected $expected, got $answer" >&2; return 1 ;;
  esac
}

# The reading of answers, on made-up output of the pod: no cluster is needed.
selftest() {
  local tab=$'\t' id=5b0c2f0e-1111-4222-8333-444455556666 failures=0
  local started="event-type:CaseStarted${tab}k${tab}{\"caseId\":\"c1\",\"definitionKey\":\"qa.settlement\",\"businessKey\":\"PR-1\"}"
  local refused="event-type:CommandRejected${tab}k${tab}{\"commandId\":\"$id\",\"codes\":[\"Workflow.Client.Unknown\"]}"
  local other="event-type:CommandRejected${tab}k${tab}{\"commandId\":\"00000000-0000-4000-8000-000000000000\",\"codes\":[\"x\"]}"
  check() {
    local name=$1 want=$2 got
    got=$(verdict CaseStarted PR-1 qa.settlement 2>/dev/null) || true
    case $got in
      "$want"*) echo "ok   $name" ;;
      *)        echo "FAIL $name: wanted $want, got ${got:-nothing}"; failures=$((failures + 1)) ;;
    esac
  }
  printf 'SEND-FAILED 1\norg.apache.kafka.common.errors.TopicAuthorizationException\n' | check "a refused write is not sent" send-failed
  printf '' | check "a pod that printed nothing is not sent" send-failed
  printf 'SENT %s 2000\nCreateTime:2500\t%s\n' "$id" "$started" | check "the event of the case is the answer" "applied "
  printf 'SENT %s 2000\nCreateTime:1500\t%s\n' "$id" "$started" | check "an older case of the same key is no answer" "none $id"
  printf 'SENT %s 2000\nCreateTime:2500\t%s\nCreateTime:2600\t%s\n' "$id" "$other" "$refused" | check "a rejection is known by its command id" "rejected "
  printf 'SENT %s 2000\nCreateTime:2500\t%s\n' "$id" "$other" | check "the rejection of another command is no answer" "none $id"
  printf 'SENT %s 2000\nREAD-FAILED not authorized to access group\n' "$id" | check "answers that cannot be read are said so" read-failed
  [ "$failures" -eq 0 ]
}

case ${1:-} in
  start)     up; send StartCase  "${3:-qa.settlement}" "${2:?business key}" qa CaseStarted applied ;;
  cancel)    up; send CancelCase "${3:-qa.settlement}" "${2:?business key}" qa CaseCancelled applied ;;
  forbidden) up; send StartCase  "${3:-qa.settlement}" "${2:?business key}" "$STRANGER" CaseStarted rejected ;;
  selftest)  selftest ;;
  down)      "$K" -n "$NS" delete pod "$POD" --ignore-not-found; "$K" -n "$NS" delete kafkauser "$USER_NAME" --ignore-not-found ;;
  *)         sed -n '2,16p' "$0"; exit 1 ;;
esac
