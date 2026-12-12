/**
 * Job screens refresh by polling (D16): every 5 s, and only while the tab is visible (React Query pauses
 * `refetchInterval` in a hidden tab when `refetchIntervalInBackground` is false). Realtime push is a later step (§15).
 */
export const POLL_INTERVAL_MS = 5000;

interface PolledQuery<TData> {
  state: { status: 'pending' | 'error' | 'success'; data: TData | undefined };
}

/**
 * The `refetchInterval` of a polled job query: {@link POLL_INTERVAL_MS}, but no polling while the query has failed and
 * has no data yet. React Query puts a query without data back to `pending` on every refetch, so polling it would
 * hide the load error behind skeletons for good (seen with the job worker down). The error's Retry button, a window
 * refocus or an action's invalidation fetches it again; once it has data, polling goes on through later failures.
 * `stop` ends polling for other reasons (a final run).
 */
export function pollInterval<TData>(query: PolledQuery<TData>, stop?: (data: TData | undefined) => boolean): number | false {
  if (query.state.status === 'error' && query.state.data === undefined) {
    return false;
  }
  return stop?.(query.state.data) ? false : POLL_INTERVAL_MS;
}
