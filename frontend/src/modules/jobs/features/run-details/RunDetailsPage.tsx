import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { isApiError } from '@shared/api/problemDetails';
import { formatDateTime } from '@shared/lib/format';
import { Alert, Button, ConfirmDialog, ErrorAlert, LoadError, Skeleton } from '@shared/ui';
import { CopyableValue } from '../../shared/components/CopyableValue';
import { ProgressBar } from '../../shared/components/ProgressBar';
import { RunStateChip } from '../../shared/components/RunStateChip';
import { displayState, isFinalState } from '../../shared/lib/runState';
import { useJobLabels } from '../../shared/lib/useJobLabels';
import { useRunActionMutation, useRunDetailsQuery } from './api/useRunDetailsApi';
import { AttemptsTable } from './components/AttemptsTable';
import { RunInputView } from './components/RunInputView';
import { RunTimeline } from './components/RunTimeline';
import styles from './RunDetailsPage.module.scss';

/**
 * `/jobs/:service/runs/:runId`: state, progress, input, who asked for it, the error (message, copyable error id and
 * trace id), the state timeline with its attempts, and Retry / Cancel when the run's `actions` allow them. Polled every
 * 5 s while the run is not final.
 */
export function RunDetailsPage() {
  const { t, i18n } = useTranslation('jobs');
  const labels = useJobLabels();
  const { service = '', runId = '' } = useParams();
  const runQuery = useRunDetailsQuery(service, runId);
  const action = useRunActionMutation(service, runId);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const run = runQuery.data;

  const when = (value: string | null) => (value ? <time dateTime={value}>{formatDateTime(value, i18n.language)}</time> : '—');
  const item = (label: string, value: ReactNode) => (
    <div className={styles.item}>
      <dt>{label}</dt>
      <dd>{value}</dd>
    </div>
  );

  const header = (
    <nav aria-label={t('breadcrumb')} className={styles.breadcrumb}>
      <Link to="/jobs">{t('overview.title')}</Link>
      <span aria-hidden>/</span>
      <Link to={`/jobs/${service}?tab=runs`}>{t('details.backToRuns')}</Link>
    </nav>
  );

  if (runQuery.isError && !run) {
    const notFound = isApiError(runQuery.error) && runQuery.error.isNotFound;
    return (
      <div className={styles.page}>
        {header}
        {notFound ? (
          <Alert tone="warning" title={t('details.notFoundTitle')}>
            {t('details.notFoundBody', { runId })}
          </Alert>
        ) : (
          <LoadError error={runQuery.error} title={t('details.loadFailed')} onRetry={() => void runQuery.refetch()} />
        )}
      </div>
    );
  }

  if (!run) {
    return (
      <div className={styles.page}>
        {header}
        <Skeleton height="12rem" />
      </div>
    );
  }

  const name = labels.name({ name: run.definitionName, nameAr: run.definitionNameAr });
  const shown = displayState(run);
  const actionError = action.isError ? (
    <ErrorAlert
      error={action.error}
      title={
        isApiError(action.error) && action.error.status === 409
          ? t('details.actionConflict')
          : action.variables === 'cancel'
            ? t('details.cancelFailed')
            : t('details.retryFailed')
      }
    />
  ) : null;

  return (
    <div className={styles.page}>
      {header}
      <header className={styles.header}>
        <div className={styles.titles}>
          <h1>
            {name} <bdi dir="ltr" className={styles.runId}>#{run.runId}</bdi>
          </h1>
          <div className={styles.status}>
            <RunStateChip state={run.state} scheduledForUtc={run.scheduledForUtc} />
            {shown === 'Due' && run.scheduledForUtc && (
              <span className={styles.muted}>{t('runs.dueSince', { time: formatDateTime(run.scheduledForUtc, i18n.language) })}</span>
            )}
            {!isFinalState(run.state) && <span className={styles.muted}>{t('details.live')}</span>}
          </div>
        </div>
        <div className={styles.actions}>
          {run.actions.retry && (
            <Button variant="primary" isLoading={action.isPending && action.variables === 'retry'} disabled={action.isPending} onClick={() => action.mutate('retry')}>
              {t('details.retry')}
            </Button>
          )}
          {run.actions.cancel && (
            <Button
              variant="danger"
              disabled={action.isPending}
              onClick={() => {
                action.reset();
                setConfirmCancel(true);
              }}
            >
              {t('details.cancel')}
            </Button>
          )}
        </div>
      </header>

      {!confirmCancel && actionError}

      {run.state === 'Failed' && (run.errorMessage || run.errorId || run.errorCode) && (
        <Alert tone="danger" title={t('details.failedTitle')}>
          {run.errorMessage && (
            <p className={styles.errorMessage}>
              <bdi dir="auto">{run.errorMessage}</bdi>
            </p>
          )}
          {run.errorCode && (
            <p className={styles.line}>
              <span>{t('details.errorCode')}:</span>
              <CopyableValue value={run.errorCode} copyLabel={t('details.copyErrorCode')} />
            </p>
          )}
          {run.errorId && (
            <p className={styles.line}>
              <span>{t('details.errorId')}:</span>
              <CopyableValue value={run.errorId} copyLabel={t('details.copyErrorId')} />
            </p>
          )}
          {run.traceId && (
            <p className={styles.line}>
              <span>{t('details.traceId')}:</span>
              <CopyableValue value={run.traceId} copyLabel={t('details.copyTraceId')} />
            </p>
          )}
          <p className={styles.hint}>{t('details.errorHint')}</p>
        </Alert>
      )}

      <section className={styles.card} aria-labelledby="run-progress">
        <h2 id="run-progress" className={styles.title}>
          {t('details.progress')}
        </h2>
        <ProgressBar progress={run.progress} />
        {run.progress && <p className={styles.muted}>{t('details.progressAt', { time: formatDateTime(run.progress.atUtc, i18n.language) })}</p>}
      </section>

      <section className={styles.card} aria-labelledby="run-summary">
        <h2 id="run-summary" className={styles.title}>
          {t('details.summary')}
        </h2>
        <dl className={styles.grid}>
          {item(t('details.definition'), <bdi dir="ltr" className={styles.code}>{run.definitionId}</bdi>)}
          {item(t('details.trigger'), labels.trigger(run.trigger))}
          {item(t('details.requestedBy'), run.requestedBy ? <CopyableValue value={run.requestedBy} copyLabel={t('details.copyRequestedBy')} /> : t('details.system'))}
          {item(t('details.attempt'), t('details.attemptOf', { attempt: run.attempt, max: run.maxAttempts }))}
          {item(t('details.created'), when(run.createdAtUtc))}
          {item(t('details.scheduledFor'), when(run.scheduledForUtc))}
          {item(t('details.started'), when(run.startedAtUtc))}
          {item(t('details.finished'), when(run.finishedAtUtc))}
          {item(t('details.server'), run.serverName ? <bdi dir="ltr" className={styles.code}>{run.serverName}</bdi> : '—')}
          {item(t('details.operationId'), <CopyableValue value={run.operationId} copyLabel={t('details.copyOperationId')} />)}
          {run.state !== 'Failed' && run.traceId && item(t('details.traceId'), <CopyableValue value={run.traceId} copyLabel={t('details.copyTraceId')} />)}
        </dl>
      </section>

      <section className={styles.card} aria-labelledby="run-input">
        <h2 id="run-input" className={styles.title}>
          {t('details.input')}
        </h2>
        <RunInputView input={run.input} />
      </section>

      <section className={styles.card} aria-labelledby="run-timeline">
        <h2 id="run-timeline" className={styles.title}>
          {t('details.timeline')}
        </h2>
        <RunTimeline events={run.events} />
        <AttemptsTable attempts={run.attempts} />
      </section>

      <ConfirmDialog
        open={confirmCancel}
        title={t('details.cancelTitle', { runId: run.runId })}
        tone="danger"
        confirmLabel={t('details.cancel')}
        isPending={action.isPending}
        error={actionError ?? undefined}
        onConfirm={() => action.mutate('cancel', { onSuccess: () => setConfirmCancel(false) })}
        onCancel={() => setConfirmCancel(false)}
      >
        <p>{run.state === 'Running' ? t('details.cancelRunningBody') : t('details.cancelBody')}</p>
      </ConfirmDialog>
    </div>
  );
}
