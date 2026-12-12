import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useDebounce } from '@shared/hooks/useDebounce';
import { Alert, Button, ConfirmDialog, EmptyState, ErrorAlert, LoadError } from '@shared/ui';
import {
  useRevokeAllSessionsMutation,
  useRevokeSessionMutation,
  useSessionsQuery,
  useSessionUserQuery,
  useSessionUsersQuery,
} from './api/useSessionsApi';
import { SessionsTable } from './components/SessionsTable';
import { UserPicker } from './components/UserPicker';
import styles from './SessionsPage.module.scss';

/** A user's sessions (`?userId=`): end one, or all. Without a user, pick one first. */
export function SessionsPage() {
  const { t } = useTranslation('identity-admin');
  const [searchParams, setSearchParams] = useSearchParams();
  const userId = searchParams.get('userId');
  const [search, setSearch] = useState('');
  const [confirmAll, setConfirmAll] = useState(false);
  const [revokedCount, setRevokedCount] = useState<number | null>(null);
  const debouncedSearch = useDebounce(search.trim(), 300);

  const usersQuery = useSessionUsersQuery({ search: debouncedSearch || undefined, page: 1, pageSize: 10 }, userId === null);
  const userQuery = useSessionUserQuery(userId);
  const sessionsQuery = useSessionsQuery(userId);
  const revokeMutation = useRevokeSessionMutation();
  const revokeAllMutation = useRevokeAllSessionsMutation();

  const pickUser = (id: string | null) => {
    revokeMutation.reset();
    revokeAllMutation.reset();
    setRevokedCount(null);
    setSearchParams(id ? { userId: id } : {});
  };

  const name = userQuery.data?.displayName ?? '';
  const hasOpenSession = sessionsQuery.data?.some((s) => s.status === 'valid') ?? false;

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>{t('sessions.title')}</h1>
          <p className={styles.subtitle}>{t('sessions.subtitle')}</p>
        </div>
      </header>

      {userId === null ? (
        usersQuery.isError ? (
          <LoadError error={usersQuery.error} title={t('sessions.usersLoadFailed')} onRetry={() => void usersQuery.refetch()} />
        ) : (
          <UserPicker
            search={search}
            onSearchChange={setSearch}
            users={usersQuery.data?.items}
            isLoading={usersQuery.isPending}
            empty={<EmptyState title={t('sessions.noUsers')} />}
            onPick={(user) => pickUser(user.id)}
          />
        )
      ) : (
        <section className={styles.user}>
          <div className={styles.userHeader}>
            <h2 className={styles.userTitle}>
              {t('sessions.selectedUser', { name })}{' '}
              {userQuery.data && (
                <bdi dir="ltr" className={styles.userName}>
                  {userQuery.data.userName}
                </bdi>
              )}
            </h2>
            <div className={styles.userActions}>
              <Button onClick={() => pickUser(null)}>{t('sessions.changeUser')}</Button>
              {hasOpenSession && (
                <Button
                  variant="danger"
                  onClick={() => {
                    revokeAllMutation.reset();
                    setConfirmAll(true);
                  }}
                >
                  {t('sessions.revokeAll')}
                </Button>
              )}
            </div>
          </div>

          {revokedCount !== null && <Alert tone="success" title={t('sessions.revokedAll', { count: revokedCount })} />}
          {revokeMutation.isError && <ErrorAlert error={revokeMutation.error} title={t('sessions.actionFailed')} />}

          {sessionsQuery.isError ? (
            <LoadError error={sessionsQuery.error} title={t('sessions.loadFailed')} onRetry={() => void sessionsQuery.refetch()} />
          ) : (
            <SessionsTable
              sessions={sessionsQuery.data}
              isLoading={sessionsQuery.isPending}
              pendingId={revokeMutation.isPending ? revokeMutation.variables?.sessionId : undefined}
              empty={<EmptyState title={t('sessions.empty')} />}
              onRevoke={(session) => {
                setRevokedCount(null);
                revokeMutation.mutate({ userId, sessionId: session.id });
              }}
            />
          )}
        </section>
      )}

      <ConfirmDialog
        open={confirmAll}
        title={t('sessions.revokeAllTitle')}
        tone="danger"
        confirmLabel={t('sessions.revokeAll')}
        isPending={revokeAllMutation.isPending}
        error={revokeAllMutation.isError ? <ErrorAlert error={revokeAllMutation.error} title={t('sessions.actionFailed')} /> : undefined}
        onConfirm={() =>
          userId &&
          revokeAllMutation.mutate(userId, {
            onSuccess: (result) => {
              setConfirmAll(false);
              setRevokedCount(result.revoked);
            },
          })
        }
        onCancel={() => setConfirmAll(false)}
      >
        <p>{t('sessions.revokeAllBody', { name })}</p>
      </ConfirmDialog>
    </div>
  );
}
