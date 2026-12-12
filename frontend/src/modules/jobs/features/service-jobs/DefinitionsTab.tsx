import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { JobDefinitionDto, JobRunAcceptedDto } from '@shared/api/generated/jobs/model';
import { isApiError } from '@shared/api/problemDetails';
import { Alert, Button, ConfirmDialog, EmptyState, ErrorAlert, LoadError } from '@shared/ui';
import { useJobLabels } from '../../shared/lib/useJobLabels';
import { usePauseResumeMutation, useStartRunMutation } from './api/useDefinitionActions';
import { useDefinitionsQuery } from './api/useServiceJobsQueries';
import { DefinitionsTable, type DefinitionAction } from './components/DefinitionsTable';
import { RunJobDialog } from './components/RunJobDialog';
import { serverFieldErrors, toStartRequest, type RunFormValues, type RunMode } from './runInput';

type RunState = { definition: JobDefinitionDto; mode: RunMode } | null;
type ScheduleChange = { definition: JobDefinitionDto; action: 'pause' | 'resume' } | null;

/** Definitions tab: the table, Run now / Run at… in a form, Pause (confirmed) / Resume. */
export function DefinitionsTab({ service }: { service: string }) {
  const { t } = useTranslation('jobs');
  const labels = useJobLabels();
  const definitionsQuery = useDefinitionsQuery(service);
  const startRun = useStartRunMutation(service);
  const pauseResume = usePauseResumeMutation(service);
  const [running, setRunning] = useState<RunState>(null);
  const [scheduleChange, setScheduleChange] = useState<ScheduleChange>(null);
  const [accepted, setAccepted] = useState<{ run: JobRunAcceptedDto; name: string; mode: RunMode } | null>(null);

  const onAction = (definition: JobDefinitionDto, action: DefinitionAction) => {
    if (action === 'run' || action === 'runAt') {
      startRun.reset();
      setRunning({ definition, mode: action === 'run' ? 'now' : 'at' });
    } else if (action === 'pause') {
      pauseResume.reset();
      setScheduleChange({ definition, action });
    } else {
      // Resuming puts the schedule back as it was: nothing to confirm.
      pauseResume.reset();
      pauseResume.mutate({ definitionId: definition.id, action });
    }
  };

  const submitRun = (values: RunFormValues) => {
    if (!running) return;
    const { definition, mode } = running;
    startRun.mutate(
      { definitionId: definition.id, request: toStartRequest(definition.inputFields, values, mode) },
      {
        onSuccess: (run) => {
          setAccepted({ run, name: labels.name(definition), mode });
          setRunning(null);
        },
      },
    );
  };

  const runError = startRun.error;
  const fieldErrors = useMemo(
    () => (isApiError(runError) && runError.status === 400 ? serverFieldErrors(runError.problem.errors) : undefined),
    [runError],
  );
  const onlyFieldErrors = fieldErrors && Object.keys(fieldErrors).length > 0 && !('' in fieldErrors);

  return (
    <>
      {accepted && (
        <Alert
          tone="success"
          title={accepted.mode === 'at' ? t('definitions.scheduledTitle', { name: accepted.name }) : t('definitions.acceptedTitle', { name: accepted.name })}
          action={
            <Button size="sm" variant="ghost" onClick={() => setAccepted(null)}>
              {t('common:actions.close')}
            </Button>
          }
        >
          <Link to={`/jobs/${service}/runs/${accepted.run.runId}`}>{t('definitions.openAccepted', { runId: accepted.run.runId })}</Link>
        </Alert>
      )}
      {pauseResume.isError && !scheduleChange && (
        <ErrorAlert
          error={pauseResume.error}
          title={pauseResume.variables?.action === 'pause' ? t('definitions.pauseFailed') : t('definitions.resumeFailed')}
        />
      )}

      {definitionsQuery.isError && !definitionsQuery.data ? (
        <LoadError error={definitionsQuery.error} title={t('definitions.loadFailed')} onRetry={() => void definitionsQuery.refetch()} />
      ) : (
        <DefinitionsTable
          service={service}
          definitions={definitionsQuery.data}
          isLoading={definitionsQuery.isPending}
          empty={<EmptyState title={t('definitions.empty')} />}
          onAction={onAction}
        />
      )}

      <RunJobDialog
        definition={running?.definition ?? null}
        mode={running?.mode ?? 'now'}
        isPending={startRun.isPending}
        serverErrors={fieldErrors}
        formError={
          startRun.isError && !onlyFieldErrors ? (
            <ErrorAlert error={runError} title={fieldErrors?.[''] ?? (isApiError(runError) && runError.problem.detail) ?? t('runForm.failed')} />
          ) : undefined
        }
        onSubmit={submitRun}
        onClose={() => setRunning(null)}
      />

      <ConfirmDialog
        open={scheduleChange !== null}
        title={t('definitions.pauseTitle', { name: scheduleChange ? labels.name(scheduleChange.definition) : '' })}
        tone="danger"
        confirmLabel={t('definitions.pause')}
        isPending={pauseResume.isPending}
        error={pauseResume.isError ? <ErrorAlert error={pauseResume.error} title={t('definitions.pauseFailed')} /> : undefined}
        onConfirm={() =>
          scheduleChange &&
          pauseResume.mutate({ definitionId: scheduleChange.definition.id, action: 'pause' }, { onSuccess: () => setScheduleChange(null) })
        }
        onCancel={() => setScheduleChange(null)}
      >
        <p>{t('definitions.pauseBody')}</p>
      </ConfirmDialog>
    </>
  );
}
