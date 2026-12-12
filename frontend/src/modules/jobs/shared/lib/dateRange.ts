/**
 * The runs filter takes whole days in the user's time zone (`yyyy-mm-dd`). The API filters creation time with
 * `fromUtc` inclusive and `toUtc` exclusive, so `to` becomes the start of the next day.
 */
const isDay = (value: string) => /^\d{4}-\d{2}-\d{2}$/.test(value);

function startOf(day: string, addDays = 0): string | undefined {
  if (!isDay(day)) return undefined;
  const date = new Date(`${day}T00:00:00`);
  if (Number.isNaN(date.getTime())) return undefined;
  date.setDate(date.getDate() + addDays);
  return date.toISOString();
}

export function toUtcRange(from: string, to: string): { fromUtc?: string; toUtc?: string } {
  return { fromUtc: from ? startOf(from) : undefined, toUtc: to ? startOf(to, 1) : undefined };
}
