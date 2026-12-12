import { HttpResponse } from 'msw';
import messagesEn from '@shared/api/generated/errors/messages.en.json';
import type { ProblemDetailEntry, ProblemDetails } from '@shared/api/problemDetails';

/**
 * Problem Details answers in the shape every host writes (docs/plans/ERROR-HANDLING-PLAN.md §6, `ErrorProblems.Create`
 * in BB.Observability), for MSW handlers: `codes`, `details`, the English `detail` (the first error's catalog text),
 * `errors` on the form statuses (400 / 409 / 422), a trace id, plus any extension (`errorId`, ...).
 */

const titles: Readonly<Record<number, string>> = {
  400: 'Bad Request',
  401: 'Unauthorized',
  403: 'Forbidden',
  404: 'Not Found',
  409: 'Conflict',
  412: 'Precondition Failed',
  422: 'Unprocessable Content',
  428: 'Precondition Required',
  429: 'Too Many Requests',
  500: 'Internal Server Error',
  503: 'Service Unavailable',
};

const FORM_STATUSES = new Set([400, 409, 422]);

/** The English catalog text of an entry, as the backend fills it (`detail`, `errors`). */
function englishMessage(entry: ProblemDetailEntry): string {
  const template = (messagesEn as Record<string, string>)[entry.code] ?? '';
  return template.replace(/\{\{(\w+)\}\}/g, (_, name: string) => String(entry.params?.[name] ?? ''));
}

/** The body of a failed answer with these errors. */
export function problemBody(status: number, details: ProblemDetailEntry[], extra: Partial<ProblemDetails> = {}): ProblemDetails {
  const errors: Record<string, string[]> = {};
  if (FORM_STATUSES.has(status)) for (const entry of details) (errors[entry.field ?? ''] ??= []).push(englishMessage(entry));
  return {
    type: `https://tools.ietf.org/html/rfc9110#status.${status}`,
    title: titles[status] ?? 'Error',
    status,
    detail: details[0] ? englishMessage(details[0]) : undefined,
    codes: [...new Set(details.map((d) => d.code))],
    details,
    ...(FORM_STATUSES.has(status) ? { errors } : {}),
    traceId: '4bf92f3577b34da6a3ce929d0e0e4736',
    ...extra,
  };
}

/** An MSW response with that body (`application/problem+json`). */
export function problemResponse(status: number, details: ProblemDetailEntry[], extra: Partial<ProblemDetails> = {}, headers: Record<string, string> = {}) {
  return HttpResponse.json(problemBody(status, details, extra), { status, headers: { 'Content-Type': 'application/problem+json', ...headers } });
}
