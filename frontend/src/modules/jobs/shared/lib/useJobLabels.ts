import { useTranslation } from 'react-i18next';
import type { DefinitionKind, RunTrigger } from './types';
import { describeCron } from './cron';
import type { RunDisplayState } from './runState';

const WEEKDAY_KEYS = ['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'] as const;

/** Names in the user's language: states, triggers, kinds, definitions and services (English and Arabic from the API). */
export function useJobLabels() {
  const { t, i18n } = useTranslation('jobs');
  const arabic = i18n.language.startsWith('ar');

  return {
    arabic,
    state: (state: RunDisplayState) => t(`states.${state}`),
    trigger: (trigger: RunTrigger) => t(`triggers.${trigger}`),
    kind: (kind: DefinitionKind) => t(`kinds.${kind}`),
    /** A definition's or a run's name: `{ name, nameAr }` or `{ definitionName, definitionNameAr }`. */
    name: (item: { name: string; nameAr: string }) => (arabic && item.nameAr ? item.nameAr : item.name),
    description: (item: { description: string; descriptionAr: string }) => (arabic && item.descriptionAr ? item.descriptionAr : item.description),
    /** The cron in words, or null when it has no simple reading (the screen then shows only the expression). */
    schedule: (cron: string | null): string | null => {
      const described = describeCron(cron);
      if (!described) return null;
      switch (described.key) {
        case 'everyMinute':
          return t('schedule.everyMinute');
        case 'everyNMinutes':
          return t('schedule.everyNMinutes', { count: described.count });
        case 'hourly':
          return t('schedule.hourly', { minute: described.minute });
        case 'daily':
          return t('schedule.daily', { time: described.time });
        case 'weekly':
          return t('schedule.weekly', {
            time: described.time,
            days: described.days.map((d) => t(`schedule.days.${WEEKDAY_KEYS[d]}`)).join(arabic ? '، ' : ', '),
          });
        case 'monthly':
          return t('schedule.monthly', { time: described.time, day: described.day });
      }
    },
  };
}
