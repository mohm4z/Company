{{- define "platform-service.name" -}}
{{- required "values: service is required (e.g. sales-api)" .Values.service | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "platform-service.selectorLabels" -}}
app.kubernetes.io/name: {{ include "platform-service.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "platform-service.labels" -}}
{{ include "platform-service.selectorLabels" . }}
app.kubernetes.io/version: {{ (.Values.image.tag | default .Chart.AppVersion) | quote }}
app.kubernetes.io/part-of: company
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version }}
{{- end -}}

{{- define "platform-service.image" -}}
{{ required "values: image.repository is required" .Values.image.repository }}:{{ .Values.image.tag | default .Chart.AppVersion }}
{{- end -}}

{{/* Pod security for every container: the image's unprivileged user, nothing writable but /tmp. */}}
{{- define "platform-service.podSecurityContext" -}}
runAsNonRoot: true
runAsUser: {{ .Values.runAsUser }}
runAsGroup: {{ .Values.runAsUser }}
fsGroup: {{ .Values.runAsUser }}
seccompProfile:
  type: RuntimeDefault
{{- end -}}

{{- define "platform-service.containerSecurityContext" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
capabilities:
  drop: [ALL]
{{- end -}}

{{/* Settings shared by the service container and the migration Job. */}}
{{- define "platform-service.env" -}}
- name: ASPNETCORE_ENVIRONMENT
  value: {{ .Values.environment | quote }}
- name: ASPNETCORE_HTTP_PORTS
  value: {{ .Values.containerPort | quote }}
{{- if .Values.grpc.enabled }}
- name: Grpc__Port
  value: {{ .Values.grpc.port | quote }}
{{- end }}
{{- if .Values.kafka.enabled }}
- name: Kafka__BootstrapServers
  value: {{ .Values.kafka.bootstrapServers | quote }}
- name: Kafka__ClientId
  value: {{ include "platform-service.name" . | quote }}
- name: Kafka__SecurityProtocol
  value: SaslSsl
- name: Kafka__SaslMechanism
  value: ScramSha512
- name: Kafka__SaslUsername
  value: {{ required "values: kafka.user is required when kafka.enabled" .Values.kafka.user | quote }}
- name: Kafka__SaslPassword
  valueFrom:
    secretKeyRef:
      name: {{ .Values.kafka.user }}
      key: password
- name: Kafka__SslCaLocation
  value: /etc/kafka-ca/ca.crt
{{- end }}
{{- range $name, $value := .Values.env }}
- name: {{ $name }}
  value: {{ $value | quote }}
{{- end }}
{{- end -}}

{{- define "platform-service.envFrom" -}}
{{- range .Values.envFromSecrets }}
- secretRef:
    name: {{ . }}
{{- end }}
{{- end -}}

{{- define "platform-service.volumeMounts" -}}
- name: tmp
  mountPath: /tmp
{{- if .Values.kafka.enabled }}
- name: kafka-ca
  mountPath: /etc/kafka-ca
  readOnly: true
{{- end }}
{{- with .Values.volumeMounts }}
{{ toYaml . }}
{{- end }}
{{- end -}}

{{- define "platform-service.volumes" -}}
- name: tmp
  emptyDir: {}
{{- if .Values.kafka.enabled }}
- name: kafka-ca
  secret:
    secretName: {{ .Values.kafka.clusterCaSecret }}
    items:
      - key: ca.crt
        path: ca.crt
{{- end }}
{{- with .Values.volumes }}
{{ toYaml . }}
{{- end }}
{{- end -}}
