import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { UserDto } from '@shared/api/generated/identity/model';
import { fieldErrorsFor, hasFieldErrors } from '@shared/api/problemDetails';
import { Can, usePermissions } from '@shared/auth/permissions';
import { useDebounce } from '@shared/hooks/useDebounce';
import { Alert, Button, ConfirmDialog, EmptyState, ErrorAlert, Input, LoadError, Pagination, Select } from '@shared/ui';
import { identityAdminPermissions } from '../../permissions';
import {
  useCreateUserMutation,
  useResetPasswordMutation,
  useUpdateUserMutation,
  useUserStatusMutation,
  type UserStatusAction,
} from './api/useUserMutations';
import { useUsersQuery } from './api/useUsersQuery';
import { ResetPasswordDialog } from './components/ResetPasswordDialog';
import { UserFormDialog } from './components/UserFormDialog';
import { UsersTable } from './components/UsersTable';
import type { CreateUserFormValues } from './schema';
import styles from './UsersPage.module.scss';

const PAGE_SIZE = 10;
/** Owned by the Authorization admin screens; only used to offer a link there. */
const ASSIGN_ROLES_PERMISSION = 'Authorization.UserRoles.Manage';

type FormState = { mode: 'closed' } | { mode: 'create' } | { mode: 'edit'; user: UserDto };
type Notice = { kind: 'created'; user: UserDto } | { kind: 'reset'; user: UserDto } | null;

/** Users of the Identity service: list, search, create a local user, edit, disable/enable, reset password, unlock. */
export function UsersPage() {
  const { t, i18n } = useTranslation('identity-admin');
  const { has } = usePermissions();
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [page, setPage] = useState(1);
  const [form, setForm] = useState<FormState>({ mode: 'closed' });
  const [toReset, setToReset] = useState<UserDto | null>(null);
  const [toDisable, setToDisable] = useState<UserDto | null>(null);
  const [notice, setNotice] = useState<Notice>(null);
  const [now] = useState(() => Date.now());
  const debouncedSearch = useDebounce(search.trim(), 300);

  const usersQuery = useUsersQuery({ search: debouncedSearch || undefined, status: status || undefined, page, pageSize: PAGE_SIZE });
  const createMutation = useCreateUserMutation();
  const updateMutation = useUpdateUserMutation();
  const resetMutation = useResetPasswordMutation();
  const statusMutation = useUserStatusMutation();
  const saveMutation = form.mode === 'edit' ? updateMutation : createMutation;

  const openForm = (next: FormState) => {
    createMutation.reset();
    updateMutation.reset();
    setForm(next);
  };

  const handleSubmit = (values: CreateUserFormValues) => {
    if (form.mode === 'edit') {
      updateMutation.mutate(
        { id: form.user.id, request: { displayName: values.displayName, email: values.email, version: form.user.version } },
        { onSuccess: () => setForm({ mode: 'closed' }) },
      );
    } else {
      createMutation.mutate(values, {
        onSuccess: (user) => {
          setForm({ mode: 'closed' });
          setNotice({ kind: 'created', user });
        },
      });
    }
  };

  const handleStatusAction = (user: UserDto, action: UserStatusAction) => {
    setNotice(null);
    if (action === 'disable') {
      statusMutation.reset();
      setToDisable(user);
    } else {
      statusMutation.mutate({ id: user.id, action });
    }
  };

  const editedUser = form.mode === 'edit' ? form.user : undefined;
  const initialValues = useMemo(() => (editedUser ? { displayName: editedUser.displayName, email: editedUser.email } : undefined), [editedUser]);
  // Server errors in the catalog's words on the field the server names (the password policy on `initialPassword` or
  // `newPassword`); anything no field owns (a 403, a stale save, a 5xx) is shown above the form by `ErrorAlert`.
  const fieldErrors = useMemo(() => fieldErrorsFor(saveMutation.error, i18n.language), [saveMutation.error, i18n.language]);
  const resetFieldErrors = useMemo(() => fieldErrorsFor(resetMutation.error, i18n.language), [resetMutation.error, i18n.language]);
  const data = usersQuery.data;

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>{t('users.title')}</h1>
          <p className={styles.subtitle}>{t('users.subtitle')}</p>
        </div>
        <Can permission={identityAdminPermissions.users.manage}>
          <Button variant="primary" onClick={() => openForm({ mode: 'create' })}>
            {t('users.new')}
          </Button>
        </Can>
      </header>

      {notice?.kind === 'created' && (
        <Alert
          tone="success"
          title={t('users.created', { name: notice.user.displayName })}
          action={
            has(ASSIGN_ROLES_PERMISSION) && (
              <Link className={styles.link} to={`/authz-admin/user-roles?search=${encodeURIComponent(notice.user.userName)}`}>
                {t('users.assignRoles')}
              </Link>
            )
          }
        />
      )}
      {notice?.kind === 'reset' && <Alert tone="success" title={t('users.resetDone', { name: notice.user.displayName })} />}
      {statusMutation.isError && <ErrorAlert error={statusMutation.error} title={t('users.actionFailed')} />}

      <div className={styles.filters}>
        <Input
          type="search"
          className={styles.search}
          value={search}
          placeholder={t('users.searchPlaceholder')}
          aria-label={t('users.searchLabel')}
          onChange={(event) => {
            setSearch(event.target.value);
            setPage(1);
          }}
        />
        <Select
          aria-label={t('users.statusFilter')}
          className={styles.status}
          value={status}
          placeholder={t('users.statusAll')}
          options={[
            { value: 'Active', label: t('users.status.Active') },
            { value: 'Disabled', label: t('users.status.Disabled') },
          ]}
          onChange={(event) => {
            setStatus(event.target.value);
            setPage(1);
          }}
        />
      </div>

      {usersQuery.isError ? (
        <LoadError error={usersQuery.error} title={t('users.loadFailed')} onRetry={() => void usersQuery.refetch()} />
      ) : (
        <>
          <UsersTable
            users={data?.items}
            isLoading={usersQuery.isPending}
            now={now}
            onEdit={(user) => openForm({ mode: 'edit', user })}
            onResetPassword={(user) => {
              resetMutation.reset();
              setNotice(null);
              setToReset(user);
            }}
            onStatusAction={handleStatusAction}
            empty={debouncedSearch || status ? <EmptyState title={t('users.noMatches')} /> : <EmptyState title={t('users.emptyTitle')} />}
          />
          {data && data.totalCount > 0 && (
            <Pagination page={data.page} pageSize={data.pageSize} totalCount={data.totalCount} onPageChange={setPage} />
          )}
        </>
      )}

      <UserFormDialog
        open={form.mode !== 'closed'}
        mode={form.mode === 'edit' ? 'edit' : 'create'}
        initialValues={initialValues}
        isPending={saveMutation.isPending}
        fieldErrors={fieldErrors}
        formError={saveMutation.isError && !hasFieldErrors(fieldErrors) ? <ErrorAlert error={saveMutation.error} title={t('users.saveFailed')} /> : undefined}
        onSubmit={handleSubmit}
        onClose={() => setForm({ mode: 'closed' })}
      />

      <ResetPasswordDialog
        userName={toReset?.displayName ?? null}
        isPending={resetMutation.isPending}
        fieldErrors={resetFieldErrors}
        formError={
          resetMutation.isError && !hasFieldErrors(resetFieldErrors) ? <ErrorAlert error={resetMutation.error} title={t('users.saveFailed')} /> : undefined
        }
        onSubmit={({ newPassword }) => {
          if (!toReset) return;
          const user = toReset;
          resetMutation.mutate(
            { id: user.id, newPassword },
            {
              onSuccess: () => {
                setToReset(null);
                setNotice({ kind: 'reset', user });
              },
            },
          );
        }}
        onClose={() => setToReset(null)}
      />

      <ConfirmDialog
        open={toDisable !== null}
        title={t('users.disableTitle')}
        tone="danger"
        confirmLabel={t('users.disable')}
        isPending={statusMutation.isPending}
        error={statusMutation.isError ? <ErrorAlert error={statusMutation.error} title={t('users.actionFailed')} /> : undefined}
        onConfirm={() => toDisable && statusMutation.mutate({ id: toDisable.id, action: 'disable' }, { onSuccess: () => setToDisable(null) })}
        onCancel={() => setToDisable(null)}
      >
        <p>{t('users.disableBody', { name: toDisable?.displayName ?? '', userName: toDisable?.userName ?? '' })}</p>
      </ConfirmDialog>
    </div>
  );
}
