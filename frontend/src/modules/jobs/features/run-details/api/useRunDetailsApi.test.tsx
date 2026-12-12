import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import type { ReactNode } from 'react';
import { env } from '@shared/config/env';
import { ErrorCodes, IDEMPOTENCY_IN_PROGRESS_CODE, isApiError, NetworkError } from '@shared/api/problemDetails';
import { server } from '@test/setup';
import { useRunActionMutation } from './useRunDetailsApi';

const base = `${env.apiBaseUrl}/jobs/sales`;

function renderRunAction() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  return renderHook(() => useRunActionMutation('sales', '77'), { wrapper });
}

const problem = (code: string, headers: Record<string, string> = {}) =>
  HttpResponse.json({ status: 409, title: 'Conflict', codes: [code], details: [{ code }] }, { status: 409, headers: { 'Content-Type': 'application/problem+json', ...headers } });

describe('useRunActionMutation (PR 9 review finding 5)', () => {
  it('keeps the key through a lost answer and an in-progress 409, waits Retry-After, and starts a new key after success', async () => {
    const sent: { key: string | null; at: number }[] = [];
    const answers = [
      () => HttpResponse.error(),
      () => problem(IDEMPOTENCY_IN_PROGRESS_CODE, { 'Retry-After': '1' }),
      () => HttpResponse.json({ runId: '77', statusUrl: '/api/jobs/sales/runs/77' }, { status: 202 }),
    ];
    server.use(
      http.get(`${base}/runs/:runId`, () => HttpResponse.json({})),
      http.post(`${base}/runs/:runId/retry`, ({ request }) => {
        sent.push({ key: request.headers.get('Idempotency-Key'), at: Date.now() });
        return (answers[sent.length - 1] ?? answers[2]!)();
      }),
    );
    const { result } = renderRunAction();

    let lost: unknown;
    await act(async () => {
      lost = await result.current.mutateAsync('retry').catch((error: unknown) => error);
    });
    expect(lost).toBeInstanceOf(NetworkError);

    await act(async () => {
      await result.current.mutateAsync('retry');
    });
    expect(sent).toHaveLength(3);
    expect(new Set(sent.map((s) => s.key))).toEqual(new Set([sent[0]!.key]));
    expect(sent[0]!.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(sent[2]!.at - sent[1]!.at).toBeGreaterThanOrEqual(900);

    // A new retry after the success (the run failed again) is a new action.
    await act(async () => {
      await result.current.mutateAsync('retry');
    });
    expect(sent[3]!.key).not.toBe(sent[0]!.key);
  });

  it('gives up waiting after a few in-progress answers but keeps the key for the next press', async () => {
    const keys: (string | null)[] = [];
    server.use(
      http.get(`${base}/runs/:runId`, () => HttpResponse.json({})),
      http.post(`${base}/runs/:runId/cancel`, ({ request }) => {
        keys.push(request.headers.get('Idempotency-Key'));
        return problem(IDEMPOTENCY_IN_PROGRESS_CODE, { 'Retry-After': '0' });
      }),
    );
    const { result } = renderRunAction();

    let error: unknown;
    await act(async () => {
      error = await result.current.mutateAsync('cancel').catch((e: unknown) => e);
    });
    expect(isApiError(error) && error.codes).toEqual([IDEMPOTENCY_IN_PROGRESS_CODE]);
    expect(keys.length).toBeGreaterThan(1);
    await act(async () => {
      await result.current.mutateAsync('cancel').catch(() => undefined);
    });
    expect(new Set(keys)).toEqual(new Set([keys[0]]));
  });

  it('clears the key on a terminal business conflict (the run is no longer cancellable)', async () => {
    const keys: (string | null)[] = [];
    server.use(
      http.get(`${base}/runs/:runId`, () => HttpResponse.json({})),
      http.post(`${base}/runs/:runId/cancel`, ({ request }) => {
        keys.push(request.headers.get('Idempotency-Key'));
        return problem(ErrorCodes.Jobs.Run.NotCancellable);
      }),
    );
    const { result } = renderRunAction();

    await act(async () => {
      await result.current.mutateAsync('cancel').catch(() => undefined);
    });
    expect(keys).toHaveLength(1);
    await act(async () => {
      await result.current.mutateAsync('cancel').catch(() => undefined);
    });
    expect(keys).toHaveLength(2);
    expect(keys[1]).not.toBe(keys[0]);
  });
});
