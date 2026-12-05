// The hubs a client knows and the failover rule, pure (P4-06; contract/sync-protocol.md
// "Client failover"): the origin the app was loaded from first, then what that hub announces
// in `/auth/me` → `hubs`, then the settings' "additional hubs" — below the announced list,
// never above it. A hub is unreachable after 3 failed attempts within 30 seconds; while on a
// fallback the higher hubs are probed every 30 seconds and the first that answers is returned
// to. The numbers are the contract's and live here once.

export const FAILURES_TO_UNREACHABLE = 3;
export const FAILURE_WINDOW_MS = 30_000;
export const PROBE_INTERVAL_MS = 30_000;
// The stream's heartbeat (every 15 s) and how many a client misses before it reopens.
export const HEARTBEAT_MS = 15_000;
export const MISSED_HEARTBEATS = 2;
// "Last synced" is stale after this long without a heartbeat or an event.
export const STALE_AFTER_MS = 120_000;

export type HubRole = "box" | "internet";

// The contract's HubLink.
export interface HubLink {
  url: string;
  role: HubRole;
  name: string;
  hubId: string;
}

export interface KnownHub {
  origin: string;
  // The role as announced, or null for an additional hub the settings named by hand.
  role: HubRole | null;
  name: string | null;
}

export function normalizeOrigin(url: string): string | null {
  try {
    const parsed = new URL(url.trim());
    if (parsed.protocol !== "https:" && parsed.protocol !== "http:") {
      return null;
    }
    return parsed.origin;
  } catch {
    return null;
  }
}

// The list in priority order, without repeats: own origin, the announced hubs in their order,
// the additional ones. The announced entry for the own origin, when there is one, gives it
// its role and name.
export function hubList(
  ownOrigin: string,
  announced: readonly HubLink[],
  additional: readonly string[],
): KnownHub[] {
  const own = normalizeOrigin(ownOrigin) ?? ownOrigin;
  const list: KnownHub[] = [];
  const seen = new Set<string>();
  const add = (origin: string, role: HubRole | null, name: string | null) => {
    if (seen.has(origin)) {
      return;
    }
    seen.add(origin);
    list.push({ origin, role, name });
  };
  const ownLink = announced.find((link) => normalizeOrigin(link.url) === own);
  add(own, ownLink?.role ?? null, ownLink?.name ?? null);
  for (const link of announced) {
    const origin = normalizeOrigin(link.url);
    if (origin !== null) {
      add(origin, link.role, link.name);
    }
  }
  for (const url of additional) {
    const origin = normalizeOrigin(url);
    if (origin !== null) {
      add(origin, null, null);
    }
  }
  return list;
}

// The failed attempts of one hub within the window, newest last.
export function recordFailure(failures: readonly number[], nowMs: number): number[] {
  return [...failures.filter((at) => nowMs - at < FAILURE_WINDOW_MS), nowMs];
}

export function isUnreachable(failures: readonly number[], nowMs: number): boolean {
  return failures.filter((at) => nowMs - at < FAILURE_WINDOW_MS).length >= FAILURES_TO_UNREACHABLE;
}

// The retry delay after `attempt` consecutive failures (from 1): 1, 2, 4 … seconds, capped.
// Three quick retries put a dead hub past the failover rule in a few seconds; a dead list of
// hubs is tried every half minute, which is also the probe interval.
export const BACKOFF_MAX_MS = 30_000;

export function backoffMs(attempt: number): number {
  return Math.min(BACKOFF_MAX_MS, 1000 * 2 ** Math.max(0, attempt - 1));
}

// The hubs above `active` in the list: the ones to probe while on a fallback.
export function higherHubs(hubs: readonly KnownHub[], active: string): KnownHub[] {
  const index = hubs.findIndex((hub) => hub.origin === active);
  return index <= 0 ? [] : hubs.slice(0, index);
}

// The next hub below `active`, or null at the end of the list.
export function nextHub(hubs: readonly KnownHub[], active: string | null): KnownHub | null {
  if (active === null) {
    return hubs[0] ?? null;
  }
  const index = hubs.findIndex((hub) => hub.origin === active);
  return index === -1 ? (hubs[0] ?? null) : (hubs[index + 1] ?? null);
}
