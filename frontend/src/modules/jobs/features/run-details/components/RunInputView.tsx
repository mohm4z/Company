import { useTranslation } from 'react-i18next';
import styles from './RunInputView.module.scss';

/** The run's input (JSON, never secrets, §11) as name / value pairs; nested values as JSON. Presentational. */
export function RunInputView({ input }: { input: unknown }) {
  const { t } = useTranslation('jobs');
  if (input === null || input === undefined || (typeof input === 'object' && !Array.isArray(input) && Object.keys(input).length === 0)) {
    return <p className={styles.muted}>{t('details.noInput')}</p>;
  }
  if (typeof input !== 'object' || Array.isArray(input)) {
    return (
      <pre className={styles.json} dir="ltr">
        {JSON.stringify(input, null, 2)}
      </pre>
    );
  }
  return (
    <dl className={styles.list}>
      {Object.entries(input as Record<string, unknown>).map(([name, value]) => (
        <div key={name} className={styles.item}>
          <dt>{t(`inputFields.${name}`, { defaultValue: name })}</dt>
          <dd>
            <bdi dir="ltr" className={styles.value}>
              {typeof value === 'object' && value !== null ? JSON.stringify(value) : String(value)}
            </bdi>
          </dd>
        </div>
      ))}
    </dl>
  );
}
