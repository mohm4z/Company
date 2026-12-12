import { useTranslation } from 'react-i18next';
import styles from './Payload.module.scss';

export interface PayloadProps {
  title: string;
  /** The masked body as stored; null when not kept (log level) or not visible. */
  value: string | null;
  /** False when the user lacks `Integration.Payloads.View`: the body is not even sent. */
  visible: boolean;
}

const pretty = (value: string) => {
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
};

/** A masked request / response body. Bodies are sent only to users with the payloads permission. */
export function Payload({ title, value, visible }: PayloadProps) {
  const { t } = useTranslation('integrations');
  return (
    <section className={styles.payload} aria-label={title}>
      <h3 className={styles.title}>{title}</h3>
      {!visible ? (
        <p className={styles.note}>{t('common.payloadsHidden')}</p>
      ) : value == null ? (
        <p className={styles.note}>{t('common.payloadNotKept')}</p>
      ) : (
        <pre dir="ltr" className={styles.body}>
          {pretty(value)}
        </pre>
      )}
    </section>
  );
}
