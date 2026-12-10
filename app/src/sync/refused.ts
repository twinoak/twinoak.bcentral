// The list of what a hub refused, as the device's database keeps it (P5-24): the journal
// store's `meta` under META_REFUSED, so it survives a reload and dies with the store it
// describes. The sync client reads it once per page load and writes it after every push that
// changed it. A row that does not read as a rejection (an older or a damaged list) is left out;
// a row without `hub` (written before P5-28) is read as it is and names no hub.

import { META_REFUSED } from "../store/db.ts";
import type { JournalStore } from "../store/journalStore.ts";
import type { Rejection } from "./syncClient.svelte.ts";

const KINDS: readonly string[] = ["entry", "incident", "register", "device"];

function isRejection(value: unknown): value is Rejection {
  if (typeof value !== "object" || value === null) {
    return false;
  }
  const row = value as Record<string, unknown>;
  return (
    typeof row["id"] === "string" &&
    typeof row["kind"] === "string" &&
    KINDS.includes(row["kind"]) &&
    typeof row["reason"] === "string" &&
    (row["at"] === null || typeof row["at"] === "string") &&
    typeof row["text"] === "string" &&
    typeof row["refusedAt"] === "string" &&
    !Number.isNaN(Date.parse(row["refusedAt"])) &&
    (row["hub"] === undefined || typeof row["hub"] === "string")
  );
}

export function parseRefused(text: string | undefined): Rejection[] {
  if (text === undefined) {
    return [];
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return [];
  }
  if (!Array.isArray(parsed)) {
    return [];
  }
  return parsed.filter(isRejection).map((row) => ({
    id: row.id,
    kind: row.kind,
    reason: row.reason,
    at: row.at,
    text: row.text,
    refusedAt: row.refusedAt,
    // Which hub refused it (P5-28); a row written before that has none.
    ...(row.hub === undefined ? {} : { hub: row.hub }),
  }));
}

export async function loadRefused(store: JournalStore): Promise<Rejection[]> {
  const stored = await store.getMeta(META_REFUSED);
  return parseRefused(typeof stored === "string" ? stored : undefined);
}

export async function saveRefused(store: JournalStore, rows: readonly Rejection[]): Promise<void> {
  if (rows.length === 0) {
    await store.deleteMeta(META_REFUSED);
    return;
  }
  await store.putMeta(META_REFUSED, JSON.stringify(rows));
}
