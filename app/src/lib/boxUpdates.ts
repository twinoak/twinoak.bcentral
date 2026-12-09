// The box's own updates as the portal shows them (P5-11; contract BoxUpdates, BoxRelease,
// BoxUpdateStatus): which releases are listed, which may be installed, what the admin types
// while an operation is open, how far an install is. Pure: the card (BoxUpdatesCard.svelte)
// reads the list from the hub and the progress from the `box` event.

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

// "734 MB": a bundle is hundreds of megabytes, and the uplink may be a phone.
export function megabytes(bytes: number | null | undefined): number | null {
  if (bytes === null || bytes === undefined || !(bytes >= 0)) {
    return null;
  }
  return Math.max(1, Math.round(bytes / 1_000_000));
}
