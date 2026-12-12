import { useSearchParams } from 'react-router';
import type { JobRunState, JobTrigger, ListJobRunsParams } from '@shared/api/generated/jobs/model';
import { toUtcRange } from '../../shared/lib/dateRange';
import { RUN_STATES } from '../../shared/lib/runState';
import type { RunsFilterValues } from './components/RunsFilters';

const TRIGGERS: readonly string[] = ['Recurring', 'Manual', 'Scheduled', 'Requested', 'Retry'];
export const RUNS_PAGE_SIZE = 20;

/**
 * The runs filters and page, kept in the URL (`?tab=runs&states=Failed,Running&page=2`), so a filtered list can be
 * linked to and survives a reload. Unknown values in a hand-edited URL are ignored. Any filter change goes back to page 1.
 */
export function useRunsFilters() {
  const [params, setParams] = useSearchParams();

  const states = (params.get('states') ?? '')
    .split(',')
    .filter((s): s is JobRunState => (RUN_STATES as readonly string[]).includes(s));
  const trigger = params.get('trigger') ?? '';
  const values: RunsFilterValues = {
    definition: params.get('definition') ?? '',
    states,
    trigger: TRIGGERS.includes(trigger) ? (trigger as JobTrigger) : '',
    from: params.get('from') ?? '',
    to: params.get('to') ?? '',
  };
  const pageNumber = Number(params.get('page'));
  const page = Number.isInteger(pageNumber) && pageNumber > 0 ? pageNumber : 1;

  const write = (patch: Record<string, string>) =>
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(patch)) {
          if (value) next.set(key, value);
          else next.delete(key);
        }
        return next;
      },
      { replace: true },
    );

  const update = (patch: Partial<RunsFilterValues>) =>
    write({
      ...(patch.definition !== undefined && { definition: patch.definition }),
      ...(patch.states !== undefined && { states: patch.states.join(',') }),
      ...(patch.trigger !== undefined && { trigger: patch.trigger }),
      ...(patch.from !== undefined && { from: patch.from }),
      ...(patch.to !== undefined && { to: patch.to }),
      page: '',
    });

  const clear = () => write({ definition: '', states: '', trigger: '', from: '', to: '', page: '' });
  const setPage = (next: number) => write({ page: next > 1 ? String(next) : '' });

  const query: ListJobRunsParams = {
    page,
    pageSize: RUNS_PAGE_SIZE,
    definitionId: values.definition || undefined,
    state: states.length > 0 ? states : undefined,
    trigger: values.trigger || undefined,
    ...toUtcRange(values.from, values.to),
  };

  const isFiltered = Boolean(values.definition || states.length || values.trigger || values.from || values.to);
  return { values, page, query, update, clear, setPage, isFiltered };
}
