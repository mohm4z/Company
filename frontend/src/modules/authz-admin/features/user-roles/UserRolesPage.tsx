import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import type { UserSummaryDto } from '@shared/api/generated/authz/model';
import { ErrorCodes, isApiError } from '@shared/api/problemDetails';
import { useDebounce } from '@shared/hooks/useDebounce';
import { EmptyState, ErrorAlert, Input, LoadError, Pagination } from '@shared/ui';
import { useRolesQuery } from '../roles';
import { useAccessUsersQuery, useAssignRoleMutation, useRemoveRoleMutation, useUserAccessQuery } from './api/useUserRolesApi';
import { AccessUsersTable } from './components/AccessUsersTable';
import { UserRolesDialog } from './components/UserRolesDialog';
import styles from './UserRolesPage.module.scss';

const PAGE_SIZE = 10;

/**
 * Assign and remove roles. `?search=` and `?withoutRoles=true` preset the filters (links from the users screen and the
 * overview). The change reaches every service within about a second.
 */
export function UserRolesPage() {
  const { t } = useTranslation('authz-admin');
  const [searchParams] = useSearchParams();
  const [search, setSearch] = useState(() => searchParams.get('search') ?? '');
  const [withoutRoles, setWithoutRoles] = useState(() => searchParams.get('withoutRoles') === 'true');
  const [page, setPage] = useState(1);
  const [managed, setManaged] = useState<UserSummaryDto | null>(null);
  const debouncedSearch = useDebounce(search.trim(), 300);

  const usersQuery = useAccessUsersQuery({ search: debouncedSearch || undefined, withoutRoles: withoutRoles || undefined, page, pageSize: PAGE_SIZE });
  const accessQuery = useUserAccessQuery(managed?.id ?? null);
  const rolesQuery = useRolesQuery();
  const assignMutation = useAssignRoleMutation();
  const removeMutation = useRemoveRoleMutation();

  const changeError = assignMutation.error ?? removeMutation.error;
  const changeFailure = (() => {
    if (!changeError) return undefined;
    if (isApiError(changeError) && changeError.isForbidden) return t('common:errors.forbiddenAction');
    if (isApiError(changeError) && changeError.codes.includes(ErrorCodes.Authorization.User.LastAdministrator)) return t('userRoles.lastAdministrator');
    return t('userRoles.actionFailed');
  })();
  const pendingRoleId = assignMutation.isPending ? assignMutation.variables?.roleId : removeMutation.isPending ? removeMutation.variables?.roleId : undefined;
  const data = usersQuery.data;

  const change = (kind: 'assign' | 'remove', roleId: string) => {
    if (!managed) return;
    assignMutation.reset();
    removeMutation.reset();
    (kind === 'assign' ? assignMutation : removeMutation).mutate({ userId: managed.id, roleId });
  };

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('userRoles.title')}</h1>
        <p className={styles.subtitle}>{t('userRoles.subtitle')}</p>
      </header>

      <div className={styles.filters}>
        <Input
          type="search"
          className={styles.search}
          value={search}
          placeholder={t('userRoles.searchPlaceholder')}
          aria-label={t('userRoles.searchLabel')}
          onChange={(event) => {
            setSearch(event.target.value);
            setPage(1);
          }}
        />
        <label className={styles.toggle}>
          <input
            type="checkbox"
            checked={withoutRoles}
            onChange={(event) => {
              setWithoutRoles(event.target.checked);
              setPage(1);
            }}
          />
          {t('userRoles.withoutRoles')}
        </label>
      </div>

      {usersQuery.isError ? (
        <LoadError error={usersQuery.error} title={t('userRoles.loadFailed')} onRetry={() => void usersQuery.refetch()} />
      ) : (
        <>
          <AccessUsersTable
            users={data?.items}
            isLoading={usersQuery.isPending}
            onManage={(user) => {
              assignMutation.reset();
              removeMutation.reset();
              setManaged(user);
            }}
            empty={
              withoutRoles && !debouncedSearch ? (
                <EmptyState title={t('userRoles.noWaiting')} />
              ) : debouncedSearch || withoutRoles ? (
                <EmptyState title={t('userRoles.noMatches')} />
              ) : (
                <EmptyState title={t('userRoles.emptyTitle')}>{t('userRoles.emptyBody')}</EmptyState>
              )
            }
          />
          {data && data.totalCount > 0 && (
            <Pagination page={data.page} pageSize={data.pageSize} totalCount={data.totalCount} onPageChange={setPage} />
          )}
        </>
      )}

      <UserRolesDialog
        userName={managed?.displayName ?? null}
        access={accessQuery.data}
        roles={rolesQuery.data}
        pendingRoleId={pendingRoleId}
        error={
          accessQuery.isError ? (
            <LoadError error={accessQuery.error} title={t('userRoles.loadFailed')} />
          ) : rolesQuery.isError ? (
            <LoadError error={rolesQuery.error} title={t('roles.loadFailed')} />
          ) : (
            changeFailure && <ErrorAlert error={changeError} title={changeFailure} />
          )
        }
        onAssign={(roleId) => change('assign', roleId)}
        onRemove={(roleId) => change('remove', roleId)}
        onClose={() => setManaged(null)}
      />
    </div>
  );
}
