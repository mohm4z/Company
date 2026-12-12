import { describe, expect, it } from 'vitest';
import { POLL_INTERVAL_MS, pollInterval } from './polling';

const query = <T>(status: 'pending' | 'error' | 'success', data: T | undefined) => ({ state: { status, data } });

describe('pollInterval', () => {
  it('polls every 5 s while loading or loaded', () => {
    expect(pollInterval(query('pending', undefined))).toBe(POLL_INTERVAL_MS);
    expect(pollInterval(query('success', { id: 1 }))).toBe(POLL_INTERVAL_MS);
  });

  it('stops while the query failed with no data, so the load error stays on screen', () => {
    expect(pollInterval(query('error', undefined))).toBe(false);
  });

  it('keeps polling through a failure once there is data', () => {
    expect(pollInterval(query('error', { id: 1 }))).toBe(POLL_INTERVAL_MS);
  });

  it('stops when the caller says so', () => {
    expect(pollInterval(query('success', { final: true }), (d) => d?.final === true)).toBe(false);
    expect(pollInterval(query('success', { final: false }), (d) => d?.final === true)).toBe(POLL_INTERVAL_MS);
  });
});
