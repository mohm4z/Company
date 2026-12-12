import type { JobDefinitionDto, JobRunDetailsDto, JobRunDto } from '@shared/api/generated/jobs/model';

/** Jobs API objects for tests (docs/plans/BACKGROUND-JOBS-PLAN.md §14, J5 DTOs). Override what a test needs. */

export const purgeDefinition = (overrides: Partial<JobDefinitionDto> = {}): JobDefinitionDto => ({
  id: 'sales.messaging.purge',
  name: 'Purge processed messages',
  nameAr: 'حذف الرسائل المعالجة',
  description: 'Deletes processed outbox and inbox messages.',
  descriptionAr: 'يحذف رسائل الصادر والوارد المعالجة.',
  kind: 'Recurring',
  cron: '0 2 * * *',
  timeZone: 'UTC',
  manualRun: true,
  allowConcurrent: false,
  retries: 3,
  timeoutSeconds: 3600,
  queue: 'default',
  paused: false,
  pausedBy: null,
  pausedAtUtc: null,
  nextRunAtUtc: '2026-12-11T02:00:00Z',
  lastRun: { runId: '81', state: 'Succeeded', createdAtUtc: '2026-12-10T02:00:00Z', finishedAtUtc: '2026-12-10T02:00:01Z' },
  inputFields: [
    { name: 'olderThanDays', type: 'integer', format: null, required: false, nullable: false, default: 7, minimum: 1, maximum: 3650, minLength: null, maxLength: null, allowedValues: null },
    { name: 'batchSize', type: 'integer', format: null, required: false, nullable: false, default: 1000, minimum: 1, maximum: 10000, minLength: null, maxLength: null, allowedValues: null },
  ],
  actions: { run: true, runAt: true, pause: true, resume: false },
  ...overrides,
});

export const historyPurgeDefinition = (overrides: Partial<JobDefinitionDto> = {}): JobDefinitionDto => ({
  ...purgeDefinition(),
  id: 'sales.jobs.history-purge',
  name: 'Purge job history',
  nameAr: 'حذف سجل المهام',
  description: 'Deletes old job runs.',
  descriptionAr: 'يحذف مرات التشغيل القديمة.',
  cron: '30 2 * * *',
  lastRun: null,
  nextRunAtUtc: '2026-12-11T02:30:00Z',
  inputFields: [],
  ...overrides,
});

export const run = (runId: string, overrides: Partial<JobRunDto> = {}): JobRunDto => ({
  runId,
  definitionId: 'sales.messaging.purge',
  definitionName: 'Purge processed messages',
  definitionNameAr: 'حذف الرسائل المعالجة',
  trigger: 'Manual',
  state: 'Succeeded',
  operationId: '7d1f5a52-1b3c-4c1e-9d0e-5f7a8b9c0d1e',
  requestedBy: 'b6f0c7a2-0000-4000-8000-000000000001',
  createdAtUtc: '2026-12-10T10:00:00Z',
  scheduledForUtc: null,
  startedAtUtc: '2026-12-10T10:00:01Z',
  finishedAtUtc: '2026-12-10T10:00:02Z',
  attempt: 1,
  progress: { step: 'inbox', done: 4000, total: 4000, atUtc: '2026-12-10T10:00:02Z' },
  errorId: null,
  errorMessage: null,
  ...overrides,
});

export const runDetails = (runId: string, overrides: Partial<JobRunDetailsDto> = {}): JobRunDetailsDto => ({
  ...run(runId),
  maxAttempts: 4,
  traceId: '4bf92f3577b34da6a3ce929d0e0e4736',
  serverName: 'worker-1:1234',
  input: { olderThanDays: 7, batchSize: 500 },
  updatedAtUtc: '2026-12-10T10:00:02Z',
  events: [
    { atUtc: '2026-12-10T10:00:00Z', state: 'Queued', attempt: 0, reason: 'Triggered by admin', errorId: null },
    { atUtc: '2026-12-10T10:00:01Z', state: 'Running', attempt: 1, reason: null, errorId: null },
    { atUtc: '2026-12-10T10:00:02Z', state: 'Succeeded', attempt: 1, reason: null, errorId: null },
  ],
  attempts: [{ attempt: 1, startedAtUtc: '2026-12-10T10:00:01Z', endedAtUtc: '2026-12-10T10:00:02Z', outcome: 'Succeeded', errorId: null, message: null }],
  actions: { retry: false, cancel: false },
  ...overrides,
});
