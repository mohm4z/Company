import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useAuth } from '@app/auth/useAuth';
import { env } from '@shared/config/env';
import { createHubConnection, RealtimeClient, RealtimeContext, type RealtimeConnectionFactory, type TopicStatus } from '@shared/realtime';

function logSubscribeResult(topic: string, status: TopicStatus) {
  // forbidden / unknown are expected (a screen of a user without the topic's permission): no error, nothing shown.
  if (env.isDev && status !== 'ok') console.debug(`[realtime] ${topic}: ${status}`);
}

/**
 * The realtime connection to the Notification hub (docs/plans/CACHING-REALTIME-PLAN.md §7). Inside the auth and query
 * providers: connected only while a user is signed in, closed on sign-out; after a reconnect or a `resync` every
 * active query refetches (changes sent meanwhile were lost). Screens use `useRealtimeTopic`.
 */
export function RealtimeProvider({ children, createConnection = createHubConnection }: { children: ReactNode; createConnection?: RealtimeConnectionFactory }) {
  const queryClient = useQueryClient();
  const { isAuthenticated } = useAuth();
  const [client] = useState(
    () =>
      new RealtimeClient({
        createConnection,
        onResync: () => void queryClient.invalidateQueries(),
        onSubscribeResult: logSubscribeResult,
      }),
  );

  useEffect(() => {
    if (!isAuthenticated) return;
    client.start();
    return () => client.stop();
  }, [client, isAuthenticated]);

  return <RealtimeContext value={client}>{children}</RealtimeContext>;
}
