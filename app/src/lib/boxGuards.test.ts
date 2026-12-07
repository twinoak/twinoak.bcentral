// The guards in front of the factory reset and "Renew now" (P5-03).

import { describe, expect, it } from "vitest";
import {
  EXPORT_FRESH_MS,
  RENEW_AGAIN_MS,
  lastExportAt,
  noteExport,
  renewalAllowed,
  resetAllowed,
} from "./boxGuards.svelte.ts";

const NOW = 1_000_000_000;

describe("the factory reset", () => {
  const ready = {
    confirm: "factory reset",
    presenceOpen: true,
    exportedAt: NOW - 60_000,
    withoutExport: "",
    nowMs: NOW,
  };

  it("wants an export of the last ten minutes or the typed phrase, beside the words and the button", () => {
    expect(resetAllowed(ready)).toBe(true);
    expect(resetAllowed({ ...ready, exportedAt: NOW - EXPORT_FRESH_MS })).toBe(true);
    expect(resetAllowed({ ...ready, exportedAt: NOW - EXPORT_FRESH_MS - 1 })).toBe(false);
    expect(resetAllowed({ ...ready, exportedAt: null })).toBe(false);
    expect(resetAllowed({ ...ready, exportedAt: null, withoutExport: "uden eksport" })).toBe(true);
    expect(resetAllowed({ ...ready, exportedAt: null, withoutExport: "Uden eksport" })).toBe(false);
    // Neither stands in for the words or the button.
    expect(resetAllowed({ ...ready, confirm: "factory" })).toBe(false);
    expect(resetAllowed({ ...ready, presenceOpen: false })).toBe(false);
  });

  it("counts an export with the real operations in it, not one of the drills only", () => {
    expect(lastExportAt()).toBeNull();
    noteExport({ drill: true }, NOW);
    expect(lastExportAt()).toBeNull();
    noteExport({ drill: false }, NOW);
    expect(lastExportAt()).toBe(NOW);
    noteExport(undefined, NOW + 1);
    expect(lastExportAt()).toBe(NOW + 1);
  });
});

describe("Renew now", () => {
  it("goes through with sixty days left or fewer, or without a certificate", () => {
    expect(renewalAllowed(60, null, NOW)).toBe(true);
    expect(renewalAllowed(-3, null, NOW)).toBe(true);
    expect(renewalAllowed(null, null, NOW)).toBe(true);
  });

  it("with more, needs a second press within a minute", () => {
    expect(renewalAllowed(61, null, NOW)).toBe(false);
    expect(renewalAllowed(61, NOW - RENEW_AGAIN_MS, NOW)).toBe(true);
    expect(renewalAllowed(61, NOW - RENEW_AGAIN_MS - 1, NOW)).toBe(false);
  });
});
