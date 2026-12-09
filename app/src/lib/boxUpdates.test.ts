// The Updates card's rules (P5-11): what is listed, what may be installed, the typed sentence.
import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import type { BoxRelease, BoxUpdateStatus } from "../sync/boxTypes.ts";
import {
  OPEN_OPERATION_PHRASE,
  hiddenTestReleases,
  installAllowed,
  installable,
  megabytes,
  phraseMatches,
  progressPercent,
  updateRunning,
  visibleReleases,
} from "./boxUpdates.ts";

function release(version: string, state: BoxRelease["state"], prerelease = false): BoxRelease {
  return {
    tag: `v${version}`,
    version,
    name: `BCentral ${version}`,
    publishedAt: "2026-12-01T10:00:00Z",
    prerelease,
    notes: "",
    sizeBytes: 734_003_200,
    schemaVersion: 5,
    state,
    reasonCode: null,
    reason: null,
  };
}

function status(state: BoxUpdateStatus["state"], done = 0, total = 0): BoxUpdateStatus {
  return {
    state,
    tag: "v1.5.0",
    progress: total > 0 ? { doneBytes: done, totalBytes: total } : null,
  };
}

describe("the box's updates", () => {
  it("test releases are listed only when asked for, the running one always", () => {
    const releases = [
      release("1.6.0-rc.1", "newer", true),
      release("1.5.0", "newer"),
      release("1.5.0-rc.2", "installed", true),
      release("1.4.0", "older"),
    ];
    expect(visibleReleases(releases, false).map((item) => item.tag)).toEqual([
      "v1.5.0",
      "v1.5.0-rc.2",
      "v1.4.0",
    ]);
    expect(visibleReleases(releases, true)).toHaveLength(4);
    expect(hiddenTestReleases(releases)).toBe(1);
  });

  it("newer and older install; the running one and one the box refuses do not", () => {
    expect(installable(release("1.5.0", "newer"))).toBe(true);
    expect(installable(release("1.3.0", "older"))).toBe(true);
    expect(installable(release("1.4.0", "installed"))).toBe(false);
    expect(installable(release("1.2.0", "cannot_install"))).toBe(false);
  });

  it("the sentence is typed exactly while an operation is open, and is the contract's", () => {
    expect(installAllowed(false, "")).toBe(true);
    expect(installAllowed(true, "")).toBe(false);
    expect(installAllowed(true, "indsatsen er åben — opdatér alligevel")).toBe(false);
    expect(installAllowed(true, "Indsatsen er åben - opdatér alligevel")).toBe(false);
    expect(installAllowed(true, ` ${OPEN_OPERATION_PHRASE} `)).toBe(true);
    expect(phraseMatches(OPEN_OPERATION_PHRASE)).toBe(true);
    const contract = readFileSync(
      new URL("../../../contract/sync-api.openapi.yaml", import.meta.url),
      "utf8",
    );
    expect(contract).toContain(`const: "${OPEN_OPERATION_PHRASE}"`);
  });

  it("running states and the progress in whole percent", () => {
    for (const state of ["downloading", "verifying", "writing", "rebooting"] as const) {
      expect(updateRunning(status(state))).toBe(true);
    }
    for (const state of ["idle", "trial", "failed"] as const) {
      expect(updateRunning(status(state))).toBe(false);
    }
    expect(updateRunning(null)).toBe(false);
    expect(updateRunning(undefined)).toBe(false);
    expect(progressPercent(status("downloading", 104_857_600, 734_003_200))).toBe(14);
    expect(progressPercent(status("writing", 800, 700))).toBe(100);
    expect(progressPercent(status("verifying"))).toBeNull();
    expect(progressPercent(undefined)).toBeNull();
    expect(megabytes(734_003_200)).toBe(734);
    expect(megabytes(10)).toBe(1);
    expect(megabytes(null)).toBeNull();
  });
});
