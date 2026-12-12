import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { CreatedPartnerKeyDto } from '@shared/api/generated/integration/model';
import { Alert, Button, Dialog, ErrorAlert, Field, Input } from '@shared/ui';
import { CopyValue } from '../../../shared/components/CopyValue';
import { useCreatePartnerKeyMutation } from '../api/usePartnersApi';
import styles from './CreateKeyDialog.module.scss';

/**
 * Creates a partner key. The secret comes back once, in this dialog: it is shown with a copy button and a warning, and
 * is gone when the dialog closes (nothing keeps it: not the query cache, not the URL).
 */
export function CreateKeyDialog({ partnerId, onClose }: { partnerId: string; onClose: () => void }) {
  const { t } = useTranslation('integrations');
  const [expires, setExpires] = useState('');
  const [created, setCreated] = useState<CreatedPartnerKeyDto | null>(null);
  const create = useCreatePartnerKeyMutation();

  const submit = (event: FormEvent) => {
    event.preventDefault();
    create.mutate(
      { id: partnerId, expiresAtUtc: expires ? new Date(`${expires}T00:00:00Z`).toISOString() : null },
      { onSuccess: (key) => setCreated(key) },
    );
  };

  if (created) {
    return (
      <Dialog open onClose={onClose} title={t('keys.createdTitle')} footer={<Button variant="primary" onClick={onClose}>{t('keys.stored')}</Button>}>
        <div className={styles.form}>
          <Alert tone="warning" title={t('keys.onceTitle')}>
            {t('keys.onceBody')}
          </Alert>
          <dl className={styles.secret}>
            <dt>{t('keys.fields.keyId')}</dt>
            <dd>
              <CopyValue value={created.keyId} label={t('keys.copyKeyId')} />
            </dd>
            <dt>{t('keys.fields.secret')}</dt>
            <dd>
              <CopyValue value={created.secret} label={t('keys.copySecret')} />
            </dd>
          </dl>
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog
      open
      onClose={onClose}
      title={t('keys.createTitle')}
      footer={
        <>
          <Button onClick={onClose}>{t('common:actions.cancel')}</Button>
          <Button type="submit" form="key-form" variant="primary" isLoading={create.isPending}>
            {t('keys.create')}
          </Button>
        </>
      }
    >
      <form id="key-form" className={styles.form} onSubmit={submit}>
        <Field label={t('keys.fields.expires')} hint={t('keys.expiresHint')}>
          {(props) => <Input {...props} type="date" value={expires} onChange={(e) => setExpires(e.target.value)} />}
        </Field>
        {create.isError && <ErrorAlert error={create.error} title={t('keys.createFailed')} />}
      </form>
    </Dialog>
  );
}
