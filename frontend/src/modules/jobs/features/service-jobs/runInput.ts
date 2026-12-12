import type { JobInputFieldDto, StartJobRunRequest } from '@shared/api/generated/jobs/model';

/**
 * The "Run now" / "Run at…" form, built from a definition's input fields (J5 `JobInputFieldDto`: type, format,
 * required, nullable, default, minimum/maximum, minLength/maxLength, allowedValues). The browser checks the same rules as
 * the worker (`JobInputSchema`) before sending, so every mistake is listed at once (the worker answers in stages, §15);
 * the worker still validates and its field errors are shown on the same inputs.
 *
 * Values are kept as text (booleans as booleans) and converted when sent. An empty optional field is left out, so the
 * worker applies the input type's default.
 */
export type RunMode = 'now' | 'at';

export interface RunFormValues {
  input: Record<string, string | boolean>;
  /** `yyyy-MM-ddTHH:mm` from <input type="datetime-local">, in the user's time zone; only for "Run at…". */
  runAt: string;
}

/** A message as an i18n key of `jobs:runForm.errors.*` and its values. */
export interface RunFormError {
  key: 'required' | 'integer' | 'number' | 'min' | 'max' | 'minLength' | 'maxLength' | 'oneOf' | 'json' | 'array' | 'object' | 'uuid' | 'future' | 'tooFar';
  values?: Record<string, string | number>;
}

/** Field path (`input.<name>` or `runAt`) → error. Empty when the form is valid. */
export type RunFormErrors = Record<string, RunFormError>;

/** The worker refuses a run-at more than 366 days ahead (J5). */
const MAX_DAYS_AHEAD = 366;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const INTEGER = /^[-+]?\d+$/;

export const isBooleanField = (field: JobInputFieldDto) => field.type === 'boolean';
export const isJsonField = (field: JobInputFieldDto) => field.type === 'array' || field.type === 'object';

/** `2026-12-10T14:30:00Z` → `2026-12-10T17:30` in the browser's time zone (for datetime-local inputs). */
export function toLocalInput(iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

/** The input type's default as form text. */
function defaultValue(field: JobInputFieldDto): string | boolean {
  const value: unknown = field.default;
  if (isBooleanField(field)) return value === true;
  if (value === null || value === undefined) return '';
  if (isJsonField(field)) return JSON.stringify(value, null, 2);
  if (field.format === 'date-time' && typeof value === 'string') return toLocalInput(value);
  return String(value);
}

export function defaultRunFormValues(fields: readonly JobInputFieldDto[]): RunFormValues {
  return { input: Object.fromEntries(fields.map((field) => [field.name, defaultValue(field)])), runAt: '' };
}

type Converted = { ok: true; value: unknown } | { ok: false; error: RunFormError } | { ok: true; omit: true };

function convert(field: JobInputFieldDto, raw: string | boolean | undefined): Converted {
  if (isBooleanField(field)) return { ok: true, value: raw === true };
  const text = typeof raw === 'string' ? raw.trim() : '';
  if (text === '') return field.required ? { ok: false, error: { key: 'required' } } : { ok: true, omit: true };

  switch (field.type) {
    case 'integer':
    case 'number': {
      if (field.type === 'integer' && !INTEGER.test(text)) return { ok: false, error: { key: 'integer' } };
      const value = Number(text);
      if (!Number.isFinite(value)) return { ok: false, error: { key: 'number' } };
      if (field.minimum !== null && value < field.minimum) return { ok: false, error: { key: 'min', values: { min: field.minimum } } };
      if (field.maximum !== null && value > field.maximum) return { ok: false, error: { key: 'max', values: { max: field.maximum } } };
      return { ok: true, value };
    }
    case 'array':
    case 'object': {
      let value: unknown;
      try {
        value = JSON.parse(text);
      } catch {
        return { ok: false, error: { key: 'json' } };
      }
      if (field.type === 'array' && !Array.isArray(value)) return { ok: false, error: { key: 'array' } };
      if (field.type === 'object' && (value === null || typeof value !== 'object' || Array.isArray(value))) return { ok: false, error: { key: 'object' } };
      return { ok: true, value };
    }
    default: {
      if (field.allowedValues?.length && !field.allowedValues.includes(text)) {
        return { ok: false, error: { key: 'oneOf', values: { values: field.allowedValues.join(', ') } } };
      }
      if (field.format === 'uuid' && !UUID.test(text)) return { ok: false, error: { key: 'uuid' } };
      if (field.minLength !== null && text.length < field.minLength) return { ok: false, error: { key: 'minLength', values: { min: field.minLength } } };
      if (field.maxLength !== null && text.length > field.maxLength) return { ok: false, error: { key: 'maxLength', values: { max: field.maxLength } } };
      if (field.format === 'date-time') {
        const date = new Date(text);
        return Number.isNaN(date.getTime()) ? { ok: false, error: { key: 'required' } } : { ok: true, value: date.toISOString() };
      }
      return { ok: true, value: text };
    }
  }
}

/** Every rule at once, for the whole form. `now` is passed in for tests. */
export function validateRunForm(fields: readonly JobInputFieldDto[], values: RunFormValues, mode: RunMode, now: number = Date.now()): RunFormErrors {
  const errors: RunFormErrors = {};
  for (const field of fields) {
    const result = convert(field, values.input[field.name]);
    if (!result.ok) errors[`input.${field.name}`] = result.error;
  }
  if (mode === 'at') {
    const at = values.runAt ? new Date(values.runAt).getTime() : Number.NaN;
    if (Number.isNaN(at)) errors.runAt = { key: 'required' };
    else if (at <= now) errors.runAt = { key: 'future' };
    else if (at > now + MAX_DAYS_AHEAD * 24 * 60 * 60 * 1000) errors.runAt = { key: 'tooFar', values: { days: MAX_DAYS_AHEAD } };
  }
  return errors;
}

/** The request body of a valid form: typed input (empty optional fields left out) and, for "Run at…", the time in UTC. */
export function toStartRequest(fields: readonly JobInputFieldDto[], values: RunFormValues, mode: RunMode): StartJobRunRequest {
  const input: Record<string, unknown> = {};
  for (const field of fields) {
    const result = convert(field, values.input[field.name]);
    if (result.ok && !('omit' in result)) input[field.name] = result.value;
  }
  return {
    input: fields.length > 0 ? input : null,
    runAtUtc: mode === 'at' && values.runAt ? new Date(values.runAt).toISOString() : null,
  };
}

/**
 * The worker's 400 field errors (`input.<field>`, `RunAtUtc`, `input`; the first letter is lower-cased as for every
 * form, so `runAtUtc` reads the same) as form paths; anything else under ''. Its messages are English only, so they are
 * shown as sent.
 */
export function serverFieldErrors(errors: Record<string, string[]> | undefined): Record<string, string> {
  const result: Record<string, string> = {};
  for (const [field, messages] of Object.entries(errors ?? {})) {
    const message = messages[0];
    if (!message) continue;
    const key = field.charAt(0).toLowerCase() + field.slice(1);
    const path = key === 'runAtUtc' ? 'runAt' : /^input\.[^.]+$/.test(key) ? key : '';
    result[path] = result[path] ? `${result[path]} ${message}` : message;
  }
  return result;
}

/** `olderThanDays` → `Older than days`: the label when no translation exists for a field. */
export function humanizeFieldName(name: string): string {
  const words = name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[_-]+/g, ' ').trim().toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}
