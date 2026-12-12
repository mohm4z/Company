import { displayState, isFinalState, progressPercent } from './runState';

const now = new Date('2026-12-10T12:00:00Z').getTime();

describe('run state', () => {
  it('shows a Scheduled run whose time has passed as Due', () => {
    expect(displayState({ state: 'Scheduled', scheduledForUtc: '2026-12-10T11:59:00Z' }, now)).toBe('Due');
    expect(displayState({ state: 'Scheduled', scheduledForUtc: '2026-12-10T12:00:00Z' }, now)).toBe('Due');
  });

  it('keeps Scheduled for a future time and every other state as is', () => {
    expect(displayState({ state: 'Scheduled', scheduledForUtc: '2026-12-10T13:00:00Z' }, now)).toBe('Scheduled');
    expect(displayState({ state: 'Queued', scheduledForUtc: '2026-12-10T11:00:00Z' }, now)).toBe('Queued');
    expect(displayState({ state: 'Running', scheduledForUtc: null }, now)).toBe('Running');
  });

  it('knows the final states', () => {
    expect(['Succeeded', 'Skipped', 'Failed', 'Cancelled'].every((s) => isFinalState(s as never))).toBe(true);
    expect(['Scheduled', 'Queued', 'Running'].some((s) => isFinalState(s as never))).toBe(false);
    expect(isFinalState(undefined)).toBe(false);
  });

  it('gives a percentage only when the total is known', () => {
    expect(progressPercent({ done: 4000, total: 12000 })).toBe(33);
    expect(progressPercent({ done: 13000, total: 12000 })).toBe(100);
    expect(progressPercent({ done: 4000, total: null })).toBeNull();
    expect(progressPercent({ done: 0, total: 0 })).toBeNull();
    expect(progressPercent(null)).toBeNull();
  });
});
