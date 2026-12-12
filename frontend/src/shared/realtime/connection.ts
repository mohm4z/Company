import { HttpTransportType, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { accessToken } from '@shared/api/httpClient';
import { env } from '@shared/config/env';
import { jitteredBackoff } from './retryPolicy';

/**
 * The part of a SignalR `HubConnection` the realtime client uses. A narrow interface so tests can pass a fake
 * (MSW does not proxy WebSockets).
 */
export interface RealtimeConnection {
  start(): Promise<void>;
  stop(): Promise<void>;
  invoke<T = unknown>(methodName: string, ...args: unknown[]): Promise<T>;
  // SignalR's own signature: handlers receive the event's arguments untyped.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  on(methodName: string, handler: (...args: any[]) => void): void;
  onreconnecting(callback: (error?: Error) => void): void;
  onreconnected(callback: (connectionId?: string) => void): void;
  onclose(callback: (error?: Error) => void): void;
}

export type RealtimeConnectionFactory = () => RealtimeConnection;

/** The hub refuses an empty token anyway; failing here skips a useless WebSocket and the reconnect policy retries. */
async function hubAccessToken(): Promise<string> {
  const token = await accessToken();
  if (!token) throw new Error('No session: the realtime connection waits for a token.');
  return token;
}

/**
 * The Notification hub connection (docs/plans/CACHING-REALTIME-PLAN.md §7, D8): WebSockets only and no negotiation, so no
 * sticky sessions are needed; the token comes from the same refresh-aware `accessToken()` as every API call (a new one
 * on each reconnect, after the server closed the connection because the old one expired); automatic reconnect forever
 * with jittered exponential backoff.
 */
export const createHubConnection: RealtimeConnectionFactory = () =>
  new HubConnectionBuilder()
    .withUrl(env.realtimeHubUrl, {
      transport: HttpTransportType.WebSockets,
      skipNegotiation: true,
      accessTokenFactory: hubAccessToken,
    })
    .withAutomaticReconnect(jitteredBackoff())
    .configureLogging(env.isDev ? LogLevel.Information : LogLevel.Warning)
    .build();
