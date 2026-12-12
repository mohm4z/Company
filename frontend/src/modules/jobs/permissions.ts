/**
 * Background jobs (docs/plans/BACKGROUND-JOBS-PLAN.md §11): every worker has `<Service>.Jobs.View` and `<Service>.Jobs.Manage`
 * (service in PascalCase: `Sales.Jobs.View`). React keeps no list of services: the overview (`GET /api/jobs/overview`)
 * says which ones the user sees, and the buttons follow each DTO's `actions`. Show/hide only; the workers enforce.
 */
export const jobsPermissions = {
  /** Any service's jobs: the menu entry and the routes (`*` matches one segment, see `matchesPermission`). */
  anyView: '*.Jobs.View',
  anyManage: '*.Jobs.Manage',
} as const;

/** View or Manage of any service opens the module (a worker's GETs accept either). */
export const anyJobsAccess = [jobsPermissions.anyView, jobsPermissions.anyManage] as const;
