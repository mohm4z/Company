import { ErrorCodes } from './generated/errors/errorCodes';
import {
  ApiError,
  CONCURRENCY_CONFLICT_CODE,
  fieldErrorsFor,
  IDEMPOTENCY_IN_PROGRESS_CODE,
  isConcurrencyConflict,
  isIdempotencyInProgress,
  problemCodes,
  toApiError,
  type ProblemDetails,
} from './problemDetails';

/** The answer of a stale save as the backend writes it (docs/plans/ERROR-HANDLING-PLAN.md §6). */
const conflict: ProblemDetails = {
  type: 'https://tools.ietf.org/html/rfc9110#section-15.5.10',
  title: 'Conflict',
  status: 409,
  detail: 'Someone else changed this record after you opened it.',
  codes: [ErrorCodes.Platform.Concurrency.Conflict],
  details: [{ code: ErrorCodes.Platform.Concurrency.Conflict }],
  errors: { '': ['Someone else changed this record after you opened it.'] },
  traceId: '0af7651916cd43dd8448eb211c80319c',
};

describe('problem details', () => {
  it('takes the platform codes from the generated catalog constants', () => {
    expect(CONCURRENCY_CONFLICT_CODE).toBe(ErrorCodes.Platform.Concurrency.Conflict);
    expect(IDEMPOTENCY_IN_PROGRESS_CODE).toBe(ErrorCodes.Platform.Idempotency.InProgress);
  });

  it('reads the codes of `codes` and of `details`, without repeats', () => {
    expect(problemCodes(conflict)).toEqual([ErrorCodes.Platform.Concurrency.Conflict]);
    expect(problemCodes({ details: [{ code: 'BUS-SAL-0001', field: 'Email' }, { code: 'VAL-SAL-0002', field: 'Name' }] })).toEqual([
      'BUS-SAL-0001',
      'VAL-SAL-0002',
    ]);
    expect(problemCodes({ codes: [ErrorCodes.Sales.Customer.Email.Taken] })).toEqual([ErrorCodes.Sales.Customer.Email.Taken]);
    expect(problemCodes({ status: 500 })).toEqual([]);
  });

  it('ignores members of the wrong shape', () => {
    expect(problemCodes({ codes: 'SYS-PLT-0002' as unknown as string[], details: [{} as never, null as never] })).toEqual([]);
    expect(new ApiError(400, { details: 'x' as never }, null).details).toEqual([]);
  });

  it('recognises a stale save by its code, from either member', () => {
    expect(isConcurrencyConflict(new ApiError(409, conflict, null))).toBe(true);
    expect(isConcurrencyConflict(new ApiError(409, { status: 409, details: [{ code: CONCURRENCY_CONFLICT_CODE }] }, null))).toBe(true);
    // Another 409 (an idempotency key still in use, a business conflict) is not a stale save.
    expect(isConcurrencyConflict(new ApiError(409, { status: 409, codes: [IDEMPOTENCY_IN_PROGRESS_CODE] }, null))).toBe(false);
    expect(isConcurrencyConflict(new ApiError(412, conflict, null))).toBe(false);
  });

  it('recognises a key still in use by its code', () => {
    const inProgress = new ApiError(409, { status: 409, details: [{ code: ErrorCodes.Platform.Idempotency.InProgress }] }, null);
    expect(isIdempotencyInProgress(inProgress)).toBe(true);
    expect(isIdempotencyInProgress(new ApiError(409, conflict, null))).toBe(false);
  });

  it('keeps the field messages of `errors` and maps known codes of `details` onto their field', () => {
    const error = new ApiError(
      409,
      {
        status: 409,
        codes: ['BUS-SAL-0001'],
        details: [
          { code: 'BUS-SAL-0001', field: 'Email' },
          { code: 'VAL-SAL-0002', field: 'Name', params: { max: 200 } },
        ],
        errors: { Email: ['Another customer already uses this email.'], Name: ['Name can be at most 200 characters.'] },
      },
      null,
    );

    expect(error.details[1]).toEqual({ code: 'VAL-SAL-0002', field: 'Name', params: { max: 200 } });
    expect(fieldErrorsFor(error, { 'VAL-SAL-0002': ['name', 'customers.form.nameTooLong'] })).toEqual({
      email: 'Another customer already uses this email.',
      name: 'customers.form.nameTooLong',
    });
    expect(fieldErrorsFor(new Error('x'), {})).toBeUndefined();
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
