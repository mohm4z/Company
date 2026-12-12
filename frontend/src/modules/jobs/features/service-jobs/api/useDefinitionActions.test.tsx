import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import type { ReactNode } from 'react';
import { env } from '@shared/config/env';
import { ErrorCodes, IDEMPOTENCY_IN_PROGRESS_CODE, isApiError, NetworkError } from '@shared/api/problemDetails';
import { server } from '@test/setup';
import { useStartRunMutation } from './useDefinitionActions';

const base = `${env.apiBaseUrl}/jobs/sales`;
const request = { definitionId: 'sales.messaging.purge', request: { input: { olderThanDays: 30 }, runAtUtc: null } };

function renderStartRun() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  return renderHook(() => useStartRunMutation('sales'), { wrapper });
}

const inProgress = () =>
  HttpResponse.json(
    { status: 409, title: 'A request with this Idempotency-Key is still running.', codes: [IDEMPOTENCY_IN_PROGRESS_CODE] },
    { status: 409, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '1' } },
  );

describe('useStartRunMutation (PR 9 review finding 5)', () => {
  it('keeps the key through a lost answer and an in-progress 409, waits Retry-After, and starts a new key after success', async () => {
    const sent: { key: string | null; at: number }[] = [];
    const answers = [() => HttpResponse.error(), inProgress, () => HttpResponse.json({ runId: '91', statusUrl: '/api/jobs/sales/runs/91' }, { status: 202 })];
    server.use(
      http.post(`${base}/definitions/:id/runs`, ({ request: received }) => {
        sent.push({ key: received.headers.get('Idempotency-Key'), at: Date.now() });
        return (answers[sent.length - 1] ?? answers[2]!)();
      }),
    );
    const { result } = renderStartRun();

    // The answer is lost: the action is not over.
    let lost: unknown;
    await act(async () => {
      lost = await result.current.mutateAsync(request).catch((error: unknown) => error);
    });
    expect(lost).toBeInstanceOf(NetworkError);

    // The user presses again: the first request still runs (409 in progress); the hook waits Retry-After and sends the
    // same request with the same key again, which is accepted.
    let accepted: unknown;
    await act(async () => {
      accepted = await result.current.mutateAsync(request);
    });
    expect(accepted).toEqual({ runId: '91', statusUrl: '/api/jobs/sales/runs/91' });
    expect(sent).toHaveLength(3);
    expect(sent[0]!.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(sent.map((s) => s.key)).toEqual([sent[0]!.key, sent[0]!.key, sent[0]!.key]);
    expect(sent[2]!.at - sent[1]!.at).toBeGreaterThanOrEqual(900);

    // A deliberate new run of the same definition after the success is a new action: a new key.
    await act(async () => {
      await result.current.mutateAsync(request);
    });
    expect(sent).toHaveLength(4);
    expect(sent[3]!.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(sent[3]!.key).not.toBe(sent[0]!.key);
  });

  it('clears the key on a definite refusal, so the next press is a new action', async () => {
    const keys: (string | null)[] = [];
    server.use(
      http.post(`${base}/definitions/:id/runs`, ({ request: received }) => {
        keys.push(received.headers.get('Idempotency-Key'));
        return keys.length === 1
          ? HttpResponse.json(
              { status: 409, title: 'Conflict', codes: [ErrorCodes.Jobs.Definition.ManualRunDisabled] },
              { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
            )
          : HttpResponse.json({ runId: '92', statusUrl: '/api/jobs/sales/runs/92' }, { status: 202 });
      }),
    );
    const { result } = renderStartRun();

    let refused: unknown;
    await act(async () => {
      refused = await result.current.mutateAsync(request).catch((error: unknown) => error);
    });
    // A business conflict is final: not retried.
    expect(isApiError(refused) && refused.status).toBe(409);
    expect(keys).toHaveLength(1);

    await act(async () => {
      await result.current.mutateAsync(request);
    });
    expect(keys).toHaveLength(2);
    expect(keys[1]).not.toBe(keys[0]);
  });
});
