// What the screens say while a journal holds more than one open operation (P5-27,
// store/incidents.ts; contract/sync-protocol.md, "More than one open operation"): the one
// warning line of the switcher, the journal page and the board, and the sentences that name an
// operation. Two operations of one name — two devices that were apart each made "Strømsvigt" —
// are told apart by the time each has been open since, so every sentence that names one while
// more than one is open carries that time.

import { language, t } from "../i18n/index.svelte.ts";
import { isDrill, type OpenOperation } from "../store/incidents.ts";
import type { Incident } from "../store/types.ts";

// The time an operation has been open since, to the second (two made within one sync round are
// seconds apart), with the date in front when it is not on the day of `nowMs`.
export function formatOpenSince(timestamp: string, nowMs: number = Date.now()): string {
  const at = new Date(timestamp);
  if (at.toDateString() === new Date(nowMs).toDateString()) {
    return at.toLocaleTimeString(language(), { timeStyle: "medium" });
  }
  return at.toLocaleString(language(), { dateStyle: "medium", timeStyle: "medium" });
}

// An operation's name as the switcher's list says it: a drill reads "DRILL: name" (P1-05).
export function operationName(incident: Incident): string {
  return isDrill(incident) ? t("drill.incidentName", { name: incident.name }) : incident.name;
}

// "“Strømsvigt” (open since 19:02:11)".
export function namedSince(open: OpenOperation, nowMs: number = Date.now()): string {
  return t("journal.incident.openSince", {
    name: operationName(open.incident),
    time: formatOpenSince(open.openSince, nowMs),
  });
}

// "a, b and c" in the reader's language.
export function listOf(items: readonly string[]): string {
  return new Intl.ListFormat(language(), { style: "long", type: "conjunction" }).format(items);
}

// The warning line, or null while no more than one operation is open: each open operation with
// the time it has been open since, the open one first, and what to do about it.
export function severalOpenText(
  open: readonly OpenOperation[],
  nowMs: number = Date.now(),
): string | null {
  if (open.length < 2) {
    return null;
  }
  return t("journal.incident.severalOpen", {
    n: open.length,
    list: listOf(open.map((each) => namedSince(each, nowMs))),
  });
}

// An open operation in the switcher's list: its name alone while it is the only open one, with
// the time while more are open.
export function openOptionLabel(
  each: OpenOperation,
  open: readonly OpenOperation[],
  nowMs: number = Date.now(),
): string {
  const name = operationName(each.incident);
  return open.length < 2
    ? name
    : t("journal.incident.optionSince", {
        name,
        time: formatOpenSince(each.openSince, nowMs),
      });
}

// Why Create and Reopen are refused: the sentence names the open operation by the rule (the
// first of `open`), with its time while more than one is open. Null when none is open.
export function oneOpenText(
  open: readonly OpenOperation[],
  nowMs: number = Date.now(),
): string | null {
  const [first] = open;
  if (first === undefined) {
    return null;
  }
  return open.length < 2
    ? t("journal.incident.oneOpen", { name: first.incident.name })
    : t("journal.incident.oneOpenSince", {
        name: first.incident.name,
        time: formatOpenSince(first.openSince, nowMs),
      });
}
