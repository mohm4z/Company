import { createContext, use, type ReactNode } from 'react';

/**
 * Permission checks for show/hide only. The backend is the real authority: hiding a button
 * is UX, not security.
 *
 * Lives in shared (not app/auth) because features need <Can> and modules may not import app.
 * app/providers/AuthProvider fills the context with the current user's permissions.
 */

export type Permission = string;

/**
 * Who may open a page or see a sidebar entry: one permission, or several of which ANY is enough (e.g. View or Manage:
 * who may change customers may also list them, as the API allows). Not to be confused with `<Can>`, where several
 * permissions are ALL required.
 *
 * A `*` segment matches any one segment (`*.Jobs.View` = the jobs of any service), for screens that cover services
 * React does not list. `<Can>`, `has` and `hasAll` never match patterns.
 */
export type AnyOfPermissions = Permission | readonly Permission[];

/** `Sales.Jobs.View` matches `Sales.Jobs.View` and `*.Jobs.View`, not `*.View` (same number of segments). */
// eslint-disable-next-line react-refresh/only-export-components -- pure helper of the permission rules above
export function matchesPermission(rule: Permission, permission: Permission): boolean {
  if (!rule.includes('*')) return rule === permission;
  const ruleParts = rule.split('.');
  const parts = permission.split('.');
  return ruleParts.length === parts.length && ruleParts.every((part, index) => part === '*' || part === parts[index]);
}

const allowsOne = (permissions: ReadonlySet<Permission>, rule: Permission) =>
  rule.includes('*') ? [...permissions].some((p) => matchesPermission(rule, p)) : permissions.has(rule);

export interface PermissionsValue {
  permissions: ReadonlySet<Permission>;
}

const PermissionsContext = createContext<PermissionsValue>({ permissions: new Set() });

export function PermissionsProvider({ permissions, children }: { permissions: Iterable<Permission>; children: ReactNode }) {
  return <PermissionsContext value={{ permissions: new Set(permissions) }}>{children}</PermissionsContext>;
}

// eslint-disable-next-line react-refresh/only-export-components -- hook belongs with its provider
export function usePermissions() {
  const { permissions } = use(PermissionsContext);
  return {
    permissions,
    has: (permission: Permission) => permissions.has(permission),
    hasAll: (required: readonly Permission[]) => required.every((p) => permissions.has(p)),
    hasAny: (required: readonly Permission[]) => required.some((p) => permissions.has(p)),
    allows: (rule: AnyOfPermissions) =>
      typeof rule === 'string' ? allowsOne(permissions, rule) : rule.some((r) => allowsOne(permissions, r)),
  };
}

interface CanProps {
  /** One permission, or several that are ALL required. */
  permission: Permission | readonly Permission[];
  fallback?: ReactNode;
  children: ReactNode;
}

/** `<Can permission="Sales.Orders.Approve">…</Can>` */
export function Can({ permission, fallback = null, children }: CanProps) {
  const { hasAll } = usePermissions();
  const required = typeof permission === 'string' ? [permission] : permission;
  return <>{hasAll(required) ? children : fallback}</>;
}
