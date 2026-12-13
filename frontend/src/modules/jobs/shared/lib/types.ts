/**
 * Shapes the module's shared code accepts. They match the jobs API's DTOs structurally (the worker's
 * `JobManagementDtos`, J5); module-shared code may not import the generated client (.factory/rules-details/code/frontend.md §4), so the
 * features pass the generated objects in as these.
 */
export type RunState = 'Scheduled' | 'Queued' | 'Running' | 'Succeeded' | 'Skipped' | 'Failed' | 'Cancelled';
export type RunTrigger = 'Recurring' | 'Manual' | 'Scheduled' | 'Requested' | 'Retry';
export type DefinitionKind = 'OnDemand' | 'Recurring';

export interface RunProgress {
  step: string | null;
  done: number;
  total: number | null;
  atUtc: string;
}

/** A worker's `JobsSummaryDto`, as the overview returns it. */
export interface JobsSummary {
  service: string;
  running: number;
  queued: number;
  scheduled: number;
  failed: number;
  succeededLast24Hours: number;
  failedLast24Hours: number;
  servers: number;
  /** ISO 8601 UTC. */
  observedAtUtc: string;
}
