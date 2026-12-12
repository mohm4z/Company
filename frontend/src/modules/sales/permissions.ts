/** Same strings as the backend (`<Module>.<Resource>.<Action>`). Show/hide only; the API enforces. */
export const salesPermissions = {
  customers: {
    view: 'Sales.Customers.View',
    manage: 'Sales.Customers.Manage',
  },
  /** Background jobs of Sales (Sales.Worker, docs/plans/BACKGROUND-JOBS-PLAN.md §11); the Jobs module (J7) uses them. */
  jobs: {
    view: 'Sales.Jobs.View',
    manage: 'Sales.Jobs.Manage',
  },
  /** Audit service: the "History" link of a customer opens the audit module's history screen (a link, not an import). */
  audit: {
    recordsView: 'Audit.Records.View',
  },
} as const;
