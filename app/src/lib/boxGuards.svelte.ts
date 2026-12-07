// Two guards on Settings → Box (P5-03), in front of what cannot be taken back.
//
// The factory reset wipes the journal, so it wants an export downloaded from this browser within
// the last ten minutes, or the typed phrase "uden eksport" — beside the two words and the button
// the contract asks for. The time of the last export is held in memory: a reload asks for a new
// one, which costs a click. An export of the drills only does not count: it holds none of the
// real journal.
//
// "Renew now" runs lego whatever the days left, and Let's Encrypt allows five duplicate
// certificates a week: with more than sixty days left the first press only asks, and a second
// within a minute goes through.

export const EXPORT_FRESH_MS = 10 * 60_000;
export const RESET_PHRASE = "factory reset";
// The same words in both languages, like the phrase above: what is typed is compared exactly.
export const WITHOUT_EXPORT_PHRASE = "uden eksport";

export const RENEW_FREELY_DAYS = 60;
export const RENEW_AGAIN_MS = 60_000;

let exportedAtMs: number | null = $state(null);

// When the journal was last downloaded from this browser, or null since the page was loaded.
export function lastExportAt(): number | null {
  return exportedAtMs;
}

// Called by store/index.ts exportJournal with the scope it downloaded (absent: everything).
export function noteExport(scope: { drill: boolean } | undefined, atMs: number): void {
  if (scope?.drill !== true) {
    exportedAtMs = atMs;
  }
}

export function exportIsFresh(exportedAt: number | null, nowMs: number): boolean {
  return exportedAt !== null && nowMs - exportedAt <= EXPORT_FRESH_MS;
}

export interface ResetInput {
  confirm: string;
  presenceOpen: boolean;
  exportedAt: number | null;
  withoutExport: string;
  nowMs: number;
}

export function resetAllowed(input: ResetInput): boolean {
  return (
    input.confirm === RESET_PHRASE &&
    input.presenceOpen &&
    (exportIsFresh(input.exportedAt, input.nowMs) || input.withoutExport === WITHOUT_EXPORT_PHRASE)
  );
}

// Whether a press on "Renew now" goes through: at once with sixty days left or fewer (or no
// certificate), else only as the second press within a minute of `askedAt`, the first one.
export function renewalAllowed(
  daysLeft: number | null,
  askedAt: number | null,
  nowMs: number,
): boolean {
  if (daysLeft === null || daysLeft <= RENEW_FREELY_DAYS) {
    return true;
  }
  return askedAt !== null && nowMs - askedAt <= RENEW_AGAIN_MS;
}
