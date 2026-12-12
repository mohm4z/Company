import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '@shared/ui';
import styles from './CopyValue.module.scss';

export interface CopyValueProps {
  value: string;
  /** Accessible name of the copy button, e.g. "Copy error id". */
  label: string;
}

/** A value shown left to right in monospace with a copy button (error ids, trace ids, key ids, secrets). */
export function CopyValue({ value, label }: CopyValueProps) {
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
      <bdi dir="ltr" className={styles.code}>
        {value}
      </bdi>
      <Button size="sm" variant="ghost" aria-label={label} onClick={() => void copy()}>
        <span aria-live="polite">{copied ? t('actions.copied') : t('actions.copy')}</span>
      </Button>
    </span>
  );
}
