import { renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { matchesPermission, PermissionsProvider, usePermissions } from './permissions';

describe('permissions', () => {
  it('matches a pattern segment by segment', () => {
    expect(matchesPermission('*.Jobs.View', 'Sales.Jobs.View')).toBe(true);
    expect(matchesPermission('*.Jobs.View', 'Inventory.Jobs.View')).toBe(true);
    expect(matchesPermission('*.Jobs.View', 'Sales.Jobs.Manage')).toBe(false);
    expect(matchesPermission('*.View', 'Sales.Jobs.View')).toBe(false);
    expect(matchesPermission('Sales.Jobs.View', 'Sales.Jobs.View')).toBe(true);
  });

  it('allows a pattern rule when any permission matches it, and has() never matches patterns', () => {
    const wrapper = ({ children }: { children: ReactNode }) => <PermissionsProvider permissions={['Sales.Jobs.Manage']}>{children}</PermissionsProvider>;
    const { result } = renderHook(() => usePermissions(), { wrapper });
    expect(result.current.allows(['*.Jobs.View', '*.Jobs.Manage'])).toBe(true);
    expect(result.current.allows('*.Jobs.View')).toBe(false);
    expect(result.current.has('*.Jobs.Manage')).toBe(false);
  });
});
