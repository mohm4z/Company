import { useTranslation } from 'react-i18next';
import { EmptyState, LoadError, Pagination, type SelectOption } from '@shared/ui';
import { useJobLabels } from '../../shared/lib/useJobLabels';
import { useDefinitionsQuery, useRunsQuery } from './api/useServiceJobsQueries';
import { RunsFilters } from './components/RunsFilters';
import { RunsTable } from './components/RunsTable';
import { RUNS_PAGE_SIZE, useRunsFilters } from './useRunsFilters';

/** Runs tab: filters (job, states, trigger, days), the table and paging, refreshed every 5 s while visible. */
export function RunsTab({ service }: { service: string }) {
  const { t } = useTranslation('jobs');
  const labels = useJobLabels();
  const filters = useRunsFilters();
  const runsQuery = useRunsQuery(service, filters.query);
  // Shares the definitions tab's cache: the job names for the filter.
  const definitionsQuery = useDefinitionsQuery(service);
  const definitionOptions: SelectOption[] = (definitionsQuery.data ?? []).map((d) => ({ value: d.id, label: labels.name(d) }));
  const data = runsQuery.data;

  return (
    <>
      <RunsFilters values={filters.values} definitionOptions={definitionOptions} canClear={filters.isFiltered} onChange={filters.update} onClear={filters.clear} />
      {runsQuery.isError && !data ? (
        <LoadError error={runsQuery.error} title={t('runs.loadFailed')} onRetry={() => void runsQuery.refetch()} />
      ) : (
        <>
          <RunsTable
            service={service}
            runs={data?.items}
            isLoading={runsQuery.isPending}
            empty={<EmptyState title={filters.isFiltered ? t('runs.noMatches') : t('runs.empty')} />}
          />
          {data && data.totalCount > 0 && (
            <Pagination page={filters.page} pageSize={RUNS_PAGE_SIZE} totalCount={data.totalCount} onPageChange={filters.setPage} />
          )}
        </>
      )}
    </>
  );
}
