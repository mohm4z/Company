import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '@shared/ui';
import styles from './CopyableValue.module.scss';

export interface CopyableValueProps {
  value: string;
  /** Accessible name of the copy button, e.g. "Copy the error id". */
  copyLabel: string;
}

/** An id (error id, trace id, operation id) shown left to right with a copy button. Presentational. */
export function CopyableValue({ value, copyLabel }: CopyableValueProps) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    if (!copied) return;
    const timer = setTimeout(() => setCopied(false), 2000);
    return () => clearTimeout(timer);
  }, [copied]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      // Clipboard refused: the value stays on screen and can be selected.
    }
  };

  return (
    <span className={styles.value}>
      {/* Always left to right, so "7K3Q-9XMA" is not reordered in Arabic. */}
      <bdi dir="ltr" className={styles.id}>
        {value}
      </bdi>
      <Button size="sm" variant="ghost" aria-label={copyLabel} onClick={() => void copy()}>
        <span aria-live="polite">{copied ? t('actions.copied') : t('actions.copy')}</span>
      </Button>
    </span>
  );
}
