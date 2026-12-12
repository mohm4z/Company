import { z } from 'zod';

/**
 * Typed, validated access to build-time settings. The only reader of import.meta.env.
 * Values are public: they are compiled into the bundle.
 */
const schema = z.object({
  VITE_APP_NAME: z.string().min(1).default('Company'),
  VITE_API_BASE_URL: z.string().min(1).default('/api'),
  VITE_AUTH_BASE_URL: z.string().min(1).default('/bff/auth'),
  VITE_IDENTITY_BASE_URL: z.string().min(1).default('/identity'),
  VITE_CLIENT_ERRORS_URL: z.string().min(1).default('/bff/client-errors'),
  VITE_REALTIME_HUB_URL: z.string().min(1).default('/hubs/notification'),
  VITE_DEFAULT_LOCALE: z.enum(['ar', 'en']).default('ar'),
  VITE_API_MOCKING: z
    .enum(['true', 'false'])
    .default('false')
    .transform((value) => value === 'true'),
});

const parsed = schema.safeParse(import.meta.env);

if (!parsed.success) {
  throw new Error(`Invalid environment configuration:\n${z.prettifyError(parsed.error)}`);
}

export const env = Object.freeze({
  appName: parsed.data.VITE_APP_NAME,
  apiBaseUrl: parsed.data.VITE_API_BASE_URL.replace(/\/$/, ''),
  authBaseUrl: parsed.data.VITE_AUTH_BASE_URL.replace(/\/$/, ''),
  /** Identity's sign-in pages (`/account/*`) through the gateway, same origin as the SPA. */
  identityBaseUrl: parsed.data.VITE_IDENTITY_BASE_URL.replace(/\/$/, ''),
  /** Web.Bff's endpoint for JavaScript errors of signed-in users (docs/plans/LOGGING-PLAN.md §10 "Browser errors"). */
  clientErrorsUrl: parsed.data.VITE_CLIENT_ERRORS_URL,
  /** The Notification hub (docs/plans/CACHING-REALTIME-PLAN.md §6): Web.Bff proxies it in development, the ingress in production. */
  realtimeHubUrl: parsed.data.VITE_REALTIME_HUB_URL,
  /** This build: package version + git short hash (`0.0.0+7438c48`), set by vite.config.ts. */
  appVersion: __APP_VERSION__,
  defaultLocale: parsed.data.VITE_DEFAULT_LOCALE,
  apiMocking: parsed.data.VITE_API_MOCKING,
  isDev: import.meta.env.DEV,
  isTest: import.meta.env.MODE === 'test',
});

export type Locale = typeof env.defaultLocale;
