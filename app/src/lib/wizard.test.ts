// The setup wizard's state machine (P4-10) against a box hub in memory in setup mode: the
// button and the setup password, the five steps with their faults and defaults, the generated
// secrets, the apply — the device enrolled as the association's first, the configuration the
// box holds, the agent's per-item result — the pairing once the uplink is up, the certificate's
// state and the switch to operational mode; and the two ways an apply fails.

import { afterEach, describe, expect, it } from "vitest";
import { PASSPHRASE_PATTERN } from "./boxConfig.ts";
import { WIZARD_STEPS } from "./wizard.svelte.ts";
import { boxRig, type BoxRig } from "../test-support/boxRig.ts";
import { NET } from "../test-support/syncRig.ts";

let rig: BoxRig | null = null;

afterEach(() => {
  rig?.wizard.stop();
  rig = null;
});

// The first step: the button, then the setup password.
async function reachAssociation(r: BoxRig): Promise<void> {
  await r.wizard.start();
  await r.settle();
  expect(r.wizard.domain()).toBe("bcentral.dk");
  r.box.pressButton();
  expect(await r.wizard.login("bcentral-setup")).toBe(true);
  await r.until(() => r.wizard.presenceOpen() === true);
  r.wizard.next();
  expect(r.wizard.step()).toBe("association");
}

// Steps 2–5 with the contract's example values; stops on the passwords step.
async function fillToPasswords(r: BoxRig, uplink: "none" | "wifi" = "wifi"): Promise<void> {
  await reachAssociation(r);
  r.wizard.drafts.associationName = "Grundejerforeningen Vestre Fælled";
  r.wizard.drafts.boxName = "gvf";
  r.wizard.next();
  expect(r.wizard.step()).toBe("wifi");
  r.wizard.next();
  expect(r.wizard.step()).toBe("uplink");
  r.wizard.drafts.uplinkKind = uplink;
  if (uplink === "wifi") {
    r.wizard.drafts.uplinkSsid = "Hjemmenet";
    r.wizard.drafts.uplinkPassphrase = "sommerhus2026";
  }
  r.wizard.next();
  expect(r.wizard.step()).toBe("passwords");
}

describe("the setup wizard (P4-10)", () => {
  it("the welcome step waits for the button, then takes the kit label's setup password", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await wizard.start();
    await rig.settle();
    expect(wizard.step()).toBe("welcome");
    expect(wizard.stepNumber()).toBe(1);
    // Before a session the status cannot be read (the contract: /box/status wants one), so the
    // window is unknown; the login's refusal is the word on the button.
    expect(wizard.presenceOpen()).toBeNull();
    expect(wizard.canProceed()).toBe(false);
    expect(await wizard.login("bcentral-setup")).toBe(false);
    expect(wizard.error()?.code).toBe("presence_required");
    box.pressButton();
    // A wrong password is bad_password; the right one logs in, and the status follows.
    expect(await wizard.login("not-the-one")).toBe(false);
    expect(wizard.error()?.code).toBe("bad_password");
    expect(await wizard.login("bcentral-setup")).toBe(true);
    expect(wizard.loggedIn()).toBe(true);
    expect(wizard.error()).toBeNull();
    expect(wizard.presenceOpen()).toBe(true);
    expect(box.auditKinds).toContain("login:setup");
    expect(wizard.canProceed()).toBe(true);
    wizard.next();
    expect(wizard.step()).toBe("association");
    expect(wizard.stepNumber()).toBe(2);
  });

  it("the association step holds the contract's patterns and suggests the short name; the wifi step defaults the SSID and generates the passphrase", async () => {
    rig = await boxRig();
    const { wizard } = rig;
    await reachAssociation(rig);
    expect(wizard.canProceed()).toBe(false);
    wizard.drafts.associationName = "Grundejerforeningen Vestre Fælled";
    wizard.drafts.boxName = "GVF";
    expect(wizard.faults()).toEqual({ boxName: "boxName" });
    wizard.drafts.boxName = "gvf.evil";
    expect(wizard.faults().boxName).toBe("boxName");
    wizard.drafts.boxName = "gvf";
    expect(wizard.faults()).toEqual({});
    expect(wizard.boxUrl()).toBe("https://gvf.box.bcentral.dk");
    expect(wizard.boxNameProvisional()).toBe(true);
    wizard.next();
    expect(wizard.step()).toBe("wifi");
    expect(wizard.drafts.ssid).toBe("BCentral-GVF");
    expect(wizard.drafts.passphrase).toMatch(PASSPHRASE_PATTERN);
    expect(wizard.drafts.passphrase.split("-")).toHaveLength(5);
    const first = wizard.drafts.passphrase;
    wizard.generatePassphrase();
    expect(wizard.drafts.passphrase).not.toBe(first);
    // The agent's rule, refused as typed: a hash in the SSID, an edge space.
    wizard.drafts.ssid = "BCentral#GVF";
    expect(wizard.faults().ssid).toBe("ssidUnsafe");
    wizard.drafts.ssid = "BCentral GVF ";
    expect(wizard.faults().ssid).toBe("ssidUnsafe");
    wizard.drafts.ssid = "æ".repeat(17);
    expect(wizard.faults().ssid).toBe("ssid");
    wizard.drafts.ssid = "BCentral-GVF";
    expect(wizard.canProceed()).toBe(true);
    wizard.back();
    expect(wizard.step()).toBe("association");
    wizard.next();
    expect(wizard.drafts.ssid).toBe("BCentral-GVF");
  });

  it("the uplink step needs the network for wifi and the APN for LTE, and offers the agent's scan", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await reachAssociation(rig);
    wizard.drafts.associationName = "GVF";
    wizard.drafts.boxName = "gvf";
    wizard.next();
    wizard.next();
    expect(wizard.step()).toBe("uplink");
    expect(wizard.drafts.uplinkKind).toBe("none");
    expect(wizard.canProceed()).toBe(true);
    wizard.drafts.uplinkKind = "wifi";
    expect(wizard.faults()).toEqual({ uplinkSsid: "ssid", uplinkPassphrase: "passphrase" });
    box.boxStatus = {
      ...box.boxStatus,
      uplink: {
        kind: "none",
        up: false,
        scan: [
          { ssid: "Hjemmenet", signal: -58 },
          { ssid: "Nabo", signal: -80 },
        ],
      },
    };
    await rig.until(() => wizard.wifiScan().length === 2);
    wizard.drafts.uplinkSsid = wizard.wifiScan()[0]?.ssid ?? "";
    wizard.drafts.uplinkPassphrase = "sommer\\shus";
    expect(wizard.faults()).toEqual({ uplinkPassphrase: "passphraseUnsafe" });
    wizard.drafts.uplinkPassphrase = "sommerhus2026";
    expect(wizard.canProceed()).toBe(true);
    wizard.drafts.uplinkKind = "lte";
    expect(wizard.faults()).toEqual({ apn: "apn" });
    wizard.drafts.apn = "internet";
    expect(wizard.canProceed()).toBe(true);
    wizard.drafts.uplinkKind = "ethernet";
    expect(wizard.faults()).toEqual({});
  });

  it("the passwords step generates both, takes the pairing code and the certificate, and Apply enrols, saves, applies and watches", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig);
    expect(wizard.stepNumber()).toBe(5);
    expect(wizard.drafts.staffPassword.length).toBeGreaterThanOrEqual(12);
    expect(wizard.drafts.adminPassword.length).toBeGreaterThanOrEqual(12);
    expect(wizard.drafts.staffPassword).not.toBe(wizard.drafts.adminPassword);
    expect(wizard.pairing.url).toBe("https://hub.bcentral.dk");
    // No token for deSEC is a fault; manual needs none; a bad pairing code is one.
    expect(wizard.faults()).toEqual({ certToken: "certToken" });
    wizard.drafts.certToken = "pQ7xJ3mK9vL2nR8tW4yB6cD1fG5h";
    expect(wizard.faults()).toEqual({});
    wizard.pairing.code = "abc";
    expect(wizard.faults()).toEqual({ pairingCode: "pairingCode" });
    wizard.pairing.code = "";
    expect(wizard.canProceed()).toBe(true);
    const label = wizard.label();
    expect(label.ssid).toBe("BCentral-GVF");
    expect(label.setupPassword).toBe("bcentral-setup");
    expect(label.staffPassword).toBe(wizard.drafts.staffPassword);

    await wizard.apply();
    expect(wizard.step()).toBe("done");
    expect(wizard.applyPhase()).toBe("watching");
    expect(wizard.error()).toBeNull();
    // The device the wizard runs on is the association's first, enrolled by setup as admin.
    const deviceId = wizard.deviceId();
    expect(deviceId).not.toBeNull();
    expect(rig.deviceId()).toBe(deviceId);
    const device = box.devices.get(deviceId ?? "");
    expect(device?.role).toBe("admin");
    expect(device?.enrolledBy).toBe("setup");
    expect(box.deviceNames.get(deviceId ?? "")).toBe("Test iPad");
    expect(box.auditKinds).toContain("enrolled:setup");
    // The box holds what was typed: the contract's example, the passwords hashed apart.
    expect(box.boxConfig).toEqual({
      association: { name: "Grundejerforeningen Vestre Fælled", boxName: "gvf" },
      wifi: { ssid: "BCentral-GVF", passphrase: wizard.drafts.passphrase },
      uplink: { kind: "wifi", wifi: { ssid: "Hjemmenet", passphrase: "sommerhus2026" } },
      certificate: { provider: "desec", token: "pQ7xJ3mK9vL2nR8tW4yB6cD1fG5h" },
      timezone: "Europe/Copenhagen",
      ssh: { enabled: false },
    });
    expect(box.applyCalls).toBe(1);
    const result = wizard.applyResult();
    expect(result?.items.map((item) => item.item)).toEqual([
      "association",
      "wifi",
      "uplink",
      "passwords",
      "certificate",
      "timezone",
      "ssh",
      "mode",
    ]);
    expect(result?.items.every((item) => item.result === "applied")).toBe(true);
    // Watching: no certificate yet and the uplink down → waiting for the uplink.
    expect(wizard.certState()).toBe("waitingUplink");
    expect(wizard.uplinkUp()).toBe(false);
    expect(wizard.modeSwitched()).toBe(false);
    box.boxStatus = { ...box.boxStatus, uplink: { kind: "wifi", up: true, ssid: "Hjemmenet" } };
    await rig.until(() => wizard.uplinkUp());
    expect(wizard.certState()).toBe("waiting");
    box.boxStatus = {
      ...box.boxStatus,
      mode: "operational",
      cert: { name: "gvf.box.bcentral.dk", daysLeft: 89 },
    };
    await rig.until(() => wizard.modeSwitched());
    expect(wizard.certState()).toBe("issued");
    expect(WIZARD_STEPS).toHaveLength(5);
  });

  it("with a pairing code the apply waits for the uplink, then pairs; a refused code can be retried", async () => {
    rig = await boxRig();
    const { wizard, box, net } = rig;
    await fillToPasswords(rig);
    wizard.drafts.certProvider = "manual";
    wizard.pairing.code = "ABCDEFGHIJKLMNOP";
    net.pairingCodes.add("ABCDEFGHIJKLMNOP");
    await wizard.apply();
    expect(wizard.step()).toBe("apply");
    expect(wizard.applyPhase()).toBe("pairing");
    expect(wizard.pairResult()).toBeNull();
    // The uplink comes up: the next poll pairs.
    box.boxStatus = { ...box.boxStatus, uplink: { kind: "wifi", up: true } };
    await rig.until(() => wizard.step() === "done");
    expect(wizard.pairResult()?.name).toBe("hub");
    expect(wizard.pairResult()?.url).toBe(NET);
    expect(wizard.pairError()).toBeNull();
    expect(box.peerRows).toHaveLength(1);
    expect(wizard.boxNameProvisional()).toBe(false);
    expect(wizard.certState()).toBe("manual");
  });

  it("a code the internet hub refuses is a pairing error with a retry; an uplink that never comes up is uplink_down", async () => {
    rig = await boxRig();
    const { wizard, box, net } = rig;
    await fillToPasswords(rig);
    wizard.drafts.certProvider = "manual";
    wizard.pairing.code = "WRONGWRONGWRONG2";
    box.boxStatus = { ...box.boxStatus, uplink: { kind: "wifi", up: true } };
    await wizard.apply();
    await rig.until(() => wizard.step() === "done");
    expect(wizard.pairError()?.code).toBe("bad_code");
    net.pairingCodes.add("RIGHTRIGHTRIGHT2");
    wizard.pairing.code = "RIGHTRIGHTRIGHT2";
    await wizard.retryPairing();
    expect(wizard.pairError()).toBeNull();
    expect(wizard.pairResult()?.name).toBe("hub");

    rig.wizard.stop();
    rig = await boxRig();
    const second = rig;
    await fillToPasswords(second);
    second.wizard.drafts.certProvider = "manual";
    second.wizard.pairing.code = "ABCDEFGHIJKLMNOP";
    await second.wizard.apply();
    expect(second.wizard.applyPhase()).toBe("pairing");
    await second.until(() => second.wizard.step() === "done", 5_000);
    expect(second.wizard.pairError()?.code).toBe("uplink_down");
  });

  it("an apply that the box refuses or cannot reach fails with the code, and Apply again starts over without enrolling twice", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    box.reachable = false;
    await wizard.apply();
    expect(wizard.step()).toBe("apply");
    expect(wizard.applyPhase()).toBe("failed");
    expect(wizard.error()?.code).toBe("offline");
    expect(wizard.deviceId()).toBeNull();
    box.reachable = true;
    // The agent refuses item by item: the result says so, the wizard is still done.
    box.applyOutcome = "failed";
    await wizard.apply();
    expect(wizard.step()).toBe("done");
    expect(wizard.applyResult()?.items[0]).toEqual({
      item: "association",
      result: "failed",
      reason: "the test said so",
    });
    expect(box.devices.size).toBe(1);
    // A third apply (Apply again) keeps the one device: the hub's public_key_in_use is not an error.
    box.applyOutcome = "applied";
    await wizard.apply();
    expect(wizard.applyPhase()).toBe("watching");
    expect(box.devices.size).toBe(1);
    expect(box.applyCalls).toBe(2);
    // Back from a failed apply goes to the passwords step.
    box.reachable = false;
    await wizard.apply();
    expect(wizard.applyPhase()).toBe("failed");
    wizard.back();
    expect(wizard.step()).toBe("passwords");
  });

  it("on a plain-http origin (no WebCrypto key store) the enrolment is skipped and said, and the apply goes on", async () => {
    rig = await boxRig({ canEnrol: () => false });
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    await wizard.apply();
    expect(wizard.step()).toBe("done");
    expect(wizard.enrolSkipped()).toBe(true);
    expect(wizard.deviceId()).toBeNull();
    expect(box.devices.size).toBe(0);
    expect(box.boxConfig).not.toBeNull();
    expect(box.applyCalls).toBe(1);
  });
});
