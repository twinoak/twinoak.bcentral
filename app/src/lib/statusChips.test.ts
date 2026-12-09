// The status cluster's rule (P2-02; the sync chip and the hub's radio since P4-06) over fakes
// of the stores' states: which chip shows, in which tint, with which words, and what its
// popover says and offers.

import { describe, expect, it } from "vitest";
import {
  backupChipModel,
  certChipModel,
  clockChip,
  peerLine,
  radioChip,
  statusChips,
  storageChip,
  syncChip,
  updateChip,
  uplinkChipModel,
  viaText,
  type BoxInput,
  type ChipInputs,
  type PeerLineInput,
  type RadioInput,
  type StorageInput,
  type SyncInput,
} from "./statusChips.ts";

const syncLive: SyncInput = {
  phase: "live",
  hubRole: "box",
  hubName: "gvf",
  sinceText: "12 s",
  nextAttemptInSeconds: null,
  stats: { pulled: 11, pushed: 2, pendingPush: 0, rejected: 0, replaced: 0 },
};

const radioFine: RadioInput = {
  availability: "ok",
  state: "connected",
  elapsedText: "3 min",
  reason: null,
  blindAfterMinutes: 15,
  radioHubUrl: null,
};

const storageFine: StorageInput = { persisted: true };

// On a box in operational mode with the uplink up and a certificate with months left.
const boxFine: BoxInput = {
  onBox: true,
  uplink: { state: "ok", tint: "neutral", detail: "wifi Hjemmenet" },
  cert: { state: "fine", daysLeft: 89 },
};

const allFine: ChipInputs = {
  sync: syncLive,
  radio: radioFine,
  box: boxFine,
  clock: { trust: "manual", timeText: "12:00:00" },
  storage: storageFine,
  update: { available: false },
};

describe("the sync chip", () => {
  it("live on the box: grey, 'synced 12 s' with 'via box', the numbers in the popover, Sync now", () => {
    const chip = syncChip(syncLive);
    expect(chip.visible).toBe(true);
    expect(chip.tint).toBe("neutral");
    expect(chip.label).toEqual({ key: "sync.synced", params: { elapsed: "12 s" } });
    expect(chip.detail).toEqual({ key: "sync.via.box" });
    expect(chip.sentences[0]).toEqual({ key: "popover.sync.live.box" });
    expect(chip.sentences[1]).toEqual({
      key: "sync.numbers",
      params: { pulled: 11, pushed: 2, pending: 0 },
    });
    expect(chip.action?.kind).toBe("syncNow");
  });

  it("on the internet hub the detail says so, and the popover explains", () => {
    const chip = syncChip({ ...syncLive, hubRole: "internet", hubName: "hub" });
    expect(chip.detail).toEqual({ key: "sync.via.internet" });
    expect(chip.sentences[0]).toEqual({ key: "popover.sync.live.internet" });
    expect(viaText(null)).toBeNull();
  });

  it("stale: warn with the clock, the retry time when one is scheduled", () => {
    const chip = syncChip({
      ...syncLive,
      phase: "stale",
      sinceText: "3 min",
      nextAttemptInSeconds: 8,
    });
    expect(chip.tint).toBe("warn");
    expect(chip.icon).toBe("clock");
    expect(chip.label).toEqual({ key: "sync.synced", params: { elapsed: "3 min" } });
    expect(chip.sentences).toContainEqual({ key: "popover.sync.retry", params: { seconds: 8 } });
  });

  it("unreachable: danger, 'Not connected to the box', no via, the pending count in the numbers", () => {
    const chip = syncChip({
      ...syncLive,
      phase: "unreachable",
      hubRole: null,
      sinceText: null,
      stats: { ...syncLive.stats, pendingPush: 3 },
    });
    expect(chip.tint).toBe("danger");
    expect(chip.label).toEqual({ key: "sync.offline" });
    expect(chip.detail).toBeNull();
    expect(chip.sentences[0]).toEqual({ key: "popover.sync.offline" });
    expect(chip.sentences).toContainEqual({
      key: "sync.numbers",
      params: { pulled: 11, pushed: 2, pending: 3 },
    });
    expect(chip.action?.kind).toBe("syncNow");
  });

  it("logged out: warn with Log in as the action; a rejected count is no sentence — the popover draws it as the button that opens the list (P5-16)", () => {
    const chip = syncChip({ ...syncLive, phase: "loggedOut" });
    expect(chip.tint).toBe("warn");
    expect(chip.action?.kind).toBe("login");
    const rejected = syncChip({ ...syncLive, stats: { ...syncLive.stats, rejected: 2 } });
    expect(rejected.sentences.map((s) => s.key)).toEqual(["popover.sync.live.box", "sync.numbers"]);
  });

  it("a hub the page was not loaded with (P5-16): the popover says to reload, in every phase with a hub, until the reload", () => {
    const reload = { key: "sync.reloadForHub" };
    for (const phase of ["live", "stale", "syncing", "unreachable", "loggedOut"] as const) {
      expect(syncChip({ ...syncLive, phase, reloadForHub: true }).sentences).toContainEqual(reload);
      expect(syncChip({ ...syncLive, phase, reloadForHub: false }).sentences).not.toContainEqual(
        reload,
      );
    }
    // Before the numbers: it is the first thing to know.
    expect(syncChip({ ...syncLive, reloadForHub: true }).sentences[1]).toEqual(reload);
    expect(syncChip(syncLive).sentences).not.toContainEqual(reload);
  });

  it("syncing and setup have no action", () => {
    expect(syncChip({ ...syncLive, phase: "syncing" }).action).toBeNull();
    expect(syncChip({ ...syncLive, phase: "syncing" }).label).toEqual({ key: "sync.syncing" });
    expect(syncChip({ ...syncLive, phase: "setup" }).tint).toBe("warn");
    expect(syncChip({ ...syncLive, phase: "setup" }).label).toEqual({ key: "sync.setup" });
  });

  it("the wizard's done screen: once the box has switched the bar no longer says in setup (P5-20)", () => {
    const done = syncChip({ ...syncLive, phase: "setup", boxSwitched: true });
    expect(done.label).toEqual({ key: "sync.switched" });
    expect(done.tint).toBe("neutral");
    expect(done.sentences).toEqual([{ key: "popover.sync.switched" }]);
    expect(done.action).toBeNull();
  });

  // The box's own round with the internet hub (P4-12).
  const peerFine: PeerLineInput = {
    uplinkUp: true,
    sinceText: "40 s",
    lastError: null,
    syncing: false,
  };

  it("on a box the popover gains the peer line: 'Internet hub: 40 s ago' before the numbers", () => {
    const chip = syncChip({ ...syncLive, peer: peerFine });
    expect(chip.sentences[1]).toEqual({ key: "sync.peer.synced", params: { elapsed: "40 s" } });
    expect(chip.sentences[2]?.key).toBe("sync.numbers");
    // The line is there whatever the chip's own phase; nowhere off a box.
    expect(syncChip({ ...syncLive, phase: "unreachable", peer: peerFine }).sentences[1]).toEqual({
      key: "sync.peer.synced",
      params: { elapsed: "40 s" },
    });
    expect(syncChip({ ...syncLive, peer: null }).sentences[1]?.key).toBe("sync.numbers");
    expect(syncChip(syncLive).sentences[1]?.key).toBe("sync.numbers");
  });

  it("the peer line: waiting for uplink while it is down, syncing, never, and the failed attempt", () => {
    expect(peerLine({ ...peerFine, uplinkUp: false })).toEqual({ key: "sync.peer.waiting" });
    // Down wins over everything: nothing is tried while the uplink is down.
    expect(peerLine({ ...peerFine, uplinkUp: false, lastError: "peer_unreachable" })).toEqual({
      key: "sync.peer.waiting",
    });
    expect(peerLine({ ...peerFine, syncing: true })).toEqual({ key: "sync.peer.syncing" });
    expect(peerLine({ ...peerFine, sinceText: null })).toEqual({ key: "sync.peer.never" });
    expect(peerLine({ ...peerFine, sinceText: null, lastError: "device_revoked" })).toEqual({
      key: "sync.peer.failed",
      params: { error: "device_revoked" },
    });
    expect(peerLine({ ...peerFine, lastError: "peer_unreachable" })).toEqual({
      key: "sync.peer.failedAfter",
      params: { elapsed: "40 s", error: "peer_unreachable" },
    });
  });
});

describe("the radio chip (the hub's radio)", () => {
  it("connected: grey, the state and how long since the last frame; the popover says heard", () => {
    const chip = radioChip(radioFine);
    expect(chip.visible).toBe(true);
    expect(chip.tint).toBe("neutral");
    expect(chip.icon).toBe("dot");
    expect(chip.label).toEqual({ key: "radio.status.connected" });
    expect(chip.detail).toEqual({ key: "chip.radio.heard", params: { elapsed: "3 min" } });
    expect(chip.sentences).toEqual([{ key: "radio.heard", params: { elapsed: "3 min" } }]);
    expect(chip.action?.kind).toBe("openRadio");
  });

  it("connected with nothing heard yet says so and has no detail", () => {
    const chip = radioChip({ ...radioFine, elapsedText: null });
    expect(chip.detail).toBeNull();
    expect(chip.sentences).toEqual([{ key: "handover.radio.never" }]);
  });

  it("blind: danger, keeps the elapsed time, explains the hub's blind time", () => {
    const chip = radioChip({ ...radioFine, state: "blind", elapsedText: "17 min" });
    expect(chip.tint).toBe("danger");
    expect(chip.label).toEqual({ key: "radio.status.blind" });
    expect(chip.detail).toEqual({ key: "chip.radio.heard", params: { elapsed: "17 min" } });
    expect(chip.sentences).toEqual([{ key: "radio.blindHelp", params: { minutes: 15 } }]);
  });

  it("connecting: warn, one sentence, the radio page as the action", () => {
    const chip = radioChip({ ...radioFine, state: "connecting", elapsedText: null });
    expect(chip.tint).toBe("warn");
    expect(chip.sentences).toEqual([{ key: "popover.radio.connecting" }]);
    expect(chip.action?.kind).toBe("openRadio");
  });

  it("disconnected on the hub: danger, the reason and that the hub reconnects by itself", () => {
    const chip = radioChip({
      ...radioFine,
      state: "disconnected",
      elapsedText: null,
      reason: "unplugged",
    });
    expect(chip.tint).toBe("danger");
    expect(chip.label).toEqual({ key: "radio.status.disconnected" });
    expect(chip.sentences).toEqual([
      { key: "radio.reason.unplugged" },
      { key: "popover.radio.hubReconnects" },
    ]);
    expect(radioChip({ ...radioFine, state: "disconnected", reason: null }).sentences[0]).toEqual({
      key: "popover.radio.disconnected",
    });
  });

  it("on a hub without a radio: danger, 'the radio is on the box', nothing to do here", () => {
    const chip = radioChip({
      ...radioFine,
      availability: "noRadioHere",
      state: null,
      radioHubUrl: "https://gvf.box.bcentral.dk",
    });
    expect(chip.tint).toBe("danger");
    expect(chip.label).toEqual({ key: "radio.status.elsewhere" });
    expect(chip.sentences).toEqual([{ key: "popover.radio.elsewhere" }]);
    expect(chip.action).toBeNull();
  });

  it("with no hub reachable: danger, 'No radio', not connected to the box", () => {
    const chip = radioChip({ ...radioFine, availability: "offline", state: null });
    expect(chip.tint).toBe("danger");
    expect(chip.label).toEqual({ key: "radio.status.disconnected" });
    expect(chip.sentences).toEqual([{ key: "popover.radio.offline" }]);
  });

  it("without a session the radio is not known (P5-16): grey 'Radio', never the last state seen, nothing to open", () => {
    // The inputs still say "connected, heard 3 min ago": none of it is shown.
    const chip = radioChip({ ...radioFine, availability: "loggedOut" });
    expect(chip.tint).toBe("neutral");
    expect(chip.label).toEqual({ key: "radio.status.unknown" });
    expect(chip.detail).toBeNull();
    expect(chip.sentences).toEqual([{ key: "popover.radio.loggedOut" }]);
    expect(chip.action).toBeNull();
  });

  it("before the hub has said anything: grey and short", () => {
    const chip = radioChip({ ...radioFine, availability: "unknown", state: null });
    expect(chip.tint).toBe("neutral");
    expect(chip.label).toEqual({ key: "radio.status.unknown" });
  });
});

describe("the box's two chips (P4-10)", () => {
  it("the uplink chip: grey with the kind and the name while up, warn while down, grey 'No uplink' when none; hidden off a box", () => {
    const up = uplinkChipModel(boxFine);
    expect(up.visible).toBe(true);
    expect(up.tint).toBe("neutral");
    expect(up.label).toEqual({ key: "box.uplink.title" });
    expect(up.detail).toEqual({ key: "box.uplink.detail", params: { detail: "wifi Hjemmenet" } });
    expect(up.sentences).toEqual([{ key: "popover.uplink.up" }]);
    expect(up.action?.kind).toBe("openBoxStatus");
    const down = uplinkChipModel({
      ...boxFine,
      uplink: { state: "warn", tint: "warn", detail: "wifi Hjemmenet" },
    });
    expect(down.tint).toBe("warn");
    expect(down.label).toEqual({ key: "box.uplink.down" });
    const none = uplinkChipModel({
      ...boxFine,
      uplink: { state: "off", tint: "neutral", detail: null },
    });
    expect(none.visible).toBe(true);
    expect(none.tint).toBe("neutral");
    expect(none.label).toEqual({ key: "box.uplink.none" });
    expect(none.detail).toBeNull();
    expect(uplinkChipModel({ ...boxFine, onBox: false }).visible).toBe(false);
    expect(uplinkChipModel({ ...boxFine, uplink: null }).visible).toBe(false);
  });

  it("the certificate chip folds into the clock-like pattern: hidden while fine, warn under 14 days, danger expired or absent", () => {
    expect(certChipModel(boxFine).visible).toBe(false);
    const soon = certChipModel({ ...boxFine, cert: { state: "warn", daysLeft: 9 } });
    expect(soon.visible).toBe(true);
    expect(soon.tint).toBe("warn");
    expect(soon.icon).toBe("clock");
    expect(soon.label).toEqual({ key: "box.cert.days", params: { n: 9 } });
    expect(soon.sentences).toEqual([{ key: "popover.cert.warn", params: { n: 9 } }]);
    const expired = certChipModel({ ...boxFine, cert: { state: "danger", daysLeft: 0 } });
    expect(expired.tint).toBe("danger");
    expect(expired.label).toEqual({ key: "box.cert.expired" });
    const absent = certChipModel({ ...boxFine, cert: { state: "danger", daysLeft: null } });
    expect(absent.label).toEqual({ key: "box.cert.absent" });
    expect(absent.action?.kind).toBe("openBoxStatus");
    expect(
      certChipModel({ ...boxFine, onBox: false, cert: { state: "danger", daysLeft: null } })
        .visible,
    ).toBe(false);
    expect(certChipModel({ ...boxFine, cert: null }).visible).toBe(false);
  });
});

describe("the clock chip", () => {
  it("unconfirmed: warn with the clock icon, the time and the trust sentence, no action button", () => {
    const chip = clockChip({ trust: "unknown", timeText: "12:00:00" });
    expect(chip.tint).toBe("warn");
    expect(chip.icon).toBe("clock");
    expect(chip.label).toEqual({ key: "chip.clock.notConfirmed" });
    expect(chip.sentences).toEqual([
      { key: "settings.clockNow", params: { time: "12:00:00" } },
      { key: "settings.clockTrust.unknown" },
    ]);
    expect(chip.action).toBeNull();
  });

  it("confirmed by hand: grey with a check", () => {
    expect(clockChip({ trust: "manual", timeText: "x" }).tint).toBe("neutral");
    expect(clockChip({ trust: "manual", timeText: "x" }).icon).toBe("check");
    expect(clockChip({ trust: "manual", timeText: "x" }).label).toEqual({
      key: "chip.clock.confirmed",
    });
  });

  it("taken from the box (P4-15): green with a check, nothing to confirm", () => {
    const chip = clockChip({ trust: "ntp", timeText: "x" });
    expect(chip.tint).toBe("ok");
    expect(chip.icon).toBe("check");
    expect(chip.label).toEqual({ key: "chip.clock.synced" });
    expect(chip.sentences[1]).toEqual({ key: "settings.clockTrust.ntp" });
    expect(chip.action).toBeNull();
  });
});

describe("the storage chip", () => {
  it("is hidden while the browser keeps the journal", () => {
    expect(storageChip(storageFine).visible).toBe(false);
  });

  it("warns when persistence was refused, with the settings as the action", () => {
    const chip = storageChip({ persisted: false });
    expect(chip.visible).toBe(true);
    expect(chip.tint).toBe("warn");
    expect(chip.label).toEqual({ key: "chip.storage.notPersisted" });
    expect(chip.sentences).toEqual([{ key: "settings.storage.notPersisted" }]);
    expect(chip.action?.kind).toBe("openSettings");
  });

  it("is grey and short before the browser has answered", () => {
    const chip = storageChip({ persisted: null });
    expect(chip.visible).toBe(true);
    expect(chip.tint).toBe("neutral");
    expect(chip.label).toEqual({ key: "settings.storage" });
  });
});

describe("the update chip", () => {
  it("is hidden until a build waits, then warn with Reload", () => {
    expect(updateChip({ available: false }).visible).toBe(false);
    const chip = updateChip({ available: true });
    expect(chip.visible).toBe(true);
    expect(chip.tint).toBe("warn");
    expect(chip.action).toEqual({ kind: "reload", label: { key: "update.reload" } });
  });
});

describe("the backup chip (P5-12)", () => {
  it("is hidden while there is nothing to say and off a box; warns for an absent stick and an old copy, danger for an old box that is back", () => {
    expect(backupChipModel(boxFine).visible).toBe(false);
    expect(backupChipModel({ ...boxFine, backup: null }).visible).toBe(false);
    const absent = backupChipModel({ ...boxFine, backup: "stickAbsent" });
    expect(absent).toMatchObject({ visible: true, tint: "warn" });
    expect(absent.label).toEqual({ key: "chip.backup.stickAbsent" });
    expect(absent.sentences).toEqual([{ key: "popover.backup.stickAbsent" }]);
    expect(absent.action?.kind).toBe("openBoxStatus");
    // P5-19: a stick in a blue port.
    const refused = backupChipModel({ ...boxFine, backup: "stickRefused" });
    expect(refused).toMatchObject({ visible: true, tint: "warn" });
    expect(refused.label).toEqual({ key: "chip.backup.stickRefused" });
    expect(refused.sentences).toEqual([{ key: "popover.backup.stickRefused" }]);
    expect(backupChipModel({ ...boxFine, backup: "stale" })).toMatchObject({
      visible: true,
      tint: "warn",
      label: { key: "chip.backup.stale" },
    });
    expect(backupChipModel({ ...boxFine, backup: "oldBox" })).toMatchObject({
      visible: true,
      tint: "danger",
    });
    expect(backupChipModel({ ...boxFine, onBox: false, backup: "stale" }).visible).toBe(false);
  });
});

describe("the cluster", () => {
  it("lists the eight chips in the bar's order; the calm state on a box shows sync, radio, uplink and clock only", () => {
    const chips = statusChips(allFine);
    expect(chips.map((chip) => chip.id)).toEqual([
      "sync",
      "radio",
      "uplink",
      "cert",
      "backup",
      "clock",
      "storage",
      "update",
    ]);
    expect(chips.filter((chip) => chip.visible).map((chip) => chip.id)).toEqual([
      "sync",
      "radio",
      "uplink",
      "clock",
    ]);
    expect(chips.filter((chip) => chip.visible).every((chip) => chip.tint === "neutral")).toBe(
      true,
    );
  });
});
