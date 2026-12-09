// The Updates card's rules (P5-11): what is listed, what may be installed, the typed sentence.
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { beforeAll, describe, expect, it } from "vitest";
import da from "../i18n/da.json";
import en from "../i18n/en.json";
import { hasText, setLanguage, t, tOr } from "../i18n/index.svelte.ts";
import type { BoxRelease, BoxUpdateStatus } from "../sync/boxTypes.ts";
import {
  OPEN_OPERATION_PHRASE,
  hiddenTestReleases,
  installAllowed,
  installable,
  megabytes,
  phraseMatches,
  progressPercent,
  refusalCode,
  updateReasonText,
  updateRunning,
  visibleReleases,
} from "./boxUpdates.ts";

beforeAll(() => {
  setLanguage("en");
});

const catalogs: Record<"en" | "da", Record<string, string>> = { en, da };
const CONTRACT = fileURLToPath(new URL("../../../contract/sync-api.openapi.yaml", import.meta.url));

// The contract's UpdateReasonCode, read off the YAML's lines: the schema's block, its `enum:`,
// then the list items until the next key.
function contractUpdateReasonCodes(): string[] {
  const lines = readFileSync(CONTRACT, "utf8").split(/\r?\n/);
  const start = lines.findIndex((line) => line === "    UpdateReasonCode:");
  const codes: string[] = [];
  let inEnum = false;
  for (const line of lines.slice(start + 1)) {
    if (/^ {4}\S/.test(line)) {
      break;
    }
    if (line === "      enum:") {
      inEnum = true;
      continue;
    }
    const item = /^ {8}- ([a-z_]+)$/.exec(line);
    if (inEnum && item !== null) {
      codes.push(item[1] ?? "");
      continue;
    }
    if (inEnum) {
      break;
    }
  }
  return codes;
}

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

describe("a reason the box sends as a code (P5-19)", () => {
  const boxSays =
    "the signature could not be checked: the trust root at tuf.example is out of reach";

  it("a code with a sentence of the app's is said in the app's words", () => {
    const text = updateReasonText("schema_older", "the box's words", {
      version: "1.4.0",
      schema: 4,
      data: 5,
    });
    expect(text).toBe(
      t("box.updates.reason.schema_older", { version: "1.4.0", schema: 4, data: 5 }),
    );
    expect(text).toContain("1.4.0");
    expect(updateReasonText("manifest_invalid", "the box's words")).toBe(
      t("box.updates.reason.manifest_invalid"),
    );
  });

  it("a code without one is the box's sentence, never the key", () => {
    expect(hasText("box.updates.reason.a_code_of_next_year")).toBe(false);
    expect(updateReasonText("a_code_of_next_year", boxSays)).toBe(boxSays);
    expect(updateReasonText("a_code_of_next_year", null)).toBe("");
    expect(updateReasonText(null, boxSays)).toBe(boxSays);
    expect(updateReasonText(undefined, undefined)).toBe("");
    // Not shaped like a code: not looked up, whatever the catalogs hold.
    expect(updateReasonText("schema_older.x", boxSays)).toBe(boxSays);
    expect(updateReasonText("../app.title", boxSays)).toBe(boxSays);
  });

  it("a sentence of the app's with a value missing gives way to the box's", () => {
    expect(updateReasonText("schema_older", boxSays)).toBe(boxSays);
    expect(updateReasonText("schema_older", boxSays, { version: "1.4.0" })).toBe(boxSays);
  });

  it("the same holds in Danish: a code no catalog has is the box's sentence", () => {
    setLanguage("da");
    try {
      expect(updateReasonText("a_code_of_next_year", boxSays)).toBe(boxSays);
      expect(updateReasonText("manifest_invalid", boxSays)).toBe(
        t("box.updates.reason.manifest_invalid"),
      );
    } finally {
      setLanguage("en");
    }
  });

  it("the facts of the one failure follow the app's sentence as the box said them (P5-21)", () => {
    const text = updateReasonText("trust_root_unreachable", boxSays);
    expect(text).toBe(t("box.updates.reason.trust_root_unreachable", { detail: boxSays }));
    expect(text).toContain(`(${boxSays})`);
    expect(text).not.toBe(boxSays);
    // Without the box's sentence, the parentheses are left out rather than left empty.
    const bare = updateReasonText("download_failed", null);
    expect(bare).not.toContain("{");
    expect(bare).not.toContain("()");
    expect(bare.endsWith(".")).toBe(true);
    setLanguage("da");
    try {
      expect(updateReasonText("no_space", "/data has 3 MB free, the update needs 900 MB")).toBe(
        t("box.updates.reason.no_space", {
          detail: "/data has 3 MB free, the update needs 900 MB",
        }),
      );
    } finally {
      setLanguage("en");
    }
  });

  it("every UpdateReasonCode of the contract has a sentence in both languages (P5-21)", () => {
    const codes = contractUpdateReasonCodes();
    // The reader found the enum: the 26 codes of P5-19.
    expect(codes.length).toBeGreaterThanOrEqual(26);
    expect(codes).toContain("schema_older");
    expect(codes).toContain("trial_not_started");
    const missing = codes.flatMap((code) =>
      (["en", "da"] as const)
        .filter((lang) => catalogs[lang][`box.updates.reason.${code}`] === undefined)
        .map((lang) => `${lang}: box.updates.reason.${code}`),
    );
    expect(missing).toEqual([]);
    // And no sentence for a code the contract does not have.
    const stale = Object.keys(catalogs.en)
      .filter((key) => key.startsWith("box.updates.reason."))
      .map((key) => key.slice("box.updates.reason.".length))
      .filter((code) => !codes.includes(code));
    expect(stale).toEqual([]);
  });

  it("tOr and hasText: the sentence when a catalog has the key, the fallback when none has", () => {
    expect(hasText("box.updates.reason.schema_older")).toBe(true);
    expect(tOr("no.such.key", "as it came")).toBe("as it came");
    expect(tOr("box.updates.reason.manifest_invalid", "as it came")).toBe(
      t("box.updates.reason.manifest_invalid"),
    );
  });

  it("the code of a refused install is read from the error's details", () => {
    expect(refusalCode({ reasonCode: "min_from_version" })).toBe("min_from_version");
    expect(refusalCode({ reasonCode: 7 })).toBeNull();
    expect(refusalCode({})).toBeNull();
  });
});
