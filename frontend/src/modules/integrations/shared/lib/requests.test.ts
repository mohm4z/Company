import { ApiError, ErrorCodes } from '@shared/api/problemDetails';
import { isStale } from './requests';

describe('isStale', () => {
  it('is true for a 412, with or without its platform code', () => {
    expect(isStale(new ApiError(412, { status: 412, codes: [ErrorCodes.Platform.Precondition.Failed] }, null))).toBe(true);
    expect(isStale(new ApiError(412, { status: 412 }, null))).toBe(true);
  });

  it('is true for a concurrency conflict', () => {
    expect(isStale(new ApiError(409, { status: 409, codes: [ErrorCodes.Platform.Concurrency.Conflict] }, null))).toBe(true);
  });

  it('is false for other refusals', () => {
    expect(isStale(new ApiError(409, { status: 409, codes: [ErrorCodes.Integration.AsyncRequest.State.Wrong] }, null))).toBe(false);
    expect(isStale(new ApiError(428, { status: 428, codes: [ErrorCodes.Platform.Precondition.Required] }, null))).toBe(false);
    expect(isStale(new Error('network'))).toBe(false);
  });
});
