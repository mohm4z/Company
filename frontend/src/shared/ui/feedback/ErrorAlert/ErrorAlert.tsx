import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { isConcurrencyConflict } from '../../../api/problemDetails';
import { Alert } from '../Alert';
import { ErrorReference, errorReference } from '../ErrorReference';

export interface ErrorAlertProps {
  /** The failure: a 5xx API error adds its reference (with copy) under the title. */
  error: unknown;
  title: ReactNode;
  action?: ReactNode;
}

/**
 * A failed action or save: a danger `Alert`, with the error reference when the server failed (5xx). A save that lost to
 * someone else's change (409 `SYS-PLT-0002`, `Concurrency.Conflict`) gets its own title and tells the user to reload, whatever `title`
 * the caller passed.
 */
export function ErrorAlert({ error, title, action }: ErrorAlertProps) {
  const { t } = useTranslation();
  if (isConcurrencyConflict(error)) {
    return (
      <Alert tone="danger" title={t('common:errors.conflictTitle')} action={action}>
        {t('common:errors.conflictBody')}
      </Alert>
    );
  }
  return (
    <Alert tone="danger" title={title} action={action}>
      {errorReference(error) && <ErrorReference error={error} />}
    </Alert>
  );
}
