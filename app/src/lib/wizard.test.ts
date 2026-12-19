// The setup wizard's state machine (P4-10, P4-18) against a box hub in memory in setup mode: the
// button watched live over the public presence route before anyone logs in, the setup password,
// the five steps with their faults and defaults, the generated secrets, the apply — the
// configuration the box holds, the agent's per-item result, no device enrolled (the contract's
// first-device rule) — the pairing once the uplink is up with the time it waited, the
// certificate's state and the switch to operational mode; and the two ways an apply fails.

import { afterEach, describe, expect, it } from "vitest";
import { Decrypter } from "age-encryption";
import { AGE_IDENTITY, AGE_RECIPIENT, generateBackupKey } from "./backupKey.ts";
import { PASSPHRASE_PATTERN } from "./boxConfig.ts";
import { cards as printedCards } from "./cards.svelte.ts";
import {
  AGENT_WAIT_SECONDS,
  APPLY_CONFIRM_MS,
  WIZARD_STEPS,
  stickSummary,
} from "./wizard.svelte.ts";
import daCatalog from "../i18n/da.json";
import enCatalog from "../i18n/en.json";

const en = enCatalog as Record<string, string>;
const da = daCatalog as Record<string, string>;
import { boxRig, type BoxRig } from "../test-support/boxRig.ts";
import { NET } from "../test-support/syncRig.ts";

let rig: BoxRig | null = null;

afterEach(() => {
  rig?.wizard.stop();
  rig = null;
});

// The first step: the button (seen over the public route), then the setup password.
async function reachAssociation(r: BoxRig): Promise<void> {
  await r.wizard.start();
  await r.settle();
  expect(r.wizard.domain()).toBe("bcentral.dk");
  r.box.pressButton();
  await r.until(() => r.wizard.presenceOpen() === true);
  expect(await r.wizard.login("bcentral-setup")).toBe(true);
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

describe("the setup wizard (P4-10, P4-18)", () => {
  it("the welcome step watches the button over the public presence route before any login, and opens the password once it was pressed", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    expect(wizard.step()).toBe("welcome");
    expect(wizard.stepNumber()).toBe(1);
    // Before the box answered: unknown, the field closed.
    expect(wizard.presenceOpen()).toBeNull();
    expect(wizard.canLogin()).toBe(false);
    await wizard.start();
    // The box answers over GET /box/presence without a session: the button was not pressed.
    await rig.until(() => wizard.presenceOpen() === false);
    expect(wizard.canLogin()).toBe(false);
    expect(wizard.canProceed()).toBe(false);
    expect(box.requestsTo("/box/presence").length).toBeGreaterThan(0);
    expect(box.requestsTo("/box/status")).toHaveLength(0);
    expect(rig.browser.jars.get(box.origin)).toBeUndefined();
    // A login forced through while the window is closed is the hub's refusal.
    expect(await wizard.login("bcentral-setup")).toBe(false);
    expect(wizard.error()?.code).toBe("presence_required");
    // The button is pressed: the next poll says so, live, and the field opens.
    box.pressButton();
    await rig.until(() => wizard.presenceOpen() === true);
    expect(wizard.canLogin()).toBe(true);
    // A wrong password is bad_password; the right one logs in, and the status follows.
    expect(await wizard.login("not-the-one")).toBe(false);
    expect(wizard.error()?.code).toBe("bad_password");
    expect(await wizard.login("bcentral-setup")).toBe(true);
    expect(wizard.loggedIn()).toBe(true);
    expect(wizard.canLogin()).toBe(false);
    expect(wizard.error()).toBeNull();
    expect(wizard.presenceOpen()).toBe(true);
    expect(box.auditKinds).toContain("login:setup");
    expect(wizard.canProceed()).toBe(true);
    // Logged in, the status is what is polled; the window closing shows there too.
    await rig.until(() => box.requestsTo("/box/status").length > 0);
    box.pressButton(false);
    await rig.until(() => wizard.presenceOpen() === false);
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
          { ssid: "Hjemmenet", signal: -58, band: "2.4 GHz" },
          { ssid: "Nabo", signal: -80, band: "2.4 GHz" },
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

  it("the passwords step generates both, takes the pairing code and the certificate, and Apply saves, applies and watches without enrolling anybody", async () => {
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
    wizard.drafts.certToken = "test-desec-token-not-real-0001";
    expect(wizard.faults()).toEqual({});
    wizard.pairing.code = "abc";
    expect(wizard.faults()).toEqual({ pairingCode: "pairingCode" });
    wizard.pairing.code = "";
    expect(wizard.canProceed()).toBe(true);
    // The backup key (P5-12) was made on the way into the step; the cards carry everything.
    await rig.until(() => wizard.backupKey() !== null);
    const key = wizard.backupKey()!;
    expect(key.identity).toMatch(AGE_IDENTITY);
    expect(key.recipient).toMatch(AGE_RECIPIENT);
    const cards = wizard.cards();
    expect(cards.ssid).toBe("BCentral-GVF");
    expect(cards.setupPassword).toBe("bcentral-setup");
    expect(cards.staffPassword).toBe(wizard.drafts.staffPassword);
    expect(cards.adminPassword).toBe(wizard.drafts.adminPassword);
    expect(cards.backupKey).toBe(key.identity);

    await wizard.apply();
    expect(wizard.step()).toBe("done");
    expect(wizard.applyPhase()).toBe("watching");
    expect(wizard.error()).toBeNull();
    // The contract's first-device rule: the wizard enrols nobody; the first device comes in
    // with the admin password on the box's HTTPS address.
    expect(box.devices.size).toBe(0);
    expect(rig.deviceId()).toBe("");
    expect(box.paths().filter((p) => p === "POST /auth/enroll")).toEqual([]);
    expect(box.auditKinds).not.toContain("enrolled:setup");
    // The box holds what was typed: the contract's example, the passwords hashed apart.
    expect(box.boxConfig).toEqual({
      association: { name: "Grundejerforeningen Vestre Fælled", boxName: "gvf" },
      wifi: { ssid: "BCentral-GVF", passphrase: wizard.drafts.passphrase },
      uplink: { kind: "wifi", wifi: { ssid: "Hjemmenet", passphrase: "sommerhus2026" } },
      certificate: { provider: "desec", token: "test-desec-token-not-real-0001" },
      timezone: "Europe/Copenhagen",
      ssh: { enabled: false },
      // Only the public half goes to the box; the private half is on the cards alone.
      backups: { recipient: key.recipient },
      // The display speaks the language of the browser that ran the wizard (P5-21).
      display: { model: "none", showWifiQr: true, language: "en" },
    });
    expect(JSON.stringify(box.requests)).not.toContain("AGE-SECRET-KEY");
    expect(printedCards()).toEqual(wizard.cards());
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
    // Switched: nothing is polled any more, not even when the page comes back (P5-03).
    const asked = box.requestsTo("/box/status").length;
    await wizard.start();
    await rig.settle();
    expect(box.requestsTo("/box/status")).toHaveLength(asked);
  });

  it("the switch is seen without a session too: the presence route is gone, or a box with its certificate stops answering; a box that is merely away has not switched (P5-03)", async () => {
    rig = await boxRig();
    const first = rig;
    await fillToPasswords(first, "none");
    first.wizard.drafts.certProvider = "manual";
    await first.wizard.apply();
    // Away, with no certificate seen: the wizard goes on asking.
    first.box.reachable = false;
    const away = first.box.requestsTo("/box/presence").length;
    await first.settle();
    expect(first.wizard.modeSwitched()).toBe(false);
    // Back, its setup session gone but still in setup mode: not switched either.
    first.box.setupSessions.clear();
    first.box.reachable = true;
    await first.until(() => first.box.requestsTo("/box/presence").length > away);
    expect(first.wizard.modeSwitched()).toBe(false);
    first.box.mode = "operational";
    await first.until(() => first.wizard.modeSwitched());
    expect(first.wizard.certState()).toBe("issued");

    rig.wizard.stop();
    rig = await boxRig();
    const second = rig;
    await fillToPasswords(second, "none");
    second.wizard.drafts.certProvider = "manual";
    await second.wizard.apply();
    second.box.boxStatus = {
      ...second.box.boxStatus,
      cert: { name: "gvf.box.bcentral.dk", daysLeft: 89 },
    };
    await second.until(() => second.wizard.certState() === "issued");
    expect(second.wizard.modeSwitched()).toBe(false);
    second.box.reachable = false;
    await second.until(() => second.wizard.modeSwitched());
  });

  it("the last step shows the manual provider's TXT record from the status as soon as the box names it, and none once the box has switched (P5-25)", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    await wizard.apply();
    expect(wizard.step()).toBe("done");
    expect(wizard.stepNumber()).toBe(5);
    expect(wizard.certState()).toBe("manual");
    expect(wizard.pendingChallenge()).toBeNull();
    const challenge = {
      name: "_acme-challenge.gvf.box.bcentral.dk",
      type: "TXT" as const,
      value: "acme-challenge-value-not-real-0001",
      since: "2026-12-09T18:00:00Z",
    };
    box.boxStatus = {
      ...box.boxStatus,
      cert: {
        name: "gvf.box.bcentral.dk",
        daysLeft: null,
        provider: "manual",
        pendingChallenge: challenge,
      },
    };
    await rig.until(() => wizard.pendingChallenge() !== null);
    expect(wizard.pendingChallenge()).toEqual(challenge);
    box.mode = "operational";
    box.boxStatus = {
      ...box.boxStatus,
      mode: "operational",
      cert: { name: "gvf.box.bcentral.dk", daysLeft: 89 },
    };
    await rig.until(() => wizard.modeSwitched());
    expect(wizard.pendingChallenge()).toBeNull();
  });

  it("a spare box takes over from a stick (P5-12): the copies offered, the newest chosen, the key encrypted to the box's one-time recipient, a refusal named, and done once the box has left setup mode", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    const takeover = wizard.takeover;
    const cardKey = await generateBackupKey();
    const oneTime = await generateBackupKey();
    const copy = (id: string, at: string) => ({
      id,
      at,
      reason: "activity",
      boxName: "gvf",
      sizeBytes: 2_400_000,
      entries: 41,
      incidents: 2,
      register: 12,
      hubVersion: "1.0.0",
      schemaVersion: 7,
    });
    await wizard.start();
    box.pressButton();
    await rig.until(() => wizard.presenceOpen() === true);
    expect(await wizard.login("bcentral-setup")).toBe(true);

    // No stick in the port: the step says so and offers nothing to take.
    await takeover.open();
    expect(wizard.step()).toBe("takeover");
    // A step outside the five has no number (P5-25): the header says none.
    expect(wizard.stepNumber()).toBeNull();
    expect(takeover.phase()).toBe("choosing");
    expect(takeover.offer()).toBeNull();
    expect(await takeover.submit(cardKey.identity)).toBe(false);
    takeover.cancel();
    expect(wizard.step()).toBe("welcome");

    box.takeoverOffer = {
      recipient: oneTime.recipient,
      stick: null,
      copies: [
        copy("20261208T181500Z-activity", "2026-12-08T18:15:00Z"),
        copy("20261201T030000Z-weekly", "2026-12-01T03:00:00Z"),
      ],
    };
    await takeover.open();
    expect(takeover.offer()?.copies).toHaveLength(2);
    expect(takeover.copy()?.id).toBe("20261208T181500Z-activity");
    expect(takeover.boxUrl()).toBe("https://gvf.box.bcentral.dk");

    // Not a backup key: refused here, nothing sent.
    expect(await takeover.submit("bcentral-setup")).toBe(false);
    expect(takeover.error()?.code).toBe("backup_key_invalid");
    expect(box.takeovers).toHaveLength(0);

    // The box refuses (a wrong key, a changed byte): the file is named, the step stays.
    box.takeoverRefusal = "store.sqlite.age";
    expect(await takeover.submit(cardKey.identity)).toBe(false);
    expect(takeover.error()?.code).toBe("takeover_refused");
    expect(takeover.phase()).toBe("choosing");
    box.takeoverRefusal = null;

    // The older copy picked, the key typed in lower case with spaces as read off the card.
    takeover.choose(takeover.offer()!.copies[1]!);
    const typed = `  ${cardKey.identity.toLowerCase().replace(/(.{8})/g, "$1 ")}\n`;
    expect(await takeover.submit(typed)).toBe(true);
    expect(takeover.phase()).toBe("running");
    const sent = box.takeovers.at(-1)!;
    expect(sent.copy).toBe("20261201T030000Z-weekly");
    expect(sent.boxName).toBe("gvf");
    // Only ciphertext crossed the setup wifi; the one-time key opens it to the card's line.
    expect(JSON.stringify(box.requests)).not.toContain(cardKey.identity);
    const decrypter = new Decrypter();
    decrypter.addIdentity(oneTime.identity);
    const bytes = Uint8Array.from(atob(sent.encryptedKey), (char) => char.charCodeAt(0));
    expect(await decrypter.decrypt(bytes, "text")).toBe(`${cardKey.identity}\n`);

    // The restored box leaves setup mode (and the session with it): done.
    box.setupSessions.clear();
    box.mode = "operational";
    await rig.until(() => takeover.phase() === "done");
    expect(wizard.modeSwitched()).toBe(true);
    // The top bar reads this (P5-20): no longer "in setup".
    expect(rig.portal.switched()).toBe(true);
  });

  it("the first screen says what the stick holds before the takeover step is opened (P5-20)", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    const copy = (id: string, at: string) => ({
      id,
      at,
      reason: "activity" as const,
      boxName: "gvf",
      sizeBytes: 1,
      entries: 1,
      incidents: 0,
      register: 0,
      hubVersion: null,
      schemaVersion: null,
    });
    const stick = (state: string) => ({
      state,
      reason: null,
      label: "BACKUP",
      filesystem: "exfat",
      sizeBytes: 32_000_000_000,
      freeBytes: 31_000_000_000,
      boxName: state === "new" ? null : "gvf",
      adoptedAt: null,
    });
    box.takeoverOffer = {
      recipient: (await generateBackupKey()).recipient,
      stick: stick("foreign"),
      copies: [
        copy("20261208T181500Z-activity", "2026-12-08T18:15:00Z"),
        copy("20261201T030000Z-weekly", "2026-12-01T03:00:00Z"),
      ],
    };
    await wizard.start();
    // The offer is served only while the window is open: nothing is said before the press.
    expect(wizard.stick()).toEqual({ kind: "unknown" });
    box.pressButton();
    await rig.until(() => wizard.stick().kind !== "unknown");
    expect(wizard.step()).toBe("welcome");
    expect(wizard.stick()).toEqual({
      kind: "copies",
      count: 2,
      newestAt: "2026-12-08T18:15:00Z",
      boxName: "gvf",
    });
    // Asked once; "Read the stick again" asks again.
    box.takeoverOffer = { ...box.takeoverOffer, stick: null, copies: [] };
    await wizard.readStick();
    expect(wizard.stick()).toEqual({ kind: "none" });
  });

  it("the stick with no agent answering (P5-28): the line says what it waits for, counts as the pairing's wait does, and ends in a sentence that says what to do", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    box.agentSilent = true;
    await wizard.start();
    box.pressButton();
    await rig.until(() => wizard.stick().kind === "reading");
    expect(wizard.stick()).toEqual({ kind: "reading", waited: 0, max: AGENT_WAIT_SECONDS });
    // The polls move the count on, as they move the pairing's.
    rig.advance(12_000);
    await rig.until(() => {
      const stick = wizard.stick();
      return stick.kind === "reading" && stick.waited >= 12;
    });
    expect(wizard.stick()).toMatchObject({ kind: "reading", max: 30 });
    // The hub gives up on its agent at 30 s (504 agent_timeout): the line says after how long.
    rig.advance(18_000);
    await rig.until(() => wizard.stick().kind === "noAnswer");
    const ended = wizard.stick();
    expect(ended.kind).toBe("noAnswer");
    expect(ended.kind === "noAnswer" && ended.waited >= 30 && ended.waited <= 31).toBe(true);
    // Both languages say what to do: wait, read again (the button's own words), restart the box.
    expect(en["box.wizard.welcome.stick.noAnswer"]).toContain(en["box.wizard.welcome.stick.read"]);
    expect(da["box.wizard.welcome.stick.noAnswer"]).toContain(da["box.wizard.welcome.stick.read"]);
    expect(en["box.wizard.welcome.stick.noAnswer"]).toContain("restart the box");
    expect(da["box.wizard.welcome.stick.noAnswer"]).toContain("genstart boksen");
    expect(en["box.wizard.welcome.stick.reading"]).toContain("{waited} s of at most {max} s");
    expect(da["box.wizard.welcome.stick.reading"]).toContain("{waited} s af højst {max} s");
    // The agent answers again: "Read the stick again" gives the stick's own sentence.
    box.agentSilent = false;
    box.takeoverOffer = {
      recipient: (await generateBackupKey()).recipient,
      stick: null,
      copies: [],
    };
    await wizard.readStick();
    expect(wizard.stick()).toEqual({ kind: "none" });
  });

  it("the stick's sentence from the offer: none, refused, unusable, not adopted, empty, copies (P5-20)", () => {
    const offer = (state: string | null, copies: number) =>
      ({
        recipient: "age1",
        stick:
          state === null
            ? null
            : {
                state,
                reason: null,
                label: null,
                filesystem: null,
                sizeBytes: null,
                freeBytes: null,
                boxName: null,
                adoptedAt: null,
              },
        copies: Array.from({ length: copies }, (_, index) => ({
          id: `c${index}`,
          at: `2026-12-0${index + 1}T00:00:00Z`,
          reason: "weekly",
          boxName: "gvf",
          sizeBytes: 1,
          entries: 1,
          incidents: 0,
          register: 0,
          hubVersion: null,
          schemaVersion: null,
        })),
      }) as Parameters<typeof stickSummary>[0];
    expect(stickSummary(null).kind).toBe("unknown");
    expect(stickSummary(offer(null, 0)).kind).toBe("none");
    expect(stickSummary(offer("refused", 0)).kind).toBe("refused");
    expect(stickSummary(offer("unusable", 0)).kind).toBe("unusable");
    expect(stickSummary(offer("new", 0)).kind).toBe("notAdopted");
    expect(stickSummary(offer("adopted", 0)).kind).toBe("empty");
    expect(stickSummary(offer("foreign", 0)).kind).toBe("empty");
    expect(stickSummary(offer("adopted", 3))).toEqual({
      kind: "copies",
      count: 3,
      newestAt: "2026-12-01T00:00:00Z",
      boxName: "gvf",
    });
  });

  it("a takeover the box gives up on after accepting it says why (P5-12)", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    const key = await generateBackupKey();
    await wizard.start();
    box.pressButton();
    await rig.until(() => wizard.presenceOpen() === true);
    expect(await wizard.login("bcentral-setup")).toBe(true);
    box.takeoverOffer = {
      recipient: (await generateBackupKey()).recipient,
      stick: null,
      copies: [
        {
          id: "20261208T181500Z-activity",
          at: "2026-12-08T18:15:00Z",
          reason: "activity",
          boxName: "gvf",
          sizeBytes: 1,
          entries: 1,
          incidents: 0,
          register: 0,
          hubVersion: null,
          schemaVersion: null,
        },
      ],
    };
    await wizard.takeover.open();
    expect(await wizard.takeover.submit(key.identity)).toBe(true);
    box.boxStatus = {
      ...box.boxStatus,
      backup: {
        ...(box.boxStatus?.["backup"] as object),
        running: false,
        takeover: { state: "failed", copy: null, message: "the stick was pulled out" },
      },
    };
    await rig.until(() => wizard.takeover.phase() === "failed");
    expect(wizard.takeover.message()).toBe("the stick was pulled out");
    expect(wizard.modeSwitched()).toBe(false);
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
    expect(wizard.pairingWaitSeconds()).toBe(0);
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

  it("a code the internet hub refuses or minted for another name is a pairing error with a retry; an uplink that never comes up is uplink_down with the time waited", async () => {
    rig = await boxRig();
    const { wizard, box, net } = rig;
    await fillToPasswords(rig);
    wizard.drafts.certProvider = "manual";
    wizard.pairing.code = "WRONGWRONGWRONG2";
    box.boxStatus = { ...box.boxStatus, uplink: { kind: "wifi", up: true } };
    await wizard.apply();
    await rig.until(() => wizard.step() === "done");
    expect(wizard.pairError()?.code).toBe("bad_code");
    // A code minted for another box name (P4-18): name_mismatch, and the code is kept.
    net.pairingCodes.add("OTHERNAMEOTHERN2");
    net.pairingCodeNames.set("OTHERNAMEOTHERN2", "other");
    wizard.pairing.code = "OTHERNAMEOTHERN2";
    await wizard.retryPairing();
    expect(wizard.pairError()?.code).toBe("name_mismatch");
    expect(net.pairingCodes.has("OTHERNAMEOTHERN2")).toBe(true);
    net.pairingCodes.add("RIGHTRIGHTRIGHT2");
    net.pairingCodeNames.set("RIGHTRIGHTRIGHT2", "gvf");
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
    const timeout = second.wizard.pairError();
    expect(timeout?.code).toBe("uplink_down");
    expect(timeout?.details["waitedSeconds"]).toBe(second.wizard.pairingWaitedSeconds());
    expect(timeout?.message).toContain("did not come up within");
  });

  it("an apply that the box refuses or cannot reach fails with the code, and Apply again starts over", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    box.reachable = false;
    await wizard.apply();
    expect(wizard.step()).toBe("apply");
    expect(wizard.applyPhase()).toBe("failed");
    expect(wizard.error()?.code).toBe("offline");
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
    expect(box.devices.size).toBe(0);
    // A third apply (Apply again) goes through the same way.
    box.applyOutcome = "applied";
    await wizard.apply();
    expect(wizard.applyPhase()).toBe("watching");
    expect(box.applyCalls).toBe(2);
    // Back from a failed apply goes to the passwords step.
    box.reachable = false;
    await wizard.apply();
    expect(wizard.applyPhase()).toBe("failed");
    wizard.back();
    expect(wizard.step()).toBe("passwords");
  });
});

// The first setup on the real box (2026-12-19): the apply restarts the box's wifi under the tab.
describe("the wizard finds its way back after its own Apply (P5-35)", () => {
  const challenge = {
    name: "_acme-challenge.gvf.box.bcentral.dk",
    type: "TXT" as const,
    value: "acme-challenge-value-not-real-0001",
    since: "2026-12-05T10:05:00Z",
  };

  it("an apply whose answer is lost while the wifi restarts goes on once the box answers again: the status names the apply, and the tab reaches the last step", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    // The hub takes the apply and the agent makes it; the answer never reaches the tab.
    box.loseAnswers.add("POST /box/apply");
    await wizard.apply();
    expect(box.applyCalls).toBe(1);
    // Before this task: failed, "offline" in red, and the status polls changed nothing.
    expect(wizard.step()).toBe("apply");
    expect(wizard.applyPhase()).toBe("reconnecting");
    expect(wizard.error()).toBeNull();
    // The device is between the two wifis: nothing answers, the wizard waits.
    box.reachable = false;
    await rig.settle();
    expect(wizard.applyPhase()).toBe("reconnecting");
    // On the staff wifi the box answers again, and its status names the apply.
    box.reachable = true;
    await rig.until(() => wizard.step() === "done");
    expect(wizard.applyPhase()).toBe("watching");
    expect(wizard.error()).toBeNull();
    const passwords = wizard.applyResult()?.items.find((item) => item.item === "passwords");
    expect(passwords?.result).toBe("applied");
    expect(box.applyCalls).toBe(1);
    // The last step, as after an answer: the manual provider's record once the box names it.
    expect(wizard.certState()).toBe("manual");
    box.boxStatus = {
      ...box.boxStatus,
      cert: {
        name: "gvf.box.bcentral.dk",
        daysLeft: null,
        provider: "manual",
        pendingChallenge: challenge,
      },
    };
    await rig.until(() => wizard.pendingChallenge() !== null);
    expect(wizard.pendingChallenge()).toEqual(challenge);
  });

  it("an apply the box does not name within the hub's wait is not_applied; a status that names it later still goes on", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    box.loseAnswers.add("POST /box/apply");
    await wizard.apply();
    expect(wizard.applyPhase()).toBe("reconnecting");
    // As if the agent had not made it: the status names no apply.
    const made = box.lastApply;
    box.lastApply = null;
    await rig.settle();
    expect(wizard.applyPhase()).toBe("reconnecting");
    rig.advance(APPLY_CONFIRM_MS + 1_000);
    await rig.until(() => wizard.applyPhase() === "failed");
    expect(wizard.error()?.code).toBe("not_applied");
    expect(wizard.step()).toBe("apply");
    expect(en["box.error.not_applied"]).toBeDefined();
    expect(da["box.error.not_applied"]).toBeDefined();
    // An agent slower than the hub's wait: the apply shows up after all, and the wizard goes on.
    box.lastApply = made;
    await rig.until(() => wizard.step() === "done");
    expect(wizard.error()).toBeNull();
  });

  it("a reload after Apply opens the last step with the box's configuration — the certificate, the TXT record, the address — and Set up again is one click away", async () => {
    rig = await boxRig();
    const { box } = rig;
    await fillToPasswords(rig, "none");
    rig.wizard.drafts.certProvider = "manual";
    const passphrase = rig.wizard.drafts.passphrase;
    await rig.wizard.apply();
    expect(rig.wizard.step()).toBe("done");
    box.boxStatus = {
      ...box.boxStatus,
      cert: {
        name: "gvf.box.bcentral.dk",
        daysLeft: null,
        provider: "manual",
        pendingChallenge: challenge,
      },
    };

    const page = rig.reload();
    expect(page.step()).toBe("welcome");
    await page.start();
    expect(page.step()).toBe("done");
    expect(page.resumed()).toBe(true);
    expect(page.loggedIn()).toBe(true);
    expect(page.applyPhase()).toBe("watching");
    expect(page.applyResult()).toBeNull();
    expect(page.drafts.associationName).toBe("Grundejerforeningen Vestre Fælled");
    expect(page.drafts.ssid).toBe("BCentral-GVF");
    expect(page.boxUrl()).toBe("https://gvf.box.bcentral.dk");
    expect(page.certState()).toBe("manual");
    await rig.until(() => page.pendingChallenge() !== null);
    expect(page.pendingChallenge()).toEqual(challenge);
    // The secrets were shown once: not here.
    expect(page.drafts.staffPassword).toBe("");
    expect(page.cards().adminPassword).toBeNull();

    page.setUpAgain();
    expect(page.step()).toBe("association");
    expect(page.resumed()).toBe(false);
    expect(page.applyPhase()).toBe("idle");
    expect(page.drafts.boxName).toBe("gvf");
    page.next();
    expect(page.step()).toBe("wifi");
    expect(page.drafts.passphrase).toBe(passphrase);
  });

  it("a reload without a setup session is the welcome step; with one and nothing applied, the welcome step logged in", async () => {
    rig = await boxRig();
    const { box } = rig;
    await reachAssociation(rig);
    // Logged in, nothing applied: the welcome step without the password.
    const logged = rig.reload();
    await logged.start();
    expect(logged.step()).toBe("welcome");
    expect(logged.loggedIn()).toBe(true);
    expect(logged.resumed()).toBe(false);
    // The session is gone (the box restarted): the welcome step as on a fresh box.
    box.setupSessions.clear();
    const fresh = rig.reload();
    await fresh.start();
    expect(fresh.step()).toBe("welcome");
    expect(fresh.loggedIn()).toBe(false);
  });

  it("the box's 308 to its own name is the switch, seen from the old tab without following it", async () => {
    rig = await boxRig();
    const { wizard, box } = rig;
    await fillToPasswords(rig, "none");
    wizard.drafts.certProvider = "manual";
    await wizard.apply();
    expect(wizard.modeSwitched()).toBe(false);
    // The certificate came and the box switched: its plain-HTTP address redirects everything.
    box.redirectTo = "https://gvf.box.bcentral.dk";
    await rig.until(() => wizard.modeSwitched());
    expect(wizard.certState()).toBe("issued");
    expect(wizard.boxUrl()).toBe("https://gvf.box.bcentral.dk");
    expect(rig.portal.switched()).toBe(true);
    expect(en["box.wizard.done.operational"]).toBeDefined();
    expect(da["box.wizard.done.operational"]).toBeDefined();
  });
});
