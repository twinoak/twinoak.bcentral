// The two cards (P5-12): what is on which, in print order; that nothing of the admin's is on
// the card that lives in the kit; a blank where a secret is not known; the date; and the
// session store the wizard fills and the cards page reads.

import { describe, expect, it } from "vitest";
import {
  adminCardLines,
  CARD_RULES,
  cardDate,
  cardLines,
  cards,
  emptyCards,
  kitCardLines,
  ONLINE_WITHIN_DAYS,
  setCards,
  wifiQrText,
  type Cards,
} from "./cards.svelte.ts";
import en from "../i18n/en.json";
import da from "../i18n/da.json";

const FULL: Cards = {
  associationName: "Grundejerforeningen Vestre Fælled",
  boxName: "gvf",
  boxUrl: "https://gvf.box.bcentral.dk",
  ssid: "BCentral-GVF",
  passphrase: "korrekt-hest-batteri-7",
  staffPassword: "stab-kaffe-lygte-9-nord",
  setupPassword: "bcentral-setup",
  adminPassword: "admin-regn-kort-4-vest",
  // The shape of a key; not one (the lib/backupKey.ts tests make real ones).
  backupKey: `AGE-SECRET-KEY-1${"NOTREAL0".repeat(7)}QQ`,
  printedOn: "2026-12-09",
};

describe("the kit card", () => {
  it("lists the association, the staff wifi, its passphrase, the address and the staff password, in that order", () => {
    const lines = kitCardLines(FULL);
    expect(lines.map((line) => line.key)).toEqual([
      "association",
      "ssid",
      "passphrase",
      "boxUrl",
      "staffPassword",
    ]);
    expect(lines.every((line) => line.value !== null)).toBe(true);
    expect(lines[3]?.value).toBe("https://gvf.box.bcentral.dk");
  });

  it("contains no admin password, no setup passphrase and no backup key", () => {
    const lines = kitCardLines(FULL);
    const keys = lines.map((line) => line.key);
    expect(keys).not.toContain("adminPassword");
    expect(keys).not.toContain("setupPassword");
    expect(keys).not.toContain("backupKey");
    // Not under another name either: none of the three values is anywhere on the card.
    const printed = JSON.stringify(lines);
    for (const secret of [FULL.adminPassword, FULL.setupPassword, FULL.backupKey]) {
      expect(secret).not.toBeNull();
      expect(printed).not.toContain(secret);
    }
    expect(printed).not.toContain("AGE-SECRET-KEY");
    // Its QR code is the staff wifi and nothing else.
    const qr = wifiQrText(FULL) ?? "";
    for (const secret of [FULL.adminPassword, FULL.setupPassword, FULL.backupKey]) {
      expect(qr).not.toContain(secret);
    }
  });

  it("draws the staff wifi as a QR code a camera joins from, escaped; none while the passphrase is not known", () => {
    expect(wifiQrText(FULL)).toBe("WIFI:T:WPA;S:BCentral-GVF;P:korrekt-hest-batteri-7;;");
    expect(wifiQrText({ ...FULL, ssid: "GVF: bord 1", passphrase: 'a;b,c"d\\e' })).toBe(
      'WIFI:T:WPA;S:GVF\\: bord 1;P:a\\;b\\,c\\"d\\\\e;;',
    );
    expect(wifiQrText({ ...FULL, passphrase: null })).toBeNull();
    expect(wifiQrText({ ...FULL, ssid: "" })).toBeNull();
  });

  it("says the 60-day rules, how to let someone in and that a replaced box is factory-reset; the admin card says to keep it apart and how to take over", () => {
    expect(CARD_RULES.kit).toEqual(["onlineWithin", "devices", "letIn", "replaced"]);
    expect(CARD_RULES.admin).toEqual(["keepApart", "takeover", "setupHelp"]);
    const catalogs: Record<string, string>[] = [en, da];
    for (const catalog of catalogs) {
      for (const kind of ["kit", "admin"] as const) {
        for (const rule of CARD_RULES[kind]) {
          // A rule that counts days has its two forms (P5-25).
          const key = `box.cards.${kind}.${rule}`;
          expect(catalog[key] ?? catalog[`${key}.other`], key).toBeTruthy();
        }
      }
      // No sentence of the kit card tells how to reset the box or open a backup.
      const kit = CARD_RULES.kit
        .map((rule) => catalog[`box.cards.kit.${rule}`] ?? catalog[`box.cards.kit.${rule}.other`])
        .join(" ");
      expect(kit).not.toContain("192.168.4.1");
      expect(kit).not.toContain("BCentral-setup");
    }
    expect(en["box.cards.kit.replaced"]).toContain("factory-reset");
    expect(en["box.cards.admin.takeover"]).toContain("black USB port");
  });
});

describe("the admin card", () => {
  it("lists the association, the address, the admin password, the setup passphrase and the backup key", () => {
    const lines = adminCardLines(FULL);
    expect(lines.map((line) => line.key)).toEqual([
      "association",
      "boxUrl",
      "adminPassword",
      "setupPassword",
      "backupKey",
    ]);
    expect(lines[4]?.value).toBe(FULL.backupKey);
  });

  it("carries nothing the staff's card is for", () => {
    const printed = JSON.stringify(adminCardLines(FULL));
    expect(printed).not.toContain(FULL.passphrase);
    expect(printed).not.toContain(FULL.staffPassword);
  });
});

describe("both cards", () => {
  it("a secret the app does not know is a blank line, never an empty string", () => {
    const blank = { ...emptyCards("2026-12-09"), ssid: "BCentral-GVF", boxUrl: FULL.boxUrl };
    for (const kind of ["kit", "admin"] as const) {
      for (const line of cardLines(kind, blank)) {
        if (line.key === "ssid" || line.key === "boxUrl") {
          expect(line.value).not.toBeNull();
        } else {
          expect(line.value).toBeNull();
        }
      }
    }
  });

  it("are dated with the local calendar day", () => {
    expect(cardDate(new Date(2026, 11, 9, 23, 59).getTime())).toBe("2026-12-09");
    expect(cardDate(new Date(2027, 0, 1, 0, 0).getTime())).toBe("2027-01-01");
    expect(emptyCards("2026-12-09").printedOn).toBe("2026-12-09");
  });

  it("the rule about being online is 60 days", () => {
    expect(ONLINE_WITHIN_DAYS).toBe(60);
  });

  it("are kept for the session and forgotten on request", () => {
    expect(cards()).toBeNull();
    setCards(FULL);
    expect(cards()).toEqual(FULL);
    setCards(null);
    expect(cards()).toBeNull();
  });
});
