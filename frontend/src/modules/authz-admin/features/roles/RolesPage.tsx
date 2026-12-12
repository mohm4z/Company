import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { RoleDto } from '@shared/api/generated/authz/model';
import { fieldErrorsFor, hasFieldErrors } from '@shared/api/problemDetails';
import { Can, usePermissions } from '@shared/auth/permissions';
import { Alert, Button, ConfirmDialog, EmptyState, ErrorAlert, LoadError } from '@shared/ui';
import { authzAdminPermissions } from '../../permissions';
import { useCatalogQuery } from '../permissions-catalog';
import { useCreateRoleMutation, useDeleteRoleMutation, useRolesQuery, useRoleUsersQuery, useUpdateRoleMutation } from './api/useRolesApi';
import { RoleFormDialog } from './components/RoleFormDialog';
import { RolesTable } from './components/RolesTable';
import { RoleUsersDialog } from './components/RoleUsersDialog';
import type { RoleFormValues } from './schema';
import styles from './RolesPage.module.scss';

type FormState = { mode: 'closed' } | { mode: 'create' } | { mode: 'edit' | 'view'; role: RoleDto };

/** Roles: list, create/edit with permissions picked per service, delete, see who holds a role. System roles are read-only. */
export function RolesPage() {
  const { t, i18n } = useTranslation('authz-admin');
  const { has } = usePermissions();
  const canManage = has(authzAdminPermissions.roles.manage);
  const [form, setForm] = useState<FormState>({ mode: 'closed' });
  const [usersOf, setUsersOf] = useState<RoleDto | null>(null);
  const [toDelete, setToDelete] = useState<RoleDto | null>(null);

  const rolesQuery = useRolesQuery();
  // The catalog is read only when a role is opened (Catalog.View or Roles.Manage may read it).
  const catalogQuery = useCatalogQuery({ enabled: form.mode !== 'closed' });
  const roleUsersQuery = useRoleUsersQuery(usersOf?.id ?? null);
  const createMutation = useCreateRoleMutation();
  const updateMutation = useUpdateRoleMutation();
  const deleteMutation = useDeleteRoleMutation();
  const saveMutation = form.mode === 'edit' ? updateMutation : createMutation;

  const openForm = (next: FormState) => {
    createMutation.reset();
    updateMutation.reset();
    setForm(next);
  };

  const handleSubmit = (values: RoleFormValues) => {
    const request = { name: values.name, description: values.description || null, permissions: values.permissions };
    const onSuccess = () => setForm({ mode: 'closed' });
    if (form.mode === 'edit') updateMutation.mutate({ id: form.role.id, request: { ...request, version: form.role.version } }, { onSuccess });
    else createMutation.mutate(request, { onSuccess });
  };

  const openedRole = form.mode === 'edit' || form.mode === 'view' ? form.role : undefined;
  const initialValues = useMemo<RoleFormValues | undefined>(
    () => (openedRole ? { name: openedRole.name, description: openedRole.description ?? '', permissions: [...openedRole.permissions] } : undefined),
    [openedRole],
  );
  // Server errors in the catalog's words on their fields; one that no field owns (a system role is read-only), a 403 or a
  // stale save is shown above the form by `ErrorAlert`, which says why.
  const fieldErrors = useMemo(() => fieldErrorsFor(saveMutation.error, i18n.language), [saveMutation.error, i18n.language]);

  const title =
    form.mode === 'create' ? t('roles.createTitle') : form.mode === 'edit' ? t('roles.editTitle') : t('roles.viewTitle', { name: openedRole?.name ?? '' });

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>{t('roles.title')}</h1>
          <p className={styles.subtitle}>{t('roles.subtitle')}</p>
        </div>
        <Can permission={authzAdminPermissions.roles.manage}>
          <Button variant="primary" onClick={() => openForm({ mode: 'create' })}>
            {t('roles.new')}
          </Button>
        </Can>
      </header>

      {rolesQuery.isError ? (
        <LoadError error={rolesQuery.error} title={t('roles.loadFailed')} onRetry={() => void rolesQuery.refetch()} />
      ) : (
        <RolesTable
          roles={rolesQuery.data}
          isLoading={rolesQuery.isPending}
          empty={<EmptyState title={t('roles.emptyTitle')} />}
          onOpen={(role) => openForm({ mode: canManage && !role.isSystem ? 'edit' : 'view', role })}
          onShowUsers={setUsersOf}
          onDelete={(role) => {
            deleteMutation.reset();
            setToDelete(role);
          }}
        />
      )}

      <RoleFormDialog
        open={form.mode !== 'closed'}
        title={title}
        readOnly={form.mode === 'view'}
        initialValues={initialValues}
        catalog={catalogQuery.data}
        catalogFailed={catalogQuery.isError}
        isPending={saveMutation.isPending}
        fieldErrors={fieldErrors}
        formError={
          form.mode === 'view' && openedRole?.isSystem ? (
            <Alert tone="info" title={t('roles.systemHint')} />
          ) : saveMutation.isError && !hasFieldErrors(fieldErrors) ? (
            <ErrorAlert error={saveMutation.error} title={t('roles.saveFailed')} />
          ) : undefined
        }
        onSubmit={handleSubmit}
        onClose={() => setForm({ mode: 'closed' })}
      />

      <RoleUsersDialog
        roleName={usersOf?.name ?? null}
        users={roleUsersQuery.data}
        isLoading={roleUsersQuery.isPending}
        error={roleUsersQuery.isError ? <LoadError error={roleUsersQuery.error} title={t('roles.loadFailed')} /> : undefined}
        onClose={() => setUsersOf(null)}
      />

      <ConfirmDialog
        open={toDelete !== null}
        title={t('roles.deleteTitle')}
        tone="danger"
        confirmLabel={t('roles.delete')}
        isPending={deleteMutation.isPending}
        error={deleteMutation.isError ? <ErrorAlert error={deleteMutation.error} title={t('roles.deleteFailed')} /> : undefined}
        onConfirm={() => toDelete && deleteMutation.mutate(toDelete.id, { onSuccess: () => setToDelete(null) })}
        onCancel={() => setToDelete(null)}
      >
        <p>{t('roles.deleteBody', { name: toDelete?.name ?? '', count: toDelete?.userCount ?? 0 })}</p>
      </ConfirmDialog>
    </div>
  );
}
