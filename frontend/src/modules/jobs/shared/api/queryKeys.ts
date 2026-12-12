/**
 * Query key factory for the jobs module. Every key below `service(s)` belongs to one worker, so an action invalidates
 * only that worker's data: `queryClient.invalidateQueries({ queryKey: jobsKeys.service('sales') })`.
 */
export const jobsKeys = {
  all: ['jobs'] as const,
  /** GET /api/jobs/overview: the services the user can see, with their summary. */
  overview: () => [...jobsKeys.all, 'overview'] as const,
  service: (service: string) => [...jobsKeys.all, 'service', service] as const,
  definitions: (service: string) => [...jobsKeys.service(service), 'definitions'] as const,
  runs: (service: string) => [...jobsKeys.service(service), 'runs'] as const,
  runList: (service: string, filters: object) => [...jobsKeys.runs(service), 'list', filters] as const,
  run: (service: string, runId: string) => [...jobsKeys.runs(service), 'detail', runId] as const,
};
