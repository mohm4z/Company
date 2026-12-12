import type { RunState } from './types';
import type { BadgeTone } from '@shared/ui';

/** A run in one of these states changes no more (until an operator retries it): its details stop polling. */
const FINAL_STATES: ReadonlySet<RunState> = new Set(['Succeeded', 'Skipped', 'Failed', 'Cancelled']);

export const isFinalState = (state: RunState | undefined) => state !== undefined && FINAL_STATES.has(state);

export const RUN_STATES: readonly RunState[] = ['Scheduled', 'Queued', 'Running', 'Succeeded', 'Skipped', 'Failed', 'Cancelled'];

/**
 * What the chip shows. `due`: a Scheduled run whose time has passed. The worker already reports those as Queued
 * (J5 state rule), but Hangfire's scheduler moves them a few seconds late and the page may hold an older answer, so the
 * screen never shows "scheduled" for a time in the past (J3/J5 notes).
 */
export type RunDisplayState = RunState | 'Due';

export function displayState(run: { state: RunState; scheduledForUtc: string | null }, now: number = Date.now()): RunDisplayState {
  if (run.state === 'Scheduled' && run.scheduledForUtc && new Date(run.scheduledForUtc).getTime() <= now) return 'Due';
  return run.state;
}

export const STATE_TONES: Record<RunDisplayState, BadgeTone> = {
  Scheduled: 'neutral',
  Due: 'info',
  Queued: 'info',
  Running: 'info',
  Succeeded: 'success',
  Skipped: 'neutral',
  Failed: 'danger',
  Cancelled: 'warning',
};

/** Progress as a share 0–100 when the total is known, else null (the screen shows a counter). */
export function progressPercent(progress: { done: number; total: number | null } | null): number | null {
  if (!progress || progress.total === null || progress.total <= 0) return null;
  return Math.min(100, Math.max(0, Math.round((progress.done / progress.total) * 100)));
}
