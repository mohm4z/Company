import { screen, within } from '@testing-library/react';
import { i18n } from '@shared/i18n/config';
import { renderWithProviders } from '@test/render';
import { AuthContext, type AuthContextValue } from '../auth/useAuth';
import { ThemeProvider } from '../providers/ThemeProvider';
import { Sidebar } from './Sidebar';

const auth: AuthContextValue = {
  status: 'authenticated',
  user: { id: 'u-1', name: 'Admin', email: 'admin@company.local', permissions: [] },
  isAuthenticated: true,
  login: () => {},
  completeLogin: () => Promise.resolve(),
  logout: () => Promise.resolve(),
  retry: () => {},
};

function renderSidebar(permissions: string[]) {
  return renderWithProviders(
    <AuthContext value={auth}>
      <ThemeProvider>
        <Sidebar id="nav" />
      </ThemeProvider>
    </AuthContext>,
    { permissions },
  );
}

const adminPermissions = [
  'Authorization.Catalog.View',
  'Authorization.Roles.View',
  'Authorization.Roles.Manage',
  'Authorization.UserRoles.Manage',
  'Identity.Users.View',
  'Identity.Users.Manage',
  'Identity.Sessions.Manage',
  'Audit.Records.View',
  'Audit.SecurityEvents.View',
];

describe('Sidebar', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it('shows one Administration section with every admin module to an administrator', () => {
    renderSidebar(adminPermissions);

    const section = screen.getByRole('heading', { name: 'Administration' }).closest('section')!;
    const links = within(section)
      .getAllByRole('link')
      .map((link) => link.textContent);
    expect(links).toEqual([
      'Overview',
      'Roles',
      'User roles',
      'User permissions',
      'Permission catalog',
      'Users',
      'Sessions',
      'Audit log',
      'Security events',
    ]);
    expect(screen.getAllByRole('heading', { name: 'Administration' })).toHaveLength(1);
  });

  it('hides Administration from a user without admin permissions', () => {
    renderSidebar(['Sales.Customers.View', 'Inventory.Warehouses.Manage']);

    expect(screen.queryByRole('heading', { name: 'Administration' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Customers' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Warehouses' })).toBeInTheDocument();
  });

  it('shows only the admin screens the user may open', () => {
    renderSidebar(['Identity.Users.View']);

    const section = screen.getByRole('heading', { name: 'Administration' }).closest('section')!;
    expect(within(section).getAllByRole('link').map((link) => link.textContent)).toEqual(['Users']);
  });

  it('shows each audit screen only with its permission', () => {
    renderSidebar(['Audit.SecurityEvents.View']);

    const section = screen.getByRole('heading', { name: 'Administration' }).closest('section')!;
    expect(within(section).getAllByRole('link').map((link) => link.textContent)).toEqual(['Security events']);
    expect(screen.getByRole('link', { name: 'Security events' })).toHaveAttribute('href', '/audit/security-events');
  });

  it('shows Background jobs after Audit to a user with any service\'s jobs permission, and hides it otherwise', () => {
    const { unmount } = renderSidebar([...adminPermissions, 'Sales.Jobs.Manage']);
    const section = screen.getByRole('heading', { name: 'Administration' }).closest('section')!;
    expect(within(section).getAllByRole('link').map((link) => link.textContent).slice(-2)).toEqual(['Security events', 'Background jobs']);
    expect(screen.getByRole('link', { name: 'Background jobs' })).toHaveAttribute('href', '/jobs');
    unmount();

    renderSidebar(['Inventory.Jobs.View']);
    expect(screen.getByRole('link', { name: 'Background jobs' })).toBeInTheDocument();
  });

  it('is in Arabic by default language', async () => {
    await i18n.changeLanguage('ar');
    renderSidebar(adminPermissions);
    expect(screen.getByRole('heading', { name: 'الإدارة' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'أدوار المستخدمين' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'سجل التدقيق' })).toBeInTheDocument();
  });
});
