import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { isApiError, isConcurrencyConflict, problemMessage } from '../../../api/problemDetails';
import { Alert } from '../Alert';
import { ErrorReference, errorReference } from '../ErrorReference';
import styles from './ErrorAlert.module.scss';

export interface ErrorAlertProps {
  /** The failure: an `ApiError`, a `NetworkError` or any other error. */
  error: unknown;
  /** What failed, in the screen's words ("The customer could not be saved."). The reason comes from the error. */
  title: ReactNode;
  action?: ReactNode;
}

/**
 * The one presenter of a failure that is not a form field's (docs/plans/ERROR-HANDLING-PLAN.md §9): a danger `Alert`
 * with the caller's `title`, then what went wrong in the user's language (`problemMessage`: the catalog message of the
 * answer's code, else its English `detail` for a code this build does not know, else the message of its status), the
 * error code (`BUS-SAL-0001`, to quote to support), and for a server failure (5xx: `500`, `503`) the error reference with
 * a copy button. A save that lost to someone else's change (409 `SYS-PLT-0002`) gets its own title and tells the user
 * to reload, whatever `title` the caller passed.
 */
export function ErrorAlert({ error, title, action }: ErrorAlertProps) {
  const { t, i18n } = useTranslation();
  const conflict = isConcurrencyConflict(error);
  const message = conflict ? t('common:errors.conflictBody') : problemMessage(error, i18n.language);
  const code = isApiError(error) ? error.codes[0] : undefined;
  const reference = errorReference(error);
  const hasBody = Boolean(message || code || reference);

  return (
    <Alert tone="danger" title={conflict ? t('common:errors.conflictTitle') : title} action={action}>
      {hasBody && (
        <div className={styles.body}>
          {message && <p>{message}</p>}
          {code && (
            <p className={styles.code}>
              <span>{t('common:errors.code')}:</span>
              {/* Always left to right: in Arabic text "BUS-SAL-0001" would otherwise be shown as "0001-SAL-BUS". */}
              <bdi dir="ltr" className={styles.value}>
                {code}
              </bdi>
            </p>
          )}
          {reference && <ErrorReference error={error} />}
        </div>
      )}
    </Alert>
  );
}
