// The box's own updates as the portal shows them (P5-11; contract BoxUpdates, BoxRelease,
// BoxUpdateStatus): which releases are listed, which may be installed, what the admin types
// while an operation is open, how far an install is. Pure: the card (BoxUpdatesCard.svelte)
// reads the list from the hub and the progress from the `box` event.

import { hasText, tText, type CheckedParams, type Params } from "../i18n/index.svelte.ts";
import type { BoxRelease, BoxUpdateState, BoxUpdateStatus } from "../sync/boxTypes.ts";

// Typed exactly to install while an operation is open: the contract's
// BoxUpdateInstallRequest.confirmOpenOperation, in the association's language whatever the
// screen's.
export const OPEN_OPERATION_PHRASE = "Indsatsen er åben — opdatér alligevel";

const RUNNING: readonly BoxUpdateState[] = ["downloading", "verifying", "writing", "rebooting"];

// An install is under way: nothing else is started, and the list is not read again.
export function updateRunning(update: BoxUpdateStatus | null | undefined): boolean {
  return update !== null && update !== undefined && RUNNING.includes(update.state);
}

// Newest first, as the box lists them. Test releases (prereleases) only when asked for — but
// the one the box runs is always in the list.
export function visibleReleases(releases: readonly BoxRelease[], showTest: boolean): BoxRelease[] {
  return releases.filter(
    (release) => showTest || !release.prerelease || release.state === "installed",
  );
}

export function hiddenTestReleases(releases: readonly BoxRelease[]): number {
  return releases.filter((release) => release.prerelease && release.state !== "installed").length;
}

// Newer and older both install by the same road; an older one is the admin's rollback.
export function installable(release: BoxRelease): boolean {
  return release.state === "newer" || release.state === "older";
}

export function phraseMatches(typed: string): boolean {
  return typed.trim() === OPEN_OPERATION_PHRASE;
}

// Whether the Install button of the confirmation is live.
export function installAllowed(operationOpen: boolean, typed: string): boolean {
  return !operationOpen || phraseMatches(typed);
}

// 0–100 for a download or a write with a known total; null when there is nothing to draw.
export function progressPercent(update: BoxUpdateStatus | null | undefined): number | null {
  const progress = update?.progress;
  if (progress === null || progress === undefined || !(progress.totalBytes > 0)) {
    return null;
  }
  const part = Math.floor((progress.doneBytes / progress.totalBytes) * 100);
  return Math.min(100, Math.max(0, part));
}

// Why the box refused or what failed (P5-19): the box sends a code beside its English sentence.
// The app's own sentence for the code when it has one (`box.updates.reason.<code>`), else the
// box's sentence as it came — never the key, and never nothing while the box said something.
// What is not shaped like a code is not looked up at all. A sentence of the app's that names
// something the caller has no value for (the version in the middle of an update, say) is not
// shown with a hole in it: the box's sentence is, which has the values in it.
// Since P5-21 every code of the contract has a sentence of the app's (a test walks the enum).
// Where the facts of the one failure matter (what the download said, how much space is free),
// the sentence ends in `({detail})`: the box's own sentence, in English. Without one the
// parentheses are left out.
export function updateReasonText<P extends Params>(
  code: string | null | undefined,
  sentence: string | null | undefined,
  params?: P & CheckedParams<P>,
): string {
  const fallback = sentence ?? "";
  if (code === null || code === undefined || !/^[a-z][a-z0-9_]{0,40}$/.test(code)) {
    return fallback;
  }
  const withDetail: Params = fallback === "" ? { ...params } : { ...params, detail: fallback };
  const key = `box.updates.reason.${code}`;
  const text = (hasText(key) ? tText({ key, params: withDetail }) : fallback).replace(
    / \(\{detail\}\)/,
    "",
  );
  return fallback !== "" && /\{\w+\}/.test(text) ? fallback : text;
}

// The code of a refused install, as the hub's error carries it (`details.reasonCode`).
export function refusalCode(details: Record<string, unknown>): string | null {
  const code = details["reasonCode"];
  return typeof code === "string" ? code : null;
}

// "734 MB": a bundle is hundreds of megabytes, and the uplink may be a phone.
export function megabytes(bytes: number | null | undefined): number | null {
  if (bytes === null || bytes === undefined || !(bytes >= 0)) {
    return null;
  }
  return Math.max(1, Math.round(bytes / 1_000_000));
}
