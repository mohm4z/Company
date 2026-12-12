/**
 * What the browser sees of the Notification hub. Same strings as the backend's `NotificationHubContract`
 * (backend/Platform/Notification/src/Notification.Contracts/Hub), docs/plans/CACHING-REALTIME-PLAN.md §6 "Hub".
 */
export const hubContract = {
  /** Client → server: `Subscribe(topic)` → {@link SubscribeResult}. */
  subscribe: 'Subscribe',
  /** Client → server: `Unsubscribe(topic)` → {@link SubscribeResult}. */
  unsubscribe: 'Unsubscribe',
  /** Server → client: {@link RealtimeChange}. */
  changed: 'changed',
  /** Server → client, no payload: messages may have been missed, refetch everything shown. */
  resync: 'resync',
} as const;

/** `ok`: subscribed. `forbidden`: none of the topic's permissions. `unknown`: no service declares the topic. */
export type SubscribeStatus = 'ok' | 'forbidden' | 'unknown';

export interface SubscribeResult {
  status: SubscribeStatus;
}

/** A thin "something changed" message: ids only, never data. The screen refetches through the API. */
export interface RealtimeChange {
  /** `{service}.{entities}`, e.g. `inventory.warehouses`. */
  topic: string;
  entityType: string;
  /** Null when the whole topic changed (e.g. a republish). */
  entityId: string | null;
  kind: 'Created' | 'Updated' | 'Deleted' | 'Changed';
  occurredAt: string;
}
