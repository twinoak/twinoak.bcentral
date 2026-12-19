// The desired configuration's rules (P4-10): the contract's patterns and the agent's stricter
// SSID / passphrase rule as the portal applies them while typing, the defaults the wizard
// fills in, and the BoxConfig the drafts become — the contract's own example when the example's
// values are typed.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import {
  APN_PATTERN,
  ASSOCIATION_NAME_PATTERN,
  BOX_NAME_PATTERN,
  CERT_EMAIL_PATTERN,
  CERT_TOKEN_PATTERN,
  DISPLAY_LANGUAGES,
  DISPLAY_MODELS,
  DISPLAY_ROTATIONS,
  PASSPHRASE_PATTERN,
  UPS_LOSS_GPIO,
  customGpio,
  upsChoice,
  withUps,
  SSH_KEY_PATTERN,
  SSID_PATTERN,
  TIMEZONE_PATTERN,
  boxUrl,
  browserTimezone,
  checkAll,
  checkPassphrase,
  checkSshKey,
  checkSsid,
  checkUplink,
  defaultSsid,
  displayLanguageFor,
  draftsFrom,
  emptyDrafts,
  hasFaults,
  suggestBoxName,
  toBoxConfig,
  type ConfigDrafts,
} from "./boxConfig.ts";

const example: ConfigDrafts = {
  ...emptyDrafts(),
  associationName: "Grundejerforeningen Vestre Fælled",
  boxName: "gvf",
  ssid: "BCentral-GVF",
  passphrase: "korrekt-hest-batteri-7",
  uplinkKind: "wifi",
  uplinkSsid: "Hjemmenet",
  uplinkPassphrase: "sommerhus2026",
  staffPassword: "stab-kaffe-lygte-9-nord",
  adminPassword: "admin-regn-kort-4-vest",
  certProvider: "desec",
  certToken: "test-desec-token-not-real-0001",
  timezone: "Europe/Copenhagen",
};

describe("the configuration's rules", () => {
  it("the drafts of the contract's example become the contract's example", () => {
    expect(checkAll(example, true, false)).toEqual({});
    expect(toBoxConfig(example)).toEqual({
      association: { name: "Grundejerforeningen Vestre Fælled", boxName: "gvf" },
      wifi: { ssid: "BCentral-GVF", passphrase: "korrekt-hest-batteri-7" },
      uplink: { kind: "wifi", wifi: { ssid: "Hjemmenet", passphrase: "sommerhus2026" } },
      staffPassword: "stab-kaffe-lygte-9-nord",
      adminPassword: "admin-regn-kort-4-vest",
      certificate: { provider: "desec", token: "test-desec-token-not-real-0001" },
      timezone: "Europe/Copenhagen",
      ssh: { enabled: false },
      display: { model: "none", showWifiQr: true, language: "da" },
    });
  });

  it("a wifi uplink is refused while the box says no adapter is in its UPLINK port (P5-32)", () => {
    expect(checkUplink(example, false)).toEqual({ uplinkKind: "noWifiAdapter" });
    // An adapter, or no word from the box yet: nothing refused.
    expect(checkUplink(example, true)).toEqual({});
    expect(checkUplink(example)).toEqual({});
    // The other kinds need no adapter.
    for (const kind of ["none", "ethernet", "tether"] as const) {
      expect(checkUplink({ ...example, uplinkKind: kind }, false)).toEqual({});
    }
  });

  it("the write-only fields are sent only when typed; the uplink's sub-object follows its kind; the key only while SSH is on", () => {
    const later = draftsFrom(toBoxConfig(example));
    expect(later.staffPassword).toBe("");
    expect(later.certToken).toBe("");
    expect(later.passphrase).toBe("korrekt-hest-batteri-7");
    const config = toBoxConfig(later);
    expect(config.staffPassword).toBeUndefined();
    expect(config.adminPassword).toBeUndefined();
    expect(config.certificate).toEqual({ provider: "desec" });
    expect(toBoxConfig({ ...later, uplinkKind: "lte", apn: "internet" }).uplink).toEqual({
      kind: "lte",
      lte: { apn: "internet" },
    });
    expect(toBoxConfig({ ...later, uplinkKind: "none" }).uplink).toEqual({ kind: "none" });
    expect(
      toBoxConfig({ ...later, certProvider: "manual", certToken: "ignored-1" }).certificate,
    ).toEqual({
      provider: "manual",
    });
    const key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGx thomas@laptop";
    expect(toBoxConfig({ ...later, sshEnabled: true, sshKey: key }).ssh).toEqual({
      enabled: true,
      authorizedKey: key,
    });
    expect(toBoxConfig({ ...later, sshEnabled: false, sshKey: key }).ssh).toEqual({
      enabled: false,
    });
    // The passwords are optional later: an empty one is "keep".
    expect(checkAll(later, false, true)).toEqual({});
    expect(checkAll(later, true, true)).toEqual({
      staffPassword: "password",
      adminPassword: "password",
    });
    expect(checkAll(later, false, false)).toEqual({ certToken: "certToken" });
  });

  it("the blocks no form edits — the update repository, the backup key's public half and the retention — go from the read to the save untouched (P5-12)", () => {
    const backups = { recipient: `age1${"q".repeat(58)}`, keepDays: 14 };
    const updates = { repository: "twinoak/twinoak.bcentral" };
    const read = draftsFrom({ ...toBoxConfig(example), backups, updates });
    read.ssid = "BCentral-GVF-2";
    const saved = toBoxConfig(read);
    expect(saved.backups).toEqual(backups);
    expect(saved.updates).toEqual(updates);
    expect(saved.wifi.ssid).toBe("BCentral-GVF-2");
    // A configuration without them gains neither.
    expect(Object.keys(toBoxConfig(draftsFrom(toBoxConfig(example))))).not.toContain("backups");
  });

  it("the display's language: the browser's for the wizard, Danish without a word, kept through a save (P5-21)", () => {
    expect(displayLanguageFor(["da-DK", "en-US"])).toBe("da");
    expect(displayLanguageFor(["da"])).toBe("da");
    expect(displayLanguageFor(["DA"])).toBe("da");
    expect(displayLanguageFor(["en-GB", "da"])).toBe("en");
    expect(displayLanguageFor(["de-DE"])).toBe("en");
    expect(displayLanguageFor(["nb-NO"])).toBe("en");
    expect(displayLanguageFor([])).toBe("en");
    expect(DISPLAY_LANGUAGES).toEqual(["da", "en"]);
    expect(emptyDrafts().displayLanguage).toBe("da");
    expect(emptyDrafts("Europe/Copenhagen", "en").displayLanguage).toBe("en");
    // A stored configuration without the word reads as the box's default, Danish.
    expect(
      draftsFrom({ ...toBoxConfig(example), display: { model: "none" } }).displayLanguage,
    ).toBe("da");
    const english = draftsFrom({
      ...toBoxConfig(example),
      display: { model: "waveshare-5in", language: "en" },
    });
    expect(english.displayLanguage).toBe("en");
    english.timezone = "Europe/Oslo";
    expect(toBoxConfig(english).display?.language).toBe("en");
  });

  it("the display's model and its QR switch are saved from the Box card; the power-loss pin goes through untouched (P5-13)", () => {
    // No display, the code at its default: the block still names the language (P5-21).
    expect(toBoxConfig(example).display).toEqual({
      model: "none",
      showWifiQr: true,
      language: "da",
    });
    expect(emptyDrafts().displayModel).toBe("none");
    expect(emptyDrafts().displayShowWifiQr).toBe(true);
    expect(toBoxConfig({ ...example, displayModel: "waveshare-5in" }).display).toEqual({
      model: "waveshare-5in",
      showWifiQr: true,
      language: "da",
    });
    const off = toBoxConfig({
      ...example,
      displayModel: "waveshare-2in9-v2",
      displayShowWifiQr: false,
    });
    expect(off.display).toEqual({
      model: "waveshare-2in9-v2",
      showWifiQr: false,
      language: "da",
    });
    // Read back, the drafts are what was saved; a model alone reads as "show the code".
    const read = draftsFrom(off);
    expect([read.displayModel, read.displayShowWifiQr]).toEqual(["waveshare-2in9-v2", false]);
    expect(draftsFrom({ ...off, display: { model: "waveshare-5in" } }).displayShowWifiQr).toBe(
      true,
    );
    // The rotation (P5-18): what the box holds is carried through a save of any card, and a
    // panel the right way up is not named at all.
    expect(emptyDrafts().displayRotation).toBe(0);
    expect(draftsFrom(off).displayRotation).toBe(0);
    expect(Object.keys(off.display ?? {})).not.toContain("rotation");
    const turned = draftsFrom({
      ...off,
      display: { model: "waveshare-5in", showWifiQr: true, rotation: 180 },
    });
    expect(turned.displayRotation).toBe(180);
    turned.timezone = "Europe/Oslo";
    expect(toBoxConfig(turned).display).toEqual({
      model: "waveshare-5in",
      showWifiQr: true,
      language: "da",
      rotation: 180,
    });
    expect(toBoxConfig({ ...turned, displayModel: "none" }).display).toEqual({
      model: "none",
      showWifiQr: true,
      language: "da",
      rotation: 180,
    });
    expect(
      toBoxConfig(draftsFrom({ ...off, display: { model: "waveshare-5in", rotation: 0 } })).display,
    ).toEqual({ model: "waveshare-5in", showWifiQr: true, language: "da" });
    // The display taken out again with the code switched off: the switch is kept, not dropped.
    expect(toBoxConfig({ ...read, displayModel: "none" }).display).toEqual({
      model: "none",
      showWifiQr: false,
      language: "da",
    });
    // The pin no form edits: a number and a null both survive an Apply of any card.
    for (const power of [{ lossGpio: 5 }, { lossGpio: null }, {}]) {
      const kept = draftsFrom({ ...toBoxConfig(example), power });
      kept.timezone = "Europe/Oslo";
      expect(toBoxConfig(kept).power).toEqual(power);
    }
    expect(Object.keys(toBoxConfig(draftsFrom(toBoxConfig(example))))).not.toContain("power");
    // The models are the contract's enum.
    const contract = readFileSync(
      new URL("../../../contract/sync-api.openapi.yaml", import.meta.url),
      "utf8",
    );
    expect(contract).toContain(`enum: [${DISPLAY_MODELS.join(", ")}]`);
    // The panel fitted on the box (P5-36) is a choice, with its words in both languages.
    expect(DISPLAY_MODELS).toContain("waveshare-4in26");
    for (const file of ["en", "da"]) {
      const words = JSON.parse(
        readFileSync(new URL(`../i18n/${file}.json`, import.meta.url), "utf8"),
      ) as Record<string, string>;
      for (const model of DISPLAY_MODELS) {
        expect(words[`box.display.model.${model}`], `${file}: ${model}`).toBeTruthy();
      }
    }
    expect(contract).toContain(`enum: [${DISPLAY_ROTATIONS.join(", ")}]`);
    expect(contract).toContain(
      `            language:\n              type: string\n              enum: [${DISPLAY_LANGUAGES.join(", ")}]\n              default: da\n`,
    );
  });

  it("the UPS is one choice of two; a pin set by hand is a third line, kept by any save (P5-20)", () => {
    // Without the block, or with GPIO 6: the Geekworm X1202 / DFRobot FIT0992.
    expect(upsChoice(undefined)).toBe("signal");
    expect(upsChoice({})).toBe("signal");
    expect(upsChoice({ lossGpio: UPS_LOSS_GPIO })).toBe("signal");
    expect(upsChoice({ lossGpio: null })).toBe("none");
    expect(upsChoice({ lossGpio: 5 })).toBe("custom");
    expect(customGpio({ lossGpio: 5 })).toBe(5);
    expect(customGpio({ lossGpio: 6 })).toBeNull();
    expect(customGpio({ lossGpio: null })).toBeNull();
    expect(customGpio(undefined)).toBeNull();
    // The two options set the pin to 6 or null; choosing the third again puts back what was read.
    expect(withUps(undefined, "signal", null)).toEqual({ lossGpio: 6 });
    expect(withUps({ lossGpio: 5 }, "none", 5)).toEqual({ lossGpio: null });
    expect(withUps({ lossGpio: null }, "custom", 5)).toEqual({ lossGpio: 5 });
    expect(withUps({ lossGpio: null }, "custom", null)).toEqual({ lossGpio: null });
    // A pin set by hand goes through an Apply of the Power card untouched.
    const custom = draftsFrom({ ...toBoxConfig(example), power: { lossGpio: 5 } });
    expect(toBoxConfig(custom).power).toEqual({ lossGpio: 5 });
    custom.kept = { ...custom.kept, power: withUps(custom.kept.power, "signal", 5) };
    expect(toBoxConfig(custom).power).toEqual({ lossGpio: 6 });
  });

  it("every pattern is the contract's, character for character", () => {
    const contract = readFileSync(
      new URL("../../../contract/sync-api.openapi.yaml", import.meta.url),
      "utf8",
    );
    const patterns = new Set(
      [...contract.matchAll(/^\s+pattern: (".*")$/gm)].map((match) => JSON.parse(match[1] ?? "")),
    );
    for (const pattern of [
      BOX_NAME_PATTERN,
      ASSOCIATION_NAME_PATTERN,
      SSID_PATTERN,
      PASSPHRASE_PATTERN,
      APN_PATTERN,
      TIMEZONE_PATTERN,
      SSH_KEY_PATTERN,
      CERT_TOKEN_PATTERN,
      CERT_EMAIL_PATTERN,
    ]) {
      // A JS literal escapes the slash, a JSON string does not.
      const source = pattern.source.replaceAll("\\/", "/");
      expect(patterns.has(source), source).toBe(true);
    }
  });

  it("the certificate's e-mail is optional with every provider, checked when typed and sent only then", () => {
    expect(toBoxConfig(example).certificate.email).toBeUndefined();
    const typed = { ...example, certEmail: "drift@example.org" };
    expect(checkAll(typed, true, false)).toEqual({});
    expect(toBoxConfig(typed).certificate.email).toBe("drift@example.org");
    expect(draftsFrom(toBoxConfig(typed)).certEmail).toBe("drift@example.org");
    const manual = { ...typed, certProvider: "manual" as const };
    expect(toBoxConfig(manual).certificate).toEqual({
      provider: "manual",
      email: "drift@example.org",
    });
    for (const bad of ["drift", "drift@", "a b@example.org", "drift@example.org\n"]) {
      expect(checkAll({ ...manual, certEmail: bad }, true, false), bad).toEqual({
        certEmail: "certEmail",
      });
    }
  });

  it("the contract's pattern refuses what the agent cannot render: quotes, hashes, backslashes, semicolons, edge spaces", () => {
    expect(checkSsid("BCentral-GVF")).toBeNull();
    expect(checkSsid("Café Wifi")).toBeNull();
    expect(checkSsid("BCentral#GVF")).toBe("ssidUnsafe");
    expect(checkSsid('Bo"GVF')).toBe("ssidUnsafe");
    expect(checkSsid("a;b")).toBe("ssidUnsafe");
    expect(checkSsid(" lead")).toBe("ssidUnsafe");
    expect(checkSsid("")).toBe("ssid");
    expect(checkSsid("BCentral\nGVF")).toBe("ssid");
    expect(checkSsid("æ".repeat(16) + "a")).toBe("ssid");
    expect(checkSsid("a".repeat(33))).toBe("ssid");
    expect(checkPassphrase("kort-77")).toBe("passphrase");
    expect(checkPassphrase("sommer\\shus")).toBe("passphraseUnsafe");
    expect(checkPassphrase("sommerhus;2026")).toBe("passphraseUnsafe");
    expect(checkPassphrase("sommerhus2026 ")).toBe("passphraseUnsafe");
    expect(checkPassphrase("sømmerhus2026")).toBe("passphrase");
    expect(checkPassphrase("a".repeat(64))).toBe("passphrase");
    expect(checkPassphrase("korrekt-hest-batteri-7")).toBeNull();
    expect(checkSshKey("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGx")).toBeNull();
    expect(checkSshKey("ssh-ed25519 AAAA\nssh-rsa BBBB")).toBe("sshKey");
    expect(checkSshKey("ssh-dss AAAA")).toBe("sshKey");
    expect(
      hasFaults(checkAll({ ...example, boxName: "GVF", timezone: "Europe/../etc" }, true, false)),
    ).toBe(true);
    expect(
      checkAll({ ...example, boxName: "GVF", timezone: "Europe/../etc" }, true, false),
    ).toEqual({
      boxName: "boxName",
      timezone: "timezone",
    });
  });

  it("the defaults: the SSID from the box name, the short name from the association's initials, the box address, the browser's zone", () => {
    expect(defaultSsid("gvf")).toBe("BCentral-GVF");
    expect(suggestBoxName("Grundejerforeningen Vestre Fælled")).toBe("gvf");
    expect(suggestBoxName("Ølsted Beredskab")).toBe("ob");
    expect(suggestBoxName("  ")).toBe("");
    expect(suggestBoxName("123 Nord")).toBe("1n");
    expect(boxUrl("gvf", "bcentral.dk")).toBe("https://gvf.box.bcentral.dk");
    expect(browserTimezone("Europe/Copenhagen")).toBe("Europe/Copenhagen");
    expect(browserTimezone("UTC")).toBe("Europe/Copenhagen");
    expect(browserTimezone(undefined)).toBe("Europe/Copenhagen");
  });
});
