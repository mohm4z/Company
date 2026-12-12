/**
 * A cron expression in words, for the common shapes the job definitions use. Five fields (`m h dom mon dow`) or six
 * (seconds first, as Hangfire accepts). Anything else (lists of hours, ranges, steps on hours, months) returns null and
 * the screen shows the expression itself. The words are i18n keys of the jobs namespace (`schedule.*`).
 */
export type CronDescription =
  | { key: 'everyMinute' }
  | { key: 'everyNMinutes'; count: number }
  | { key: 'hourly'; minute: number }
  | { key: 'daily'; time: string }
  | { key: 'weekly'; time: string; days: number[] }
  | { key: 'monthly'; time: string; day: number };

const NUMBER = /^\d+$/;
const pad = (value: number) => String(value).padStart(2, '0');

function inRange(value: string, min: number, max: number): number | null {
  if (!NUMBER.test(value)) return null;
  const n = Number(value);
  return n >= min && n <= max ? n : null;
}

/** `1,3,5` or `1-5` of weekdays (0 or 7 = Sunday), sorted, Sunday as 0. Null for anything else. */
function weekdays(field: string): number[] | null {
  const days = new Set<number>();
  for (const part of field.split(',')) {
    const range = /^(\d)-(\d)$/.exec(part);
    if (range) {
      const from = Number(range[1]);
      const to = Number(range[2]);
      if (from > to || to > 7) return null;
      for (let d = from; d <= to; d++) days.add(d % 7);
      continue;
    }
    const day = inRange(part, 0, 7);
    if (day === null) return null;
    days.add(day % 7);
  }
  return [...days].sort((a, b) => a - b);
}

export function describeCron(expression: string | null | undefined): CronDescription | null {
  if (!expression) return null;
  let fields = expression.trim().split(/\s+/);
  if (fields.length === 6) {
    // Seconds first: only "at second 0" reads as a minute schedule.
    if (fields[0] !== '0') return null;
    fields = fields.slice(1);
  }
  if (fields.length !== 5) return null;
  const [minute, hour, dayOfMonth, month, dayOfWeek] = fields as [string, string, string, string, string];
  if (month !== '*') return null;

  if (hour === '*' && dayOfMonth === '*' && dayOfWeek === '*') {
    if (minute === '*') return { key: 'everyMinute' };
    const step = /^\*\/(\d+)$/.exec(minute);
    if (step) {
      const count = Number(step[1]);
      if (count === 1) return { key: 'everyMinute' };
      return count > 1 && count < 60 ? { key: 'everyNMinutes', count } : null;
    }
    const m = inRange(minute, 0, 59);
    return m === null ? null : { key: 'hourly', minute: m };
  }

  const m = inRange(minute, 0, 59);
  const h = inRange(hour, 0, 23);
  if (m === null || h === null) return null;
  const time = `${pad(h)}:${pad(m)}`;

  if (dayOfMonth === '*' && dayOfWeek === '*') return { key: 'daily', time };
  if (dayOfMonth === '*') {
    const days = weekdays(dayOfWeek);
    if (!days) return null;
    return days.length === 7 ? { key: 'daily', time } : { key: 'weekly', time, days };
  }
  if (dayOfWeek === '*') {
    const day = inRange(dayOfMonth, 1, 31);
    return day === null ? null : { key: 'monthly', time, day };
  }
  return null;
}
