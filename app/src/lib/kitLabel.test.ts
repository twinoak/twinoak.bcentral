// The kit label (P4-10): its lines in print order, a blank where a secret is not known, the
// one rule about being online, and the session store the wizard fills and the label page reads.

import { describe, expect, it } from "vitest";
import {
  emptyKitLabel,
  kitLabel,
  labelLines,
  ONLINE_WITHIN_DAYS,
  setKitLabel,
} from "./kitLabel.svelte.ts";

describe("the kit label", () => {
  it("lists the association, the wifi, its passphrase, the address, the setup, staff and admin passwords in that order", () => {
    const lines = labelLines({
      associationName: "Grundejerforeningen Vestre Fælled",
      boxName: "gvf",
      boxUrl: "https://gvf.box.bcentral.dk",
      ssid: "BCentral-GVF",
      passphrase: "korrekt-hest-batteri-7",
      setupPassword: "bcentral-setup",
      staffPassword: "stab-kaffe-lygte-9-nord",
      adminPassword: "admin-regn-kort-4-vest",
    });
    expect(lines.map((line) => line.key)).toEqual([
      "association",
      "ssid",
      "passphrase",
      "boxUrl",
      "setupPassword",
      "staffPassword",
      "adminPassword",
    ]);
    expect(lines.every((line) => line.value !== null)).toBe(true);
    expect(lines[3]?.value).toBe("https://gvf.box.bcentral.dk");
  });

  it("a secret the app does not know is a blank line, never an empty string", () => {
    const lines = labelLines({
      ...emptyKitLabel(),
      ssid: "BCentral-GVF",
      boxUrl: "https://gvf.box.bcentral.dk",
    });
    expect(lines.find((line) => line.key === "passphrase")?.value).toBeNull();
    expect(lines.find((line) => line.key === "staffPassword")?.value).toBeNull();
    expect(lines.find((line) => line.key === "association")?.value).toBeNull();
    expect(lines.find((line) => line.key === "ssid")?.value).toBe("BCentral-GVF");
    expect(labelLines(emptyKitLabel()).every((line) => line.value === null)).toBe(true);
  });

  it("the online rule is 60 days (contract/sync-protocol.md, Box lifecycle)", () => {
    expect(ONLINE_WITHIN_DAYS).toBe(60);
  });

  it("the store holds one label for the session and forgets it on demand", () => {
    expect(kitLabel()).toBeNull();
    const label = { ...emptyKitLabel(), ssid: "BCentral-GVF" };
    setKitLabel(label);
    expect(kitLabel()).toBe(label);
    setKitLabel(null);
    expect(kitLabel()).toBeNull();
  });
});
