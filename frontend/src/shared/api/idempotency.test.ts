import { ErrorCodes } from './generated/errors/errorCodes';
import { createIdempotencyKeys, endsIdempotentAction, IDEMPOTENCY_HEADER } from './idempotency';
import { ApiError, IDEMPOTENCY_IN_PROGRESS_CODE, NetworkError, parseRetryAfter } from './problemDetails';

describe('idempotency keys', () => {
  const sequence = () => {
    let n = 0;
    return () => `key-${++n}`;
  };

  it('sends the same key again for the same values', () => {
    const keys = createIdempotencyKeys(sequence());

    expect(keys.headersFor({ name: 'A' })[IDEMPOTENCY_HEADER]).toBe('key-1');
    expect(keys.headersFor({ name: 'A' })[IDEMPOTENCY_HEADER]).toBe('key-1');
  });

  it('starts a new key when the values change', () => {
    const keys = createIdempotencyKeys(sequence());

    keys.headersFor({ name: 'A' });

    expect(keys.headersFor({ name: 'B' })[IDEMPOTENCY_HEADER]).toBe('key-2');
  });

  it('starts a new key after a successful create, even for the same values', () => {
    const keys = createIdempotencyKeys(sequence());

    keys.headersFor({ name: 'A' });
    keys.reset();

    expect(keys.headersFor({ name: 'A' })[IDEMPOTENCY_HEADER]).toBe('key-2');
  });
});

describe('endsIdempotentAction and Retry-After', () => {
  it('keeps the key for a lost answer and an in-progress 409, ends the action on any other 4xx', () => {
    const inProgress = new ApiError(409, { status: 409, codes: [IDEMPOTENCY_IN_PROGRESS_CODE] }, null, 1000);
    expect(endsIdempotentAction(new NetworkError(new Error('offline')))).toBe(false);
    expect(endsIdempotentAction(new ApiError(503, { status: 503 }, null))).toBe(false);
    expect(endsIdempotentAction(inProgress)).toBe(false);
    expect(endsIdempotentAction(new ApiError(409, { status: 409, codes: [ErrorCodes.Jobs.Run.NotRetryable] }, null))).toBe(true);
    expect(endsIdempotentAction(new ApiError(400, { status: 400 }, null))).toBe(true);
  });

  it('reads Retry-After as seconds or an HTTP date', () => {
    expect(parseRetryAfter('1')).toBe(1000);
    expect(parseRetryAfter(null)).toBeNull();
    expect(parseRetryAfter('soon')).toBeNull();
    const now = Date.parse('2026-12-11T10:00:00Z');
    expect(parseRetryAfter('Fri, 11 Dec 2026 10:00:05 GMT', now)).toBe(5000);
  });
});
