import type { RunState } from '../lib/types';
import { Badge } from '@shared/ui';
import { displayState, STATE_TONES } from '../lib/runState';
import { useJobLabels } from '../lib/useJobLabels';

export interface RunStateChipProps {
  state: RunState;
  /** A Scheduled run whose time has passed shows "Due". */
  scheduledForUtc?: string | null;
  /** For tests; defaults to the current time. */
  now?: number;
}

/** A run's state as a coloured chip. Presentational. */
export function RunStateChip({ state, scheduledForUtc = null, now }: RunStateChipProps) {
  const labels = useJobLabels();
  const shown = displayState({ state, scheduledForUtc }, now);
  return <Badge tone={STATE_TONES[shown]}>{labels.state(shown)}</Badge>;
}
