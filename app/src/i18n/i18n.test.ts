import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import en from "./en.json";
import da from "./da.json";
import { fakeStorage } from "../test-support/fakeStorage.ts";
import { t } from "./index.svelte.ts";
import { checked, NUMBER_PLACEHOLDERS } from "./numberPlaceholders.ts";

const enKeys = Object.keys(en);
const daKeys = Object.keys(da);

describe("catalog completeness (en.json is the reference)", () => {
  it("da.json has every key that en.json has", () => {
    const missing = enKeys.filter((key) => !daKeys.includes(key));
    expect(missing).toEqual([]);
  });

  it("da.json has no key that en.json lacks", () => {
    const stale = daKeys.filter((key) => !enKeys.includes(key));
    expect(stale).toEqual([]);
  });

  it("no value is empty", () => {
    const empty = [
      ...Object.entries(en).filter(([, value]) => value.trim() === ""),
      ...Object.entries(da).filter(([, value]) => value.trim() === ""),
    ].map(([key]) => key);
    expect(empty).toEqual([]);
  });

  it("every placeholder in an English string is also in the Danish one", () => {
    const placeholders = (text: string) => [...text.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();
    const daCatalog: Record<string, string> = da;
    const mismatched = enKeys.filter(
      (key) =>
        JSON.stringify(placeholders(en[key as keyof typeof en])) !==
        JSON.stringify(placeholders(daCatalog[key] ?? "")),
    );
    expect(mismatched).toEqual([]);
  });
});

// Keys with `{n}` that have no plural forms, each with the reason (P5-21). Every other key with
// `{n}` has `<key>.one` and `<key>.other` in both catalogs.
const NO_PLURAL: Record<string, string> = {
  "elapsed.seconds": "a unit symbol (s) has no plural",
  "elapsed.minutes": "a unit symbol (min) has no plural",
  "box.updates.megabytes": "a unit symbol (MB) has no plural",
  "enrol.digit": "a position (Digit 3), not a count",
  "box.wizard.stepOf": "a position (Step 2 of 5), not a count",
  "register.adhocLabel": "a number in a name (radio #7)",
  "box.devices.sessionsUnder": "a label and a count (Sessions: 3)",
  "sync.rejected": "a label and a count since P5-16 (Refused by the hub: 3)",
  "sync.rejectedToast": "a label and a count since P5-16 (Refused by the hub: 3.)",
  "journal.slot.count.sent": "n of total: the word agrees with neither alone (1 of 3 sent)",
  "journal.slot.count.delivered":
    "n of total: the word agrees with neither alone (1 of 3 delivered)",
  "journal.batch.counter.pending": "a count beside a state word on a counter (1 pending)",
  "journal.batch.counter.sent": "a count beside a state word on a counter (1 sent)",
  "journal.batch.counter.delivered": "a count beside a state word on a counter (1 delivered)",
  "journal.batch.counter.given_up": "a count beside a state word on a counter (1 given up)",
};

describe("plural forms (P5-21)", () => {
  const enCatalog: Record<string, string> = en;
  const daCatalog: Record<string, string> = da;

  it("every key with {n} has a .one and an .other in both catalogs, or a reason not to", () => {
    const lacking: string[] = [];
    for (const [key, text] of Object.entries(enCatalog)) {
      if (!text.includes("{n}")) {
        continue;
      }
      const variant = /\.(one|other)$/.exec(key);
      if (variant !== null) {
        const base = key.slice(0, -variant[0].length);
        for (const form of ["one", "other"]) {
          for (const [name, catalog] of [
            ["en", enCatalog],
            ["da", daCatalog],
          ] as const) {
            if (catalog[`${base}.${form}`] === undefined) {
              lacking.push(`${name}: ${base}.${form}`);
            }
          }
        }
        // A key with plural forms has no bare form: t() would never reach it.
        if (enCatalog[base] !== undefined) {
          lacking.push(`bare ${base} beside its forms`);
        }
        continue;
      }
      if (NO_PLURAL[key] === undefined) {
        lacking.push(key);
      }
    }
    expect([...new Set(lacking)]).toEqual([]);
  });

  it("the exceptions are keys that exist and carry {n}", () => {
    const stale = Object.keys(NO_PLURAL).filter((key) => !(enCatalog[key] ?? "").includes("{n}"));
    expect(stale).toEqual([]);
  });

  // P5-25: a count is `{n}`. Any other name that holds a number is on the short list of
  // non-counts in numberPlaceholders.ts with its reason; t()'s params type refuses a number
  // under a name that is not (`npm run check` type-checks this file, so the two lines below
  // that expect an error fail the check the day the type lets them through).
  it("a number under a name that is neither {n} nor on the list is refused by t()'s type", () => {
    // @ts-expect-error -- `count` is no name a number may have: a count is {n}.
    const refused = t("register.count", { count: 3 });
    // @ts-expect-error -- nor `days`, where params are made to be rendered later.
    const refusedToo = checked({ days: 3 });
    expect(typeof refused).toBe("string");
    expect(refusedToo).toEqual({ days: 3 });
    // A listed name and `n` take a number; any name takes text.
    expect(t("send.tooLong", { n: 200, max: 172 })).toContain("200");
    expect(t("topbar.operator", { name: "7" })).toContain("7");
  });

  it("every name on the list of numbers that are no count has a reason and is a placeholder of the catalogs", () => {
    const used = new Set(
      Object.values(enCatalog).flatMap((text) => [...text.matchAll(/\{(\w+)\}/g)].map((m) => m[1])),
    );
    const listed = Object.entries(NUMBER_PLACEHOLDERS) as [string, string][];
    expect(listed.filter(([name]) => name === "n")).toEqual([]);
    expect(listed.filter(([, reason]) => reason.trim() === "").map(([name]) => name)).toEqual([]);
    expect(listed.filter(([name]) => !used.has(name)).map(([name]) => name)).toEqual([]);
  });

  it("the counts P5-21 left with one form are {n} now: no {count}, {entries}, {days} or {radios}", () => {
    const left = [
      ...Object.entries(enCatalog).map(([key, text]) => ["en", key, text] as const),
      ...Object.entries(daCatalog).map(([key, text]) => ["da", key, text] as const),
    ]
      .filter(([, , text]) => /\{(count|entries|days|radios)\}/.test(text))
      .map(([lang, key]) => `${lang}: ${key}`);
    expect(left).toEqual([]);
    for (const key of [
      "register.count",
      "box.takeover.copy",
      "box.cards.kit.onlineWithin",
      "box.cards.kit.devices",
      "register.import.imported",
      "box.backups.keep.days",
    ]) {
      expect(enCatalog[`${key}.one`], key).toBeDefined();
      expect(daCatalog[`${key}.other`], key).toContain("{n}");
    }
  });

  it("the plural keys P5-08 listed have their forms", () => {
    for (const key of [
      "box.cert.days",
      "box.cert.daysLeft",
      "box.cert.renewDays",
      "box.cert.renewAgain",
      "popover.cert.warn",
      "sync.registerReplaced",
      "sync.numbers",
      "box.status.verify.ok",
      "box.status.verify.failed",
      "box.status.verify.revoked",
    ]) {
      expect(enCatalog[`${key}.one`], key).toBeDefined();
      expect(daCatalog[`${key}.other`], key).toBeDefined();
    }
  });
});

describe("no task id in a string the user reads (P5-21)", () => {
  it("neither catalog holds P<digits>-<digits>", () => {
    const withId = [
      ...Object.entries(en).map(([key, text]) => ["en", key, text] as const),
      ...Object.entries(da).map(([key, text]) => ["da", key, text] as const),
    ]
      .filter(([, , text]) => /\bP\d+-\d+/.test(text))
      .map(([lang, key]) => `${lang}: ${key}`);
    expect(withId).toEqual([]);
  });
});

async function loadI18n() {
  vi.resetModules();
  return await import("./index.svelte.ts");
}

describe("language selection and t()", () => {
  beforeEach(() => {
    vi.stubGlobal("localStorage", fakeStorage());
    vi.stubGlobal("navigator", { languages: ["de-DE", "de"] });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("falls back to Danish when the browser language is not supported", async () => {
    const i18n = await loadI18n();
    expect(i18n.language()).toBe("da");
    expect(i18n.t("settings.save")).toBe(da["settings.save"]);
  });

  it("takes the first supported browser language", async () => {
    vi.stubGlobal("navigator", { languages: ["sv-SE", "en-GB", "da"] });
    const i18n = await loadI18n();
    expect(i18n.language()).toBe("en");
    expect(i18n.t("settings.save")).toBe(en["settings.save"]);
  });

  it("prefers the stored language over the browser language", async () => {
    vi.stubGlobal("navigator", { languages: ["en-US"] });
    localStorage.setItem("bcentral.language", "da");
    const i18n = await loadI18n();
    expect(i18n.language()).toBe("da");
  });

  it("ignores a stored value that is not a supported language", async () => {
    localStorage.setItem("bcentral.language", "klingon");
    const i18n = await loadI18n();
    expect(i18n.language()).toBe("da");
  });

  it("setLanguage switches t() and persists the choice", async () => {
    const i18n = await loadI18n();
    i18n.setLanguage("en");
    expect(i18n.t("settings.save")).toBe(en["settings.save"]);
    expect(localStorage.getItem("bcentral.language")).toBe("en");

    const reloaded = await loadI18n();
    expect(reloaded.language()).toBe("en");
  });

  it("interpolates params and leaves unknown placeholders alone", async () => {
    const i18n = await loadI18n();
    i18n.setLanguage("en");
    expect(i18n.t("topbar.operator", { name: "Thomas" })).toBe("Operator: Thomas");
    expect(i18n.t("topbar.operator")).toBe("Operator: {name}");
    expect(i18n.t("topbar.operator", { other: "x" })).toBe("Operator: {name}");
  });

  it("takes .one for exactly 1 and .other for every other number, in both languages", async () => {
    const i18n = await loadI18n();
    i18n.setLanguage("en");
    expect(i18n.t("box.cert.daysLeft", { n: 1 })).toBe("1 day left");
    expect(i18n.t("box.cert.daysLeft", { n: 2 })).toBe("2 days left");
    expect(i18n.t("box.cert.daysLeft", { n: 0 })).toBe("0 days left");
    expect(i18n.t("box.cert.daysLeft", { n: -1 })).toBe("-1 days left");
    expect(i18n.t("box.cert.daysLeft", { n: 1.5 })).toBe("1.5 days left");
    i18n.setLanguage("da");
    expect(i18n.t("box.cert.daysLeft", { n: 1 })).toBe("1 dag tilbage");
    expect(i18n.t("box.cert.daysLeft", { n: 21 })).toBe("21 dage tilbage");
    expect(i18n.t("journal.points.openCount", { n: 1 })).toBe("1 åben");
    expect(i18n.t("journal.points.openCount", { n: 3 })).toBe("3 åbne");
  });

  it("takes the bare key when there are no forms, and a form only for a number", async () => {
    const i18n = await loadI18n();
    i18n.setLanguage("en");
    expect(i18n.t("elapsed.seconds", { n: 1 })).toBe("1 s");
    // `n` as text is not a count: there is no bare key, so the key itself comes back.
    expect(i18n.t("box.cert.daysLeft", { n: "1" })).toBe("box.cert.daysLeft");
    expect(i18n.hasText("box.cert.daysLeft")).toBe(true);
    expect(i18n.hasText("box.cert.daysLeft.one")).toBe(true);
    expect(i18n.hasText("box.cert.nothing")).toBe(false);
  });

  it("returns the key itself when no catalog has it", async () => {
    const i18n = await loadI18n();
    expect(i18n.t("no.such.key")).toBe("no.such.key");
  });

  it("detectLanguage picks the first supported tag, else Danish", async () => {
    const { detectLanguage } = await loadI18n();
    expect(detectLanguage(["en-GB"])).toBe("en");
    expect(detectLanguage(["EN"])).toBe("en");
    expect(detectLanguage(["da-DK"])).toBe("da");
    expect(detectLanguage(["de", "fr"])).toBe("da");
    expect(detectLanguage(["nb", "en-US", "da"])).toBe("en");
    expect(detectLanguage([])).toBe("da");
  });
});
