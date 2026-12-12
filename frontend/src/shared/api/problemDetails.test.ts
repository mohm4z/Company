import { i18n } from '@shared/i18n/config';
import { ErrorCodes } from './generated/errors/errorCodes';
import messagesAr from './generated/errors/messages.ar.json';
import messagesEn from './generated/errors/messages.en.json';
import {
  ApiError,
  CONCURRENCY_CONFLICT_CODE,
  errorCodeMessage,
  fieldErrorsFor,
  hasFieldErrors,
  IDEMPOTENCY_IN_PROGRESS_CODE,
  isConcurrencyConflict,
  isIdempotencyInProgress,
  NetworkError,
  problemCodes,
  problemMessage,
  statusMessage,
  toApiError,
  type ProblemDetails,
} from './problemDetails';

const en = messagesEn as Record<string, string>;
const ar = messagesAr as Record<string, string>;
const EmailTaken = ErrorCodes.Sales.Customer.Email.Taken;
const NameTooLong = ErrorCodes.Sales.Customer.Name.TooLong;
const TaxNumberUnavailable = ErrorCodes.Sales.Customer.TaxNumber.VerificationUnavailable;
const SystemRole = ErrorCodes.Authorization.Role.SystemReadOnly;
/** A code a newer backend could answer: the same owner and category, a number this build's catalog does not have. */
const newerCode = EmailTaken.replace(/\d{4}$/, '9999');

/** The catalog message with its `{{name}}` placeholders filled, as i18next writes it. */
const fill = (template: string | undefined, params: Record<string, unknown> = {}) =>
  (template ?? '').replace(/\{\{(\w+)\}\}/g, (_, name: string) => String(params[name]));

/** Every code of the generated constants (the leaves of `ErrorCodes`). */
const allCodes = (node: object): string[] =>
  Object.values(node).flatMap((value: unknown) => (typeof value === 'string' ? [value] : allCodes(value as object)));

/** The answer of a stale save as the backend writes it (docs/plans/ERROR-HANDLING-PLAN.md §6). */
const conflict: ProblemDetails = {
  type: 'https://tools.ietf.org/html/rfc9110#section-15.5.10',
  title: 'Conflict',
  status: 409,
  detail: 'Someone else changed this record after you opened it.',
  codes: [CONCURRENCY_CONFLICT_CODE],
  details: [{ code: CONCURRENCY_CONFLICT_CODE }],
  errors: { '': ['Someone else changed this record after you opened it.'] },
  traceId: '0af7651916cd43dd8448eb211c80319c',
};

/** A refused save with two field errors (one with a param) and one that no field owns. */
const refusedSave = new ApiError(
  400,
  {
    status: 400,
    detail: 'Name can be at most 200 characters.',
    codes: [NameTooLong, EmailTaken, SystemRole],
    details: [
      { code: NameTooLong, field: 'Name', params: { max: 200 } },
      { code: EmailTaken, field: 'Email' },
      { code: SystemRole },
    ],
    // English, for developers: never shown.
    errors: { Name: ['English text'], Email: ['English text'], '': ['English text'] },
  },
  null,
);

describe('the errors namespace', () => {
  it('has the Arabic and English message of every generated code', () => {
    for (const code of allCodes(ErrorCodes)) {
      // Without params a placeholder stays as written.
      expect(errorCodeMessage(code, undefined, 'en'), code).toBe(en[code]);
      expect(errorCodeMessage(code, undefined, 'ar'), code).toBe(ar[code]);
    }
  });

  it('fills the placeholders from the params and knows no code that is not in the catalogs', () => {
    expect(errorCodeMessage(NameTooLong, { max: 200 }, 'en')).toBe(fill(en[NameTooLong], { max: 200 }));
    expect(errorCodeMessage(NameTooLong, { max: 200 }, 'ar')).toBe(fill(ar[NameTooLong], { max: 200 }));
    expect(errorCodeMessage(NameTooLong, { max: 200 }, 'en')).toContain('200');
    expect(errorCodeMessage(newerCode)).toBeNull();
  });
});

describe('problem details', () => {
  it('takes the platform codes from the generated catalog constants', () => {
    expect(CONCURRENCY_CONFLICT_CODE).toBe(ErrorCodes.Platform.Concurrency.Conflict);
    expect(IDEMPOTENCY_IN_PROGRESS_CODE).toBe(ErrorCodes.Platform.Idempotency.InProgress);
  });

  it('reads the codes of `details`, and `codes` only for an answer without `details`', () => {
    expect(problemCodes(conflict)).toEqual([CONCURRENCY_CONFLICT_CODE]);
    expect(problemCodes({ details: [{ code: EmailTaken, field: 'Email' }, { code: NameTooLong, field: 'Name' }, { code: EmailTaken }] })).toEqual([
      EmailTaken,
      NameTooLong,
    ]);
    expect(problemCodes({ codes: [SystemRole], details: [{ code: EmailTaken }] })).toEqual([EmailTaken]);
    expect(problemCodes({ codes: [EmailTaken] })).toEqual([EmailTaken]);
    expect(problemCodes({ status: 500 })).toEqual([]);
  });

  it('ignores members of the wrong shape', () => {
    expect(problemCodes({ codes: CONCURRENCY_CONFLICT_CODE as unknown as string[], details: [{} as never, null as never] })).toEqual([]);
    expect(new ApiError(400, { details: 'x' as never }, null).details).toEqual([]);
  });

  it('recognises a stale save by its code', () => {
    expect(isConcurrencyConflict(new ApiError(409, conflict, null))).toBe(true);
    expect(isConcurrencyConflict(new ApiError(409, { status: 409, details: [{ code: CONCURRENCY_CONFLICT_CODE }] }, null))).toBe(true);
    // Another 409 (an idempotency key still in use, a business conflict) is not a stale save.
    expect(isConcurrencyConflict(new ApiError(409, { status: 409, details: [{ code: IDEMPOTENCY_IN_PROGRESS_CODE }] }, null))).toBe(false);
    expect(isConcurrencyConflict(new ApiError(412, conflict, null))).toBe(false);
  });

  it('recognises a key still in use by its code', () => {
    const inProgress = new ApiError(409, { status: 409, details: [{ code: IDEMPOTENCY_IN_PROGRESS_CODE }] }, null);
    expect(isIdempotencyInProgress(inProgress)).toBe(true);
    expect(isIdempotencyInProgress(new ApiError(409, conflict, null))).toBe(false);
  });

  it('reads a problem answer with its details and error id', async () => {
    const response = new Response(
      JSON.stringify({
        status: 500,
        title: 'Internal Server Error',
        detail: 'An unexpected error occurred.',
        codes: [ErrorCodes.Platform.Unexpected],
        details: [{ code: ErrorCodes.Platform.Unexpected }],
        errorId: '7K3Q-9XMA',
      }),
      { status: 500, headers: { 'content-type': 'application/problem+json' } },
    );

    const error = await toApiError(response, null);

    expect(error.codes).toEqual([ErrorCodes.Platform.Unexpected]);
    expect(error.details).toEqual([{ code: ErrorCodes.Platform.Unexpected }]);
    expect(error.errorId).toBe('7K3Q-9XMA');
    expect(error.isServerError).toBe(true);
  });
});

describe('fieldErrorsFor', () => {
  afterEach(() => i18n.changeLanguage('en'));

  it("puts each code's catalog message, with its params, on its camelCase field, and one without a field under ''", () => {
    expect(fieldErrorsFor(refusedSave)).toEqual({
      name: fill(en[NameTooLong], { max: 200 }),
      email: en[EmailTaken],
      '': en[SystemRole],
    });
    expect(hasFieldErrors(fieldErrorsFor(refusedSave))).toBe(true);
  });

  it('writes in the current language, or in the one asked for', async () => {
    const arabic = { name: fill(ar[NameTooLong], { max: 200 }), email: ar[EmailTaken], '': ar[SystemRole] };
    expect(fieldErrorsFor(refusedSave, 'ar')).toEqual(arabic);

    await i18n.changeLanguage('ar');
    expect(fieldErrorsFor(refusedSave)).toEqual(arabic);
  });

  it("shows the English `detail` for a code this build does not know, and keeps a field's first error", () => {
    const error = new ApiError(
      409,
      {
        status: 409,
        detail: 'A newer rule refused the email.',
        details: [
          { code: newerCode, field: 'Email' },
          { code: EmailTaken, field: 'Email' },
        ],
      },
      null,
    );

    expect(fieldErrorsFor(error)).toEqual({ email: 'A newer rule refused the email.' });
  });

  it('reads nested request paths as form paths', () => {
    const error = new ApiError(400, { status: 400, details: [{ code: ErrorCodes.Jobs.Run.Input.Invalid, field: 'input.batchSize' }] }, null);
    expect(fieldErrorsFor(error)).toEqual({ 'input.batchSize': en[ErrorCodes.Jobs.Run.Input.Invalid] });
  });

  it('gives a form answer without `details` one general message', () => {
    expect(fieldErrorsFor(new ApiError(422, { status: 422, codes: [EmailTaken] }, null))).toEqual({ '': en[EmailTaken] });
    expect(fieldErrorsFor(new ApiError(400, { status: 400 }, null))).toEqual({ '': statusMessage(400) });
    expect(hasFieldErrors({ '': 'x' })).toBe(false);
  });

  it('is undefined for what is not about the form: other statuses, a stale save, other errors', () => {
    expect(fieldErrorsFor(new ApiError(503, { status: 503, details: [{ code: TaxNumberUnavailable }] }, null))).toBeUndefined();
    expect(fieldErrorsFor(new ApiError(403, { status: 403, details: [{ code: ErrorCodes.Platform.Permission.Denied }] }, null))).toBeUndefined();
    expect(fieldErrorsFor(new ApiError(409, conflict, null))).toBeUndefined();
    expect(fieldErrorsFor(new NetworkError(new TypeError('offline')))).toBeUndefined();
    expect(fieldErrorsFor(new Error('x'))).toBeUndefined();
    expect(hasFieldErrors(undefined)).toBe(false);
  });
});

describe('problemMessage', () => {
  it('is the catalog message of the first code, in English or Arabic', () => {
    const outage = new ApiError(503, { status: 503, detail: 'English', details: [{ code: TaxNumberUnavailable }], errorId: 'K7Q2-9MZX' }, null);
    expect(problemMessage(outage)).toBe(en[TaxNumberUnavailable]);
    expect(problemMessage(outage, 'ar')).toBe(ar[TaxNumberUnavailable]);
    expect(problemMessage(new ApiError(409, { status: 409, codes: [EmailTaken] }, null), 'ar')).toBe(ar[EmailTaken]);
  });

  it("falls back to the English `detail` for an unknown code, else to the status's message", () => {
    expect(problemMessage(new ApiError(422, { status: 422, detail: 'Refused by a newer rule.', details: [{ code: newerCode }] }, null))).toBe(
      'Refused by a newer rule.',
    );
    expect(problemMessage(new ApiError(503, { status: 503, details: [{ code: newerCode }] }, null))).toBe(statusMessage(503));
    expect(problemMessage(new ApiError(500, { status: 500 }, null))).toBe(statusMessage(500));
    expect(problemMessage(new ApiError(500, { status: 500 }, null), 'ar')).toBe(statusMessage(500, 'ar'));
    expect(statusMessage(500, 'ar')).not.toBe(statusMessage(500, 'en'));
    expect(statusMessage(418)).toBe(i18n.t('common:errors.status.other', { lng: 'en' }));
  });

  it('says a network failure is one, and leaves other errors to the title', () => {
    expect(problemMessage(new NetworkError(new TypeError('offline')))).toBe(i18n.t('common:errors.network', { lng: 'en' }));
    expect(problemMessage(new Error('boom'))).toBeNull();
  });
});
