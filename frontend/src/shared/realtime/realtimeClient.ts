import type { RealtimeConnection, RealtimeConnectionFactory } from './connection';
import { hubContract, type RealtimeChange, type SubscribeResult, type SubscribeStatus } from './contract';
import { reconnectDelay } from './retryPolicy';

export type RealtimeListener = (change: RealtimeChange) => void;

/** `stopped`: not wanted (signed out). `connecting`: first start or a restart after a close. */
export type RealtimeState = 'stopped' | 'connecting' | 'connected' | 'reconnecting';

/** `pending`: not subscribed on the current connection (yet). `error`: the call failed; retried on the next connection. */
export type TopicStatus = SubscribeStatus | 'pending' | 'error';

export interface RealtimeClientOptions {
  createConnection: RealtimeConnectionFactory;
  /** Messages may have been missed (after a reconnect, on `resync`): refetch everything shown. */
  onResync: () => void;
  /** A topic subscription was answered; `forbidden` / `unknown` are expected, not errors. */
  onSubscribeResult?: (topic: string, status: TopicStatus) => void;
  /** Delay before start attempt n (0-based) after a failed start or a closed connection. */
  retryDelay?: (retryCount: number) => number;
  now?: () => number;
}

interface TopicEntry {
  /** One per mounted `useRealtimeTopic`: the subscription is ref-counted, the server sees one per connection. */
  listeners: Set<RealtimeListener>;
  status: TopicStatus;
  /** When the server confirmed the subscription on the current connection; null while not subscribed. */
  coveredSince: number | null;
  /** Number of the last Subscribe / Unsubscribe sent: an older answer is ignored (the hub runs them in order). */
  request: number;
}

/**
 * The browser's single connection to the Notification hub (docs/plans/CACHING-REALTIME-PLAN.md §7). Framework-free so it can
 * be tested with a fake connection; `RealtimeProvider` (app/providers) starts it when the user is signed in, stops it
 * on sign-out, and invalidates React Query queries from its callbacks.
 *
 * - Topics are ref-counted: the first listener sends `Subscribe`, the last one leaving sends `Unsubscribe`.
 * - Groups belong to a connection, so every (re)connection subscribes all active topics again, then calls `onResync`
 *   (changes sent while disconnected were lost).
 * - SignalR reconnects by itself (jittered backoff, forever). A start that fails, or a connection closed without a
 *   reconnect, is retried here with the same delays while the client is wanted.
 */
export class RealtimeClient {
  private readonly topics = new Map<string, TopicEntry>();
  private readonly retryDelay: (retryCount: number) => number;
  private readonly now: () => number;
  private connection: RealtimeConnection | null = null;
  private currentState: RealtimeState = 'stopped';
  private startAttempts = 0;
  private retryTimer: ReturnType<typeof setTimeout> | undefined;
  /** Connected at least once since start(): a later connection is a recovery (resync). */
  private connectedBefore = false;

  constructor(private readonly options: RealtimeClientOptions) {
    this.retryDelay = options.retryDelay ?? ((retryCount) => reconnectDelay(retryCount));
    this.now = options.now ?? Date.now;
  }

  get state(): RealtimeState {
    return this.currentState;
  }

  /** Opens the connection (signed in). Does nothing when already started. */
  start(): void {
    if (this.connection) return;
    const connection = this.options.createConnection();
    this.connection = connection;
    connection.on(hubContract.changed, (change: RealtimeChange) => this.dispatch(change));
    connection.on(hubContract.resync, () => {
      if (this.connection === connection) this.options.onResync();
    });
    connection.onreconnecting(() => {
      if (this.connection !== connection) return;
      this.currentState = 'reconnecting';
      this.forgetSubscriptions();
    });
    connection.onreconnected(() => {
      if (this.connection === connection) void this.connected(connection);
    });
    connection.onclose(() => {
      // Closed for good (e.g. the server ended it without allowing a reconnect): start again while wanted.
      if (this.connection !== connection) return;
      this.forgetSubscriptions();
      this.scheduleStart(connection);
    });
    void this.tryStart(connection);
  }

  /** Closes the connection (signed out). Topics stay registered and are subscribed again on the next start. */
  stop(): void {
    const connection = this.connection;
    if (!connection) return;
    this.connection = null;
    clearTimeout(this.retryTimer);
    this.currentState = 'stopped';
    this.startAttempts = 0;
    this.connectedBefore = false;
    this.forgetSubscriptions();
    void connection.stop().catch(() => undefined);
  }

  /** Adds a listener for a topic; returns the function that removes it. */
  subscribe(topic: string, listener: RealtimeListener): () => void {
    let entry = this.topics.get(topic);
    if (!entry) {
      entry = { listeners: new Set(), status: 'pending', coveredSince: null, request: 0 };
      this.topics.set(topic, entry);
    }
    const target = entry;
    const wasInactive = target.listeners.size === 0;
    target.listeners.add(listener);
    if (wasInactive && this.currentState === 'connected' && this.connection) void this.subscribeOnServer(this.connection, topic, target);

    return () => {
      if (!target.listeners.delete(listener) || target.listeners.size > 0) return;
      target.request++;
      target.status = 'pending';
      target.coveredSince = null;
      if (this.currentState === 'connected' && this.connection) {
        void this.connection.invoke(hubContract.unsubscribe, topic).catch(() => undefined);
      }
    };
  }

  /** Number of listeners of a topic (0 = not subscribed). */
  listenerCount(topic: string): number {
    return this.topics.get(topic)?.listeners.size ?? 0;
  }

  topicStatus(topic: string): TopicStatus {
    return this.topics.get(topic)?.status ?? 'pending';
  }

  /**
   * True when data loaded at `dataUpdatedAt` is kept current by this topic: the connection is up and the subscription
   * was confirmed before the data arrived, so any later change would have invalidated it.
   */
  isCovered(topic: string, dataUpdatedAt: number): boolean {
    const entry = this.topics.get(topic);
    return (
      this.currentState === 'connected' &&
      entry?.status === 'ok' &&
      entry.listeners.size > 0 &&
      entry.coveredSince !== null &&
      dataUpdatedAt >= entry.coveredSince
    );
  }

  private async tryStart(connection: RealtimeConnection): Promise<void> {
    if (this.connection !== connection) return;
    this.currentState = 'connecting';
    try {
      await connection.start();
    } catch {
      this.scheduleStart(connection);
      return;
    }
    if (this.connection !== connection) return; // stopped while starting
    this.startAttempts = 0;
    await this.connected(connection);
  }

  private scheduleStart(connection: RealtimeConnection): void {
    if (this.connection !== connection) return;
    this.currentState = 'connecting';
    clearTimeout(this.retryTimer);
    this.retryTimer = setTimeout(() => void this.tryStart(connection), this.retryDelay(this.startAttempts++));
  }

  private async connected(connection: RealtimeConnection): Promise<void> {
    this.currentState = 'connected';
    const recovered = this.connectedBefore;
    this.connectedBefore = true;
    const active = [...this.topics].filter(([, entry]) => entry.listeners.size > 0);
    await Promise.all(active.map(([topic, entry]) => this.subscribeOnServer(connection, topic, entry)));
    // Subscribed again first, then refetch: a change made during the refetch still arrives.
    if (recovered && this.connection === connection) this.options.onResync();
  }

  private async subscribeOnServer(connection: RealtimeConnection, topic: string, entry: TopicEntry): Promise<void> {
    const request = ++entry.request;
    entry.status = 'pending';
    entry.coveredSince = null;
    let status: TopicStatus;
    try {
      const result = await connection.invoke<SubscribeResult>(hubContract.subscribe, topic);
      status = result?.status ?? 'error';
    } catch {
      status = 'error';
    }
    if (entry.request !== request || this.connection !== connection) return;
    entry.status = status;
    entry.coveredSince = status === 'ok' ? this.now() : null;
    this.options.onSubscribeResult?.(topic, status);
  }

  /** Group memberships end with the connection. */
  private forgetSubscriptions(): void {
    for (const entry of this.topics.values()) {
      entry.request++;
      entry.status = 'pending';
      entry.coveredSince = null;
    }
  }

  private dispatch(change: RealtimeChange): void {
    const entry = change && this.topics.get(change.topic);
    if (!entry) return;
    for (const listener of [...entry.listeners]) {
      try {
        listener(change);
      } catch {
        // One screen's failing listener must not stop the others.
      }
    }
  }
}
