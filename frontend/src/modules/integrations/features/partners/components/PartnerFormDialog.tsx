import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConnectorDto, PartnerDto } from '@shared/api/generated/integration/model';
import { fieldErrorsFor, isApiError } from '@shared/api/problemDetails';
import { Alert, Button, Dialog, Field, Input, Select, Textarea } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { usePutPartnerMutation } from '../api/usePartnersApi';
import styles from './PartnerFormDialog.module.scss';

const ID_PATTERN = /^[a-z][a-z0-9.-]*$/;

export interface PartnerFormDialogProps {
  /** The partner to edit; none to create one. */
  partner?: PartnerDto;
  connectors: readonly ConnectorDto[];
  onClose: () => void;
  onSaved: (partner: PartnerDto) => void;
  onReload: () => void;
}

const lines = (text: string) =>
  text
    .split(/[\n,]/)
    .map((s) => s.trim())
    .filter(Boolean);

/** Create or edit a partner: id (create only), connector (create only), name, allowed events / queries, IP list, rate limit. */
export function PartnerFormDialog({ partner, connectors, onClose, onSaved, onReload }: PartnerFormDialogProps) {
  const { t, i18n } = useTranslation('integrations');
  const [id, setId] = useState(partner?.id ?? '');
  const [connectorId, setConnectorId] = useState(partner?.connectorId ?? connectors.find((c) => c.inboundEvents.length + c.inboundQueries.length > 0)?.id ?? '');
  const [name, setName] = useState(partner?.name ?? '');
  const [events, setEvents] = useState<string[]>(partner?.allowedEvents ?? []);
  const [queries, setQueries] = useState<string[]>(partner?.allowedQueries ?? []);
  const [ips, setIps] = useState((partner?.ipAllowList ?? []).join('\n'));
  const [rate, setRate] = useState(String(partner?.rateLimitPerMinute ?? 600));
  const [submitted, setSubmitted] = useState(false);
  const save = usePutPartnerMutation();
  const connector = connectors.find((c) => c.id === connectorId);

  const idError = !id ? t('validation.required') : id.length > 100 || !ID_PATTERN.test(id) ? t('partners.idRule') : undefined;
  const nameError = !name.trim() ? t('validation.required') : name.trim().length > 200 ? t('validation.tooLong', { max: 200 }) : undefined;
  const rateNumber = Number(rate);
  const rateError = !Number.isInteger(rateNumber) || rateNumber < 1 || rateNumber > 100_000 ? t('validation.range', { min: 1, max: 100000 }) : undefined;

  const submit = (event: FormEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (idError || nameError || rateError || !connectorId) return;
    save.mutate(
      {
        id,
        version: partner?.version,
        request: { connectorId, name: name.trim(), allowedEvents: events, allowedQueries: queries, ipAllowList: lines(ips), rateLimitPerMinute: rateNumber },
      },
      { onSuccess: onSaved },
    );
  };

  const toggle = (list: string[], set: (v: string[]) => void, value: string) => set(list.includes(value) ? list.filter((v) => v !== value) : [...list, value]);
  // A refused save (400): every error in the catalog's words, listed above the buttons.
  const serverErrors =
    isApiError(save.error) && save.error.status === 400 ? [...new Set(Object.values(fieldErrorsFor(save.error, i18n.language) ?? {}))] : [];

  return (
    <Dialog
      open
      onClose={onClose}
      size="wide"
      title={partner ? t('partners.editTitle', { name: partner.name }) : t('partners.createTitle')}
      footer={
        <>
          <Button onClick={onClose}>{t('common:actions.cancel')}</Button>
          <Button type="submit" form="partner-form" variant="primary" isLoading={save.isPending}>
            {t('common:actions.save')}
          </Button>
        </>
      }
    >
      <form id="partner-form" className={styles.form} onSubmit={submit} noValidate>
        <div className={styles.grid}>
          <Field label={t('partners.fields.id')} required hint={t('partners.idRule')} error={submitted ? idError : undefined}>
            {(props) => <Input {...props} dir="ltr" value={id} disabled={!!partner} onChange={(e) => setId(e.target.value.trim())} />}
          </Field>
          <Field label={t('partners.fields.connector')} required>
            {(props) => (
              <Select
                {...props}
                options={connectors.map((c) => ({ value: c.id, label: c.nameEn }))}
                value={connectorId}
                disabled={!!partner}
                onChange={(e) => {
                  setConnectorId(e.target.value);
                  setEvents([]);
                  setQueries([]);
                }}
              />
            )}
          </Field>
          <Field label={t('partners.fields.name')} required error={submitted ? nameError : undefined}>
            {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} />}
          </Field>
          <Field label={t('partners.fields.rateLimit')} error={submitted ? rateError : undefined}>
            {(props) => <Input {...props} type="number" dir="ltr" min={1} max={100000} value={rate} onChange={(e) => setRate(e.target.value)} />}
          </Field>
        </div>
        <fieldset className={styles.fieldset}>
          <legend>{t('partners.fields.allowedEvents')}</legend>
          {(connector?.inboundEvents ?? []).length === 0 && <p className={styles.note}>{t('partners.noEvents')}</p>}
          {connector?.inboundEvents.map((e) => (
            <label key={e} className={styles.check}>
              <input type="checkbox" checked={events.includes(e)} onChange={() => toggle(events, setEvents, e)} />
              <bdi dir="ltr">{e}</bdi>
            </label>
          ))}
        </fieldset>
        <fieldset className={styles.fieldset}>
          <legend>{t('partners.fields.allowedQueries')}</legend>
          {(connector?.inboundQueries ?? []).length === 0 && <p className={styles.note}>{t('partners.noQueries')}</p>}
          {connector?.inboundQueries.map((q) => (
            <label key={q} className={styles.check}>
              <input type="checkbox" checked={queries.includes(q)} onChange={() => toggle(queries, setQueries, q)} />
              <bdi dir="ltr">{q}</bdi>
            </label>
          ))}
        </fieldset>
        <Field label={t('partners.fields.ipAllowList')} hint={t('partners.ipHint')}>
          {(props) => (
            <Textarea {...props} dir="ltr" rows={3} value={ips} onChange={(e) => setIps(e.target.value)} />
          )}
        </Field>
        {serverErrors.length > 0 && (
          <Alert tone="danger" title={t('partners.saveRefused')}>
            <ul>
              {serverErrors.map((message) => (
                <li key={message}>{message}</li>
              ))}
            </ul>
          </Alert>
        )}
        {save.isError && serverErrors.length === 0 && <ActionError error={save.error} title={t('partners.saveFailed')} onReload={onReload} />}
      </form>
    </Dialog>
  );
}
