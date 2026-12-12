import type { JobInputFieldDto } from '@shared/api/generated/jobs/model';
import { purgeDefinition } from '@test/fixtures/jobs';
import { defaultRunFormValues, humanizeFieldName, serverFieldErrors, toStartRequest, validateRunForm } from './runInput';

const field = (overrides: Partial<JobInputFieldDto>): JobInputFieldDto => ({
  name: 'value',
  type: 'string',
  format: null,
  required: false,
  nullable: false,
  default: null,
  minimum: null,
  maximum: null,
  minLength: null,
  maxLength: null,
  allowedValues: null,
  ...overrides,
});

const purgeFields = purgeDefinition().inputFields;
const now = new Date('2026-12-10T12:00:00Z').getTime();

describe('run input', () => {
  it('starts from the input type defaults', () => {
    expect(defaultRunFormValues(purgeFields)).toEqual({ input: { olderThanDays: '7', batchSize: '1000' }, runAt: '' });
    expect(defaultRunFormValues([field({ name: 'dryRun', type: 'boolean', default: true }), field({ name: 'ids', type: 'array', default: [1, 2] })]).input).toEqual({
      dryRun: true,
      ids: '[\n  1,\n  2\n]',
    });
  });

  it('checks the ranges of the definition', () => {
    const errors = validateRunForm(purgeFields, { input: { olderThanDays: '0', batchSize: '10001' }, runAt: '' }, 'now', now);
    expect(errors).toEqual({
      'input.olderThanDays': { key: 'min', values: { min: 1 } },
      'input.batchSize': { key: 'max', values: { max: 10000 } },
    });
  });

  it('refuses text and fractions in integer fields, and lists every error at once', () => {
    const errors = validateRunForm(purgeFields, { input: { olderThanDays: '2.5', batchSize: 'abc' }, runAt: '' }, 'now', now);
    expect(errors['input.olderThanDays']).toEqual({ key: 'integer' });
    expect(errors['input.batchSize']).toEqual({ key: 'integer' });
  });

  it('requires required fields and leaves out empty optional ones', () => {
    const fields = [field({ name: 'code', required: true }), field({ name: 'note' })];
    expect(validateRunForm(fields, { input: { code: ' ', note: '' }, runAt: '' }, 'now', now)).toEqual({ 'input.code': { key: 'required' } });
    expect(toStartRequest(fields, { input: { code: 'A1', note: '' }, runAt: '' }, 'now')).toEqual({ input: { code: 'A1' }, runAtUtc: null });
  });

  it('checks choices, lengths, ids and JSON', () => {
    const fields = [
      field({ name: 'mode', allowedValues: ['Fast', 'Safe'] }),
      field({ name: 'label', minLength: 3, maxLength: 5 }),
      field({ name: 'id', format: 'uuid' }),
      field({ name: 'ids', type: 'array' }),
      field({ name: 'options', type: 'object' }),
    ];
    const errors = validateRunForm(fields, { input: { mode: 'Slow', label: 'ab', id: 'nope', ids: '{}', options: '[1' }, runAt: '' }, 'now', now);
    expect(errors).toEqual({
      'input.mode': { key: 'oneOf', values: { values: 'Fast, Safe' } },
      'input.label': { key: 'minLength', values: { min: 3 } },
      'input.id': { key: 'uuid' },
      'input.ids': { key: 'array' },
      'input.options': { key: 'json' },
    });
  });

  it('sends typed values', () => {
    const fields = [...purgeFields, field({ name: 'dryRun', type: 'boolean' }), field({ name: 'ids', type: 'array' }), field({ name: 'ratio', type: 'number' })];
    expect(toStartRequest(fields, { input: { olderThanDays: '30', batchSize: '500', dryRun: true, ids: '[1,2]', ratio: '0.5' }, runAt: '' }, 'now')).toEqual({
      input: { olderThanDays: 30, batchSize: 500, dryRun: true, ids: [1, 2], ratio: 0.5 },
      runAtUtc: null,
    });
  });

  it('sends no input object for a job without input fields', () => {
    expect(toStartRequest([], { input: {}, runAt: '' }, 'now')).toEqual({ input: null, runAtUtc: null });
  });

  it('needs a future time within a year for "Run at"', () => {
    const values = (runAt: string) => ({ input: { olderThanDays: '7', batchSize: '1000' }, runAt });
    expect(validateRunForm(purgeFields, values(''), 'at', now)).toEqual({ runAt: { key: 'required' } });
    expect(validateRunForm(purgeFields, values('2026-12-01T10:00'), 'at', now)).toEqual({ runAt: { key: 'future' } });
    expect(validateRunForm(purgeFields, values('2028-12-01T10:00'), 'at', now)).toEqual({ runAt: { key: 'tooFar', values: { days: 366 } } });
    expect(validateRunForm(purgeFields, values('2026-12-20T10:00'), 'at', now)).toEqual({});
    expect(toStartRequest(purgeFields, values('2026-12-20T10:00'), 'at').runAtUtc).toBe(new Date('2026-12-20T10:00').toISOString());
  });

  it('maps the worker field errors to the form', () => {
    expect(serverFieldErrors({ 'input.olderThanDays': ['The field must be between 1 and 3650.'], runAtUtc: ['In the past.'], input: ['Unknown field extra.'] })).toEqual({
      'input.olderThanDays': 'The field must be between 1 and 3650.',
      runAt: 'In the past.',
      '': 'Unknown field extra.',
    });
  });

  it('reads the PascalCase field of the catalog errors (RunAtUtc) like its camelCase form', () => {
    expect(serverFieldErrors({ RunAtUtc: ['The time must not be in the past.'], Input: ['The input must be a JSON object.'] })).toEqual({
      runAt: 'The time must not be in the past.',
      '': 'The input must be a JSON object.',
    });
  });

  it('turns a field name into a label', () => {
    expect(humanizeFieldName('olderThanDays')).toBe('Older than days');
    expect(humanizeFieldName('batch_size')).toBe('Batch size');
  });
});
