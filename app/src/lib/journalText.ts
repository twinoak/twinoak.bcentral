// The words and times a journal row is rendered with, shared by the timeline (P1-01) and the
// print view (P1-04) so both say the same thing. Everything user-facing goes through t().

import { t, language } from "../i18n/index.svelte.ts";
import { isDrill } from "../store/incidents.ts";
import type { BatchCounters, StripItem } from "../store/journalView.ts";
import type { Incident, JournalEntry } from "../store/types.ts";
import type { CountSlot, Slot } from "./statusSlots.ts";

// The incident's name as every screen shows it: with the drill prefix in front for a drill
// (P1-05), the plain name otherwise.
export function incidentName(incident: Incident): string {
  return isDrill(incident) ? t("drill.incidentName", { name: incident.name }) : incident.name;
}

// The batch row's text as it went on the air: the body, or "ØVELSE body" in a drill.
export function batchText(body: string, drill: boolean): string {
  return drill ? t("journal.batch.textDrill", { body }) : body;
}

export function formatTime(timestamp: string): string {
  return new Date(timestamp).toLocaleTimeString(language(), { timeStyle: "medium" });
}

export function formatShortTime(timestamp: string): string {
  return new Date(timestamp).toLocaleTimeString(language(), { timeStyle: "short" });
}

export function formatDateTime(timestamp: string): string {
  return new Date(timestamp).toLocaleString(language(), {
    dateStyle: "medium",
    timeStyle: "medium",
  });
}

// A row's tooltip: the full date and time, and who recorded the entry (the operator has no
// column of its own on a slip; the print view keeps one).
export function recordedBy(entry: JournalEntry): string {
  return `${formatDateTime(entry.timestamp)} · ${entry.operator}`;
}

// One segment of the strip: the status and its time, or "waiting" with the latest attempt.
// While the outbox or the queue holds the message, its own progress text replaces the
// waiting / pending segment (the print view passes null: nothing is in flight on paper).
// Since P3-03 the screen shows the strip as the status column's symbols (slotText below);
// these words are the print view's.
export function stripText(item: StripItem, inflightText: string | null): string {
  if ((item.kind === "waiting" || item.kind === "pending") && inflightText !== null) {
    return inflightText;
  }
  if (item.kind === "waiting") {
    return item.attempt === null
      ? t("journal.strip.waiting")
      : t("journal.strip.waitingAttempt", { attempt: item.attempt });
  }
  const label = t(`journal.status.${item.kind}`);
  return item.at === null ? label : `${label} ${formatShortTime(item.at)}`;
}

// What a slot of the status column says in its tooltip (P3-03): "Delivered 12.21", "Not yet
// delivered", "Not yet delivered: waiting (attempt 2/3)" on the clock — while the outbox or
// the queue holds the message its own progress text is the detail, as on the strip — "Given
// up 12.30 · no ack after 3 attempts" on the cross (the radio's detail or the operator's
// reason). No time is shown anywhere but here and in the history. Only a radio message has
// slots (P3-07); the words of a manual given-up are its reason in the history.
export function slotText(slot: Slot, inflightText: string | null): string {
  if (slot.shape === "cross") {
    return withDetail(
      t("journal.slot.givenUp", { time: formatShortTime(slot.at ?? "") }),
      slot.text,
    );
  }
  if (slot.shape === "clock") {
    const detail =
      inflightText ??
      (slot.attempt === null
        ? t("journal.strip.waiting")
        : t("journal.strip.waitingAttempt", { attempt: slot.attempt }));
    return t("journal.slot.notDeliveredDetail", { detail });
  }
  if (slot.shape === "hollow") {
    if (slot.name === "sent" && inflightText !== null) {
      return t("journal.slot.notSentDetail", { detail: inflightText });
    }
    return t(`journal.slot.not.${slot.name}`);
  }
  return t(`journal.slot.at.${slot.name}`, { time: formatShortTime(slot.at ?? "") });
}

function withDetail(sentence: string, detail: string | null): string {
  return detail === null || detail === "" ? sentence : `${sentence} · ${detail}`;
}

// A batch row's count slot: "23 of 25 delivered".
export function countSlotText(slot: CountSlot): string {
  return t(`journal.slot.count.${slot.name}`, { n: slot.n, total: slot.total });
}

// "25 sent · 23 delivered · 1 given up"; zero counters omitted.
export function countersText(counters: BatchCounters): string {
  const parts: string[] = [];
  for (const key of ["pending", "sent", "delivered", "given_up"] as const) {
    const n = key === "given_up" ? counters.givenUp : counters[key];
    if (n > 0) {
      parts.push(t(`journal.batch.counter.${key}`, { n }));
    }
  }
  return parts.join(" · ");
}

// What a history line says: for a status change the status, then its text (the radio's
// detail or the operator's reason) when there is one. For an old resend note, its text.
export function historyDetail(entry: JournalEntry): string {
  if (entry.type !== "status_change") {
    return entry.text ?? "";
  }
  const status = t(`journal.status.${entry.newStatus ?? "pending"}`);
  if (entry.text === undefined || entry.text === "") {
    return status;
  }
  return `${status} · ${entry.text}`;
}
