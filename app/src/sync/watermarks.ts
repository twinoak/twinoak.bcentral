// The sync client's watermarks, per hub origin (P4-06; contract/sync-protocol.md "Watermark",
// "Client failover": "Watermarks are kept per hub"): the highest deviceSeq pulled for every
// device, the newest updatedAt pulled for the register and the incidents, the newest updatedAt
// this device has pushed, and the last SSE event id seen. Kept in the journal store's `meta`
// under `sync.<origin>`, so they live and die with the store they describe.

import { META_SYNC_PREFIX } from "../store/db.ts";
import type { JournalStore } from "../store/journalStore.ts";

export interface HubWatermarks {
  devices: Record<string, number>;
  registerSince: string | null;
  incidentsSince: string | null;
  // The newest updatedAt of the device rows pulled (P4-16: the keys the export carries).
  devicesSince: string | null;
  pushedSince: string | null;
  lastEventId: number | null;
}

export function emptyWatermarks(): HubWatermarks {
  return {
    devices: {},
    registerSince: null,
    incidentsSince: null,
    devicesSince: null,
    pushedSince: null,
    lastEventId: null,
  };
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

export function parseWatermarks(text: string | undefined): HubWatermarks {
  if (text === undefined) {
    return emptyWatermarks();
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return emptyWatermarks();
  }
  if (!isRecord(parsed)) {
    return emptyWatermarks();
  }
  const devices: Record<string, number> = {};
  if (isRecord(parsed["devices"])) {
    for (const [id, seq] of Object.entries(parsed["devices"])) {
      if (typeof seq === "number" && Number.isInteger(seq) && seq >= 0) {
        devices[id] = seq;
      }
    }
  }
  const timestamp = (value: unknown) => (typeof value === "string" ? value : null);
  const lastEventId = parsed["lastEventId"];
  return {
    devices,
    registerSince: timestamp(parsed["registerSince"]),
    incidentsSince: timestamp(parsed["incidentsSince"]),
    devicesSince: timestamp(parsed["devicesSince"]),
    pushedSince: timestamp(parsed["pushedSince"]),
    lastEventId: typeof lastEventId === "number" && lastEventId >= 0 ? lastEventId : null,
  };
}

export async function loadWatermarks(store: JournalStore, origin: string): Promise<HubWatermarks> {
  const stored = await store.getMeta(META_SYNC_PREFIX + origin);
  return parseWatermarks(typeof stored === "string" ? stored : undefined);
}

export async function saveWatermarks(
  store: JournalStore,
  origin: string,
  marks: HubWatermarks,
): Promise<void> {
  await store.putMeta(META_SYNC_PREFIX + origin, JSON.stringify(marks));
}

// The later of two RFC 3339 instants (null counts as the earliest).
export function laterOf(a: string | null, b: string | null): string | null {
  if (a === null) {
    return b;
  }
  if (b === null) {
    return a;
  }
  return Date.parse(b) > Date.parse(a) ? b : a;
}
