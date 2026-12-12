import { useTranslation } from 'react-i18next';
import { Badge, type BadgeTone } from '@shared/ui';

const outcomeTones: Readonly<Record<string, BadgeTone>> = {
  Success: 'success',
  Rejected: 'warning',
  Invalid: 'warning',
  Disabled: 'neutral',
  NotConfigured: 'warning',
  Unavailable: 'danger',
  Timeout: 'danger',
  Forbidden: 'danger',
};

const requestTones: Readonly<Record<string, BadgeTone>> = {
  Pending: 'info',
  WaitingRetry: 'warning',
  Paused: 'neutral',
  Succeeded: 'success',
  Failed: 'danger',
  Cancelled: 'neutral',
};

const inboundTones: Readonly<Record<string, BadgeTone>> = { Received: 'info', Processed: 'success', Failed: 'danger' };

const healthTones: Readonly<Record<string, BadgeTone>> = {
  Healthy: 'success',
  Degraded: 'warning',
  Failing: 'danger',
  Unknown: 'neutral',
  Disabled: 'neutral',
};

export function OutcomeBadge({ outcome }: { outcome: string }) {
  const { t } = useTranslation('integrations');
  return <Badge tone={outcomeTones[outcome] ?? 'neutral'}>{t(`outcome.${outcome}`, outcome)}</Badge>;
}

export function RequestStateBadge({ state }: { state: string }) {
  const { t } = useTranslation('integrations');
  return <Badge tone={requestTones[state] ?? 'neutral'}>{t(`requestState.${state}`, state)}</Badge>;
}

export function InboundStateBadge({ state }: { state: string }) {
  const { t } = useTranslation('integrations');
  return <Badge tone={inboundTones[state] ?? 'neutral'}>{t(`inboundState.${state}`, state)}</Badge>;
}

export function HealthBadge({ health }: { health: string }) {
  const { t } = useTranslation('integrations');
  return <Badge tone={healthTones[health] ?? 'neutral'}>{t(`health.${health}`, health)}</Badge>;
}

/** Overview badges: `disabled`, `circuitOpen`, `notBound`. */
export function ConnectionBadge({ badge }: { badge: string }) {
  const { t } = useTranslation('integrations');
  const tone: BadgeTone = badge === 'circuitOpen' ? 'danger' : 'warning';
  return <Badge tone={tone}>{t(`badges.${badge}`, badge)}</Badge>;
}
