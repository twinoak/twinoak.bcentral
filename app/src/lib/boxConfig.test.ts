// The desired configuration's rules (P4-10): the contract's patterns and the agent's stricter
// SSID / passphrase rule as the portal applies them while typing, the defaults the wizard
// fills in, and the BoxConfig the drafts become — the contract's own example when the example's
// values are typed.

import { describe, expect, it } from "vitest";
import {
  boxUrl,
  browserTimezone,
  checkAll,
  checkPassphrase,
  checkSshKey,
  checkSsid,
  defaultSsid,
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
    });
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

  it("the agent's rule refuses what the contract's pattern allows: quotes, hashes, backslashes, semicolons, edge spaces", () => {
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
