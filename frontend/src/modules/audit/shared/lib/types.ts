/**
 * Shapes the module's shared components accept. They match the Audit API's DTOs structurally; module-shared code may
 * not import the generated client (.factory/rules-details/code/frontend.md §4), so features pass the generated objects in as these.
 */

/** One property of a data change. */
export interface AuditChange {
  property: string;
  oldValue?: string | null;
  newValue?: string | null;
}

/** Who did it: `User`, `System`, `Anonymous` (unknown user name) or `Unknown`. */
export interface AuditActor {
  type: string;
  userId?: string | null;
  name?: string | null;
}

/** A user offered by the "who" filter. */
export interface AuditUserOption {
  id: string;
  userName: string;
  displayName: string;
}
