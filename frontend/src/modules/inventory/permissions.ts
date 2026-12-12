/** Same strings as the backend (`Inventory.<Resource>.<Action>`). Show/hide only; the API enforces. */
export const inventoryPermissions = {
  warehouses: {
    view: 'Inventory.Warehouses.View',
    manage: 'Inventory.Warehouses.Manage',
  },
  /** Background jobs of Inventory (Inventory.Worker, docs/plans/BACKGROUND-JOBS-PLAN.md §11, J8); the Jobs module uses them. */
  jobs: {
    view: 'Inventory.Jobs.View',
    manage: 'Inventory.Jobs.Manage',
  },
  /** Audit service: the "History" link of a warehouse opens the audit module's history screen (a link, not an import). */
  audit: {
    recordsView: 'Audit.Records.View',
  },
} as const;
