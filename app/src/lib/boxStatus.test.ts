// The box status as the staff read it (P4-10): the agent's full golden status.json
// (box/agent/golden, written by the agent's tests and validated against the contract by the
// hub's) fills every block; a status with the blocks missing — a box without UPS or GNSS —
// reads "not fitted" and never throws; the two chips, the certificate's state after the wizard,
// the power samples and the sparkline's path.

import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { beforeAll, describe, expect, it } from "vitest";
import { setLanguage } from "../i18n/index.svelte.ts";
import type { BoxStatus, CertBlock } from "../sync/boxTypes.ts";
import {
  BLOCK_IDS,
  GNSS_FIX_REASONS,
  backupWarning,
  blockText,
  certChip,
  certState,
  formatUptime,
  powerHistory,
  sparklinePath,
  statusBlocks,
  takeoverSentenceKey,
  uplinkChip,
} from "./boxStatus.ts";

const srcDir = fileURLToPath(new URL(".", import.meta.url));
const golden = JSON.parse(
  readFileSync(
    join(srcDir, "..", "..", "..", "box", "agent", "golden", "status-full.json"),
    "utf8",
  ),
) as BoxStatus;

// The hub's little before the agent wrote anything (BoxStatusReader): mode, at, presence, peers.
const bare: BoxStatus = {
  mode: "operational",
  at: "2026-12-05T10:00:00Z",
  presence: { open: false, until: null },
  peers: [],
};

beforeAll(() => {
  setLanguage("en");
});

function rows(status: BoxStatus, id: string): Record<string, string> {
  const block = statusBlocks(status).find((item) => item.id === id);
  return Object.fromEntries((block?.rows ?? []).map((row) => [row.key, row.value]));
}

describe("the backup block and its warning (P5-12)", () => {
  const at = Date.parse("2026-12-09T12:00:00Z");
  const backup = golden.backup!;

  it("the golden's backup block reads the stick, the copies and the last run", () => {
    const backupRows = rows(golden, "backup");
    expect(backupRows["backupStick"]).toBe("In the port, used for backups");
    expect(backupRows["backupCopies"]).toBe(String(backup.copies));
    expect(Object.keys(backupRows)).not.toContain("takeoverAt");
    const taken = rows(
      {
        ...golden,
        takeover: {
          at: "2026-12-09T10:00:00Z",
          backupAt: "2026-12-08T18:15:00Z",
          previousHubId: "01JEXAMP1E0000000000000000",
          announced: false,
          oldBoxSeenAt: null,
        },
      },
      "backup",
    );
    expect(taken["takeoverPrevious"]).toBe("01JEXAMP1E0000000000000000");
    expect(taken["takeoverAnnounced"]).toBe("no");
    expect(Object.keys(taken)).not.toContain("takeoverOldBoxBssid");
  });

  it("a stick in a blue port is said in the stick's row and warned about, known stick or not (P5-19)", () => {
    const refused = {
      present: true,
      known: false,
      label: null,
      freeBytes: null,
      refused: "superspeed" as const,
    };
    const status = { ...golden, backup: { ...backup, stick: refused } };
    expect(rows(status, "backup")["backupStick"]).toBe("In a blue port, not used");
    expect(backupWarning(status, at)).toBe("stickRefused");
    expect(
      backupWarning({ ...golden, backup: { ...backup, stick: { ...refused, known: true } } }, at),
    ).toBe("stickRefused");
    expect(
      backupWarning({ ...golden, backup: { ...backup, stick: { ...refused, refused: null } } }, at),
    ).toBeNull();
  });

  it("the old box's access point is a row when the agent's scan saw it (P5-19)", () => {
    const seen = rows(
      {
        ...golden,
        takeover: {
          at: "2026-12-09T10:00:00Z",
          backupAt: "2026-12-08T18:15:00Z",
          previousHubId: "01JEXAMP1E0000000000000000",
          announced: true,
          oldBoxSeenAt: "2026-12-09T11:30:00Z",
          oldBoxBssid: "00:c0:ca:98:76:54",
        },
      },
      "backup",
    );
    expect(seen["takeoverOldBoxBssid"]).toBe("00:c0:ca:98:76:54");
    expect(Object.keys(seen)).not.toContain("takeoverOldBoxWatched");
  });

  it("says whether the wifi is watched for the old box, once the agent has said (P5-24)", () => {
    const takeover = {
      at: "2026-12-09T10:00:00Z",
      backupAt: "2026-12-08T18:15:00Z",
      previousHubId: "01JEXAMP1E0000000000000000",
      announced: true,
      oldBoxSeenAt: null,
    };
    const watched = rows({ ...golden, takeover: { ...takeover, oldBoxWatched: true } }, "backup");
    expect(watched["takeoverOldBoxWatched"]).toBe("yes");
    // A copy whose manifest named no access point: not watched for, and the row says so.
    const blind = rows({ ...golden, takeover: { ...takeover, oldBoxWatched: false } }, "backup");
    expect(blind["takeoverOldBoxWatched"]).toBe("no");
  });

  it("warns for a known stick that is absent, a newest good copy older than 8 days, and an old box that is back", () => {
    const known = { present: true, known: true, label: "BACKUP", freeBytes: 1_000_000 };
    const fine = { ...backup, stick: known, newestGoodAt: "2026-12-05T12:00:00Z" };
    expect(backupWarning(null, at)).toBeNull();
    expect(backupWarning(bare, at)).toBeNull();
    expect(backupWarning({ ...bare, backup: fine }, at)).toBeNull();
    expect(
      backupWarning({ ...bare, backup: { ...fine, stick: { ...known, present: false } } }, at),
    ).toBe("stickAbsent");
    // Never given a stick: the card says so, the bar does not.
    expect(
      backupWarning(
        { ...bare, backup: { ...fine, stick: { ...known, known: false }, newestGoodAt: null } },
        at,
      ),
    ).toBeNull();
    expect(
      backupWarning({ ...bare, backup: { ...fine, newestGoodAt: "2026-12-01T12:00:01Z" } }, at),
    ).toBeNull();
    expect(
      backupWarning({ ...bare, backup: { ...fine, newestGoodAt: "2026-12-01T11:59:59Z" } }, at),
    ).toBe("stale");
    // Adopted a moment ago, nothing tried yet: quiet. Tried and failed with no copy: stale.
    expect(
      backupWarning({ ...bare, backup: { ...fine, newestGoodAt: null, last: null } }, at),
    ).toBeNull();
    expect(
      backupWarning(
        {
          ...bare,
          backup: {
            ...fine,
            newestGoodAt: null,
            last: {
              at: "2026-12-09T11:00:00Z",
              result: "stick_full",
              reason: "weekly",
              copy: null,
              sizeBytes: null,
              message: null,
            },
          },
        },
        at,
      ),
    ).toBe("stale");
    expect(
      backupWarning(
        {
          ...bare,
          backup: fine,
          takeover: {
            at: "2026-12-09T10:00:00Z",
            backupAt: "2026-12-08T18:15:00Z",
            previousHubId: "01JEXAMP1E0000000000000000",
            announced: true,
            oldBoxSeenAt: "2026-12-09T11:30:00Z",
          },
        },
        at,
      ),
    ).toBe("oldBox");
  });
});

describe("what the box reports since P5-05 (P5-20)", () => {
  it("the uplink's reconcile count with its last reason and time, a dash while it is 0", () => {
    const network = rows(golden, "network");
    expect(network["uplinkReconcileCount"]).toBe("1");
    expect(network["uplinkReconcileReason"]).toMatch(
      / · box-uplink-wifi: was not active, brought up$/,
    );
    const quiet = rows(
      {
        ...golden,
        uplink: {
          ...golden.uplink!,
          reconcileCount: 0,
          reconciledAt: null,
          reconcileReason: null,
        },
      },
      "network",
    );
    expect(quiet["uplinkReconcileCount"]).toBe("0");
    expect(quiet["uplinkReconcileReason"]).toBe("—");
    // An agent older than P5-05 writes neither: no row.
    const older = { ...golden.uplink! };
    delete older.reconcileCount;
    expect(Object.keys(rows({ ...golden, uplink: older }, "network"))).not.toContain(
      "uplinkReconcileCount",
    );
  });

  it("the staff wifi on the Pi's built-in wifi is one warning row with its limit, in both languages (P5-32)", () => {
    // The golden is an adapter in the AP port: no row.
    expect(golden.ap?.radio).toBe("adapter");
    expect(golden.ap?.maxClients).toBe(32);
    expect(Object.keys(rows(golden, "network"))).not.toContain("apRadio");
    const builtIn: BoxStatus = {
      ...golden,
      ap: { ...golden.ap!, radio: "built-in", maxClients: 8 },
    };
    const block = statusBlocks(builtIn).find((item) => item.id === "network")!;
    const row = block.rows.find((item) => item.key === "apRadio");
    expect(row).toEqual({
      key: "apRadio",
      value: "The Pi's built-in wifi: at most 8 devices, until an adapter is in the AP port.",
      warn: true,
    });
    expect(block.rows.filter((item) => item.key === "apRadio")).toHaveLength(1);
    expect(blockText(block)).toContain("at most 8 devices, until an adapter is in the AP port");
    setLanguage("da");
    try {
      expect(rows(builtIn, "network")["apRadio"]).toBe(
        "Pi'ens indbyggede wifi: højst 8 enheder, indtil der sidder en adapter i AP-porten.",
      );
    } finally {
      setLanguage("en");
    }
    // An agent older than P5-32 names no radio: no row.
    const older = { ...golden.ap! };
    delete older.radio;
    delete older.maxClients;
    expect(Object.keys(rows({ ...golden, ap: older }, "network"))).not.toContain("apRadio");
  });

  it("swap is a warning row above 0 and nothing at 0 or absent", () => {
    expect(Object.keys(rows(golden, "system"))).not.toContain("swap");
    const status = { ...golden, system: { ...golden.system!, swapBytes: 536_870_912 } };
    const block = statusBlocks(status).find((item) => item.id === "system")!;
    const swap = block.rows.find((row) => row.key === "swap");
    expect(swap?.warn).toBe(true);
    expect(swap?.value).toMatch(/switched on — the box runs without swap/);
    expect(block.rows.filter((row) => row.warn === true)).toHaveLength(1);
  });

  it("the display block: model, screen, last drawn, QR, and the error as a warning while it is set", () => {
    const display = rows(golden, "display");
    expect(display["displayModel"]).toBe("Waveshare 5 inch e-paper (960 × 552)");
    expect(display["displayScreen"]).toBe("the box in use");
    expect(display["displayDrawnAt"]).not.toBe("—");
    expect(display["displayQr"]).toBe("shown on a press of the button");
    expect(Object.keys(display)).not.toContain("displayError");
    const failing = statusBlocks({
      ...golden,
      display: { ...golden.display!, screen: null, qr: "too-long", error: "panel did not answer" },
    }).find((item) => item.id === "display")!;
    expect(failing.rows.find((row) => row.key === "displayScreen")?.value).toBe("—");
    expect(failing.rows.find((row) => row.key === "displayError")).toEqual({
      key: "displayError",
      value: "panel did not answer",
      warn: true,
    });
    const none = { ...golden };
    delete none.display;
    expect(statusBlocks(none).find((item) => item.id === "display")?.fitted).toBe(false);
  });

  it("the GNSS receiver reads as a sentence for each of its five words, and no reading without a radio", () => {
    const sentences = GNSS_FIX_REASONS.map(
      (reason) =>
        rows({ ...golden, time: { ...golden.time!, gnssFixReason: reason } }, "time")[
          "timeGnssFixReason"
        ],
    );
    expect(new Set(sentences).size).toBe(5);
    expect(sentences[2]).toContain("gps on");
    expect(sentences[2]).toContain("docs/box-hardware.md");
    expect(rows(golden, "time")["timeGnssFixReason"]).toBe("No reading: no radio connected");
  });

  it("the LED's word is not a row", () => {
    for (const block of statusBlocks(golden)) {
      expect(block.rows.map((row) => row.key)).not.toContain("led");
      expect(block.rows.map((row) => row.value)).not.toContain(golden.led);
    }
  });
});

describe("the status blocks", () => {
  it("the agent's full golden fills every block with its unit and its time", () => {
    const blocks = statusBlocks({ ...golden, peers: [] });
    expect(blocks.map((block) => block.id)).toEqual(BLOCK_IDS);
    expect(blocks.every((block) => block.fitted)).toBe(true);
    expect(blocks.every((block) => block.at !== null)).toBe(true);
    const network = rows(golden, "network");
    expect(network["apSsid"]).toBe("BCentral-GVF");
    expect(network["apChannel"]).toBe("36 · 5 GHz");
    expect(network["apClients"]).toBe("2");
    expect(network["uplinkKind"]).toBe("wifi");
    expect(network["uplinkUp"]).toBe("yes");
    expect(network["uplinkSsid"]).toBe("Hjemmenet");
    expect(network["uplinkSignal"]).toBe("-58 dBm");
    expect(network["uplinkDns"]).toBe("10.0.0.1");
    expect(network["uplinkPublicIp"]).toBe("—");
    const tables = blocks[0]?.tables ?? [];
    expect(tables.map((table) => table.key)).toEqual(["interfaces", "clients"]);
    expect(tables[0]?.rows).toHaveLength(4);
    expect(tables[0]?.rows[1]).toEqual([
      "wlan-ap",
      "staff wifi",
      "rtw88_8821au",
      "00:c0:ca:11:22:33",
      "192.168.4.1",
      "up",
    ]);
    expect(tables[1]?.rows[0]?.slice(0, 4)).toEqual([
      "thomas-laptop",
      "192.168.4.23",
      "aa:bb:cc:dd:ee:01",
      "-48 dBm",
    ]);
    expect(tables[1]?.rows[1]?.[0]).toBe("—");
    const power = rows(golden, "power");
    expect(power["powerSource"]).toBe("mains");
    expect(power["powerPercent"]).toBe("92 %");
    expect(power["powerVoltage"]).toBe("4.03 V");
    expect(power["powerMinutesLeft"]).toBe("—");
    expect(power["powerOffPercent"]).toBe("10 %");
    const time = rows(golden, "time");
    expect(time["timeSource"]).toBe("NTP");
    expect(time["timeStratum"]).toBe("3");
    expect(time["timeOffset"]).toBe("-0.012 ms");
    expect(time["timeGnssFix"]).toBe("not fitted");
    // P4-15: the companion's reading and what chrony made of it.
    expect(time["timeCompanionOffset"]).toBe("0.400 s");
    expect(time["timeGnssFedAt"]).not.toBe("—");
    // One sign for both (P5-24): the companion is ahead of the box, positive twice.
    expect(time["timeGnssOffset"]).toBe("400.312 ms");
    const storage = rows(golden, "storage");
    expect(storage["diskUsed"]).toMatch(/GB$/);
    expect(storage["diskTemp"]).toBe("37.9 °C");
    expect(storage["diskSmart"]).toBe("healthy");
    expect(storage["diskBackupBytes"]).toMatch(/MB$/);
    const system = rows(golden, "system");
    expect(system["imageVersion"]).toBe("0.5.0");
    expect(system["uptime"]).toBe("1 d 0 h");
    expect(system["socTemp"]).toBe("48.1 °C");
    expect(system["throttled"]).toBe("none");
    expect(system["load"]).toBe("0.42 · 0.31 · 0.25");
    expect(system["memory"]).toMatch(/free of/);
    expect(system["watchdog"]).toBe("yes");
    const radio = rows(golden, "radio");
    expect(radio["radioPresent"]).toBe("yes");
    expect(radio["radioState"]).toBe("—");
    const cert = rows(golden, "certificate");
    expect(cert["certName"]).toBe("gvf.box.bcentral.dk");
    expect(cert["certDaysLeft"]).toBe("89 days left");
    expect(cert["certRenewalResult"]).toBe("ok");
    expect(cert["certProvider"]).toBe("deSEC");
    expect(cert["certPendingRecord"]).toBe("—");
  });

  it("the manual provider's TXT record to publish is a row of the certificate block (P4-11)", () => {
    const waiting: BoxStatus = {
      ...golden,
      cert: {
        ...(golden.cert as CertBlock),
        daysLeft: null,
        provider: "manual",
        pendingChallenge: {
          name: "_acme-challenge.gvf.box.bcentral.dk",
          type: "TXT",
          value: "MsijOYZxqyjGnFGwhjrhfg-Xgbl5r68WPda0J9EgqqI",
          since: "2026-12-06T10:00:00Z",
        },
      },
    };
    const cert = rows(waiting, "certificate");
    expect(cert["certProvider"]).toBe("manual");
    expect(cert["certDaysLeft"]).toBe("—");
    expect(cert["certPendingRecord"]).toBe(
      "_acme-challenge.gvf.box.bcentral.dk TXT MsijOYZxqyjGnFGwhjrhfg-Xgbl5r68WPda0J9EgqqI",
    );
    // No provider reported yet (before the first apply): a dash, never a missing key.
    const fresh = rows(
      { ...golden, cert: { name: "gvf.box.bcentral.dk", daysLeft: null } },
      "certificate",
    );
    expect(fresh["certProvider"]).toBe("—");
    expect(fresh["certPendingRecord"]).toBe("—");
  });

  it("a box without UPS, GNSS, NVMe reports or a certificate says not fitted, never an error", () => {
    const blocks = statusBlocks(bare);
    expect(blocks.filter((block) => block.fitted).map((block) => block.id)).toEqual(["peers"]);
    for (const block of blocks.filter((item) => !item.fitted)) {
      expect(block.rows).toEqual([]);
      expect(block.tables).toEqual([]);
      expect(block.at).toBeNull();
      expect(blockText(block)).toContain("not fitted");
    }
    expect(statusBlocks(null).every((block) => !block.fitted)).toBe(true);
    // One block missing among many: the others stand.
    const noPower: BoxStatus = { ...golden };
    delete noPower.power;
    const withoutPower = statusBlocks(noPower);
    expect(withoutPower.find((block) => block.id === "power")?.fitted).toBe(false);
    expect(withoutPower.find((block) => block.id === "time")?.fitted).toBe(true);
    // The throttling flags read as words when set.
    const throttled: BoxStatus = {
      ...golden,
      system: {
        ...golden.system!,
        throttled: { raw: "0x50005", underVoltageNow: true, throttledOccurred: true },
      },
    };
    expect(rows(throttled, "system")["throttled"]).toBe("under-voltage now, throttling occurred");
  });

  it("copy as text carries the title, the time, every row and the tables", () => {
    const block = statusBlocks(golden)[0]!;
    const text = blockText(block);
    expect(text.split("\n")[0]).toBe("Network");
    expect(text).toContain("Staff wifi: BCentral-GVF");
    expect(text).toContain("Interfaces");
    expect(text).toContain("wlan-up | uplink | mt76x0u | 00:c0:ca:44:55:66 | 10.0.0.17 | up");
    expect(text).toContain("Wifi clients");
    expect(text).toMatch(/^measured \d/m);
  });

  it("uptime reads in days and hours, hours and minutes, minutes or seconds", () => {
    expect(formatUptime(86_400 + 7_200)).toBe("1 d 2 h");
    expect(formatUptime(7_500)).toBe("2 h 5 min");
    expect(formatUptime(300)).toBe("5 min");
    expect(formatUptime(45)).toBe("45 s");
    expect(formatUptime(null)).toBe("—");
  });
});

describe("the uplink and certificate chips", () => {
  it("the uplink chip is ok while up, warn while a configured uplink is down, off with none, and null without the block", () => {
    expect(uplinkChip(golden.uplink)).toEqual({
      state: "ok",
      tint: "neutral",
      detail: "wifi Hjemmenet",
    });
    expect(uplinkChip({ kind: "wifi", up: false, ssid: "Hjemmenet" })).toEqual({
      state: "warn",
      tint: "warn",
      detail: "wifi Hjemmenet",
    });
    expect(uplinkChip({ kind: "lte", up: true, apn: "internet" })?.detail).toBe("LTE internet");
    expect(uplinkChip({ kind: "ethernet", up: true })?.detail).toBe("Ethernet");
    expect(uplinkChip({ kind: "none", up: false })).toEqual({
      state: "off",
      tint: "neutral",
      detail: null,
    });
    expect(uplinkChip(undefined)).toBeNull();
  });

  it("the certificate chip: fine with months left, warn under 14 days, danger at zero or absent", () => {
    expect(certChip(golden.cert)).toEqual({ state: "fine", daysLeft: 89 });
    expect(certChip({ name: "x", daysLeft: 14 })).toEqual({ state: "fine", daysLeft: 14 });
    expect(certChip({ name: "x", daysLeft: 13 })).toEqual({ state: "warn", daysLeft: 13 });
    expect(certChip({ name: "x", daysLeft: 0 })).toEqual({ state: "danger", daysLeft: 0 });
    expect(certChip({ name: "x", daysLeft: null })).toEqual({ state: "danger", daysLeft: null });
    expect(certChip(undefined)).toEqual({ state: "danger", daysLeft: null });
  });

  it("the certificate's state after the wizard: issued, waiting for the uplink, waiting, manual", () => {
    expect(certState(golden, false)).toBe("issued");
    expect(certState(bare, false)).toBe("waitingUplink");
    expect(certState({ ...bare, uplink: { kind: "wifi", up: false } }, false)).toBe(
      "waitingUplink",
    );
    expect(certState({ ...bare, uplink: { kind: "wifi", up: true } }, false)).toBe("waiting");
    expect(certState(bare, true)).toBe("manual");
    expect(certState(golden, true)).toBe("issued");
    expect(certState(null, false)).toBe("waitingUplink");
  });
});

describe("the power sparkline", () => {
  const now = Date.parse("2026-12-05T12:00:00Z");

  it("collects one sample per status and keeps the last 24 hours; the agent's own history wins", () => {
    let samples = powerHistory(
      [],
      { ...bare, power: { source: "mains", percent: 90, at: "2026-12-05T11:00:00Z" } },
      now,
    );
    expect(samples).toEqual([{ at: "2026-12-05T11:00:00Z", percent: 90 }]);
    // The same reading again (the agent rewrites every 10 s, the hub re-reads) is not a second sample.
    samples = powerHistory(
      samples,
      { ...bare, power: { source: "mains", percent: 90, at: "2026-12-05T11:00:00Z" } },
      now,
    );
    expect(samples).toHaveLength(1);
    samples = powerHistory(
      samples,
      { ...bare, power: { source: "battery", percent: 88, at: "2026-12-05T11:30:00Z" } },
      now,
    );
    expect(samples).toHaveLength(2);
    // A sample older than 24 hours falls off.
    const old = [{ at: "2026-12-04T11:00:00Z", percent: 50 }, ...samples];
    expect(powerHistory(old, bare, now)).toEqual(old);
    expect(
      powerHistory(
        old,
        { ...bare, power: { source: "mains", percent: 87, at: "2026-12-05T11:40:00Z" } },
        now,
      ),
    ).toHaveLength(3);
    // The agent's history replaces what the browser collected.
    const history = [
      { at: "2026-12-05T10:00:00Z", percent: 95 },
      { at: "2026-12-05T11:00:00Z", percent: 90 },
    ];
    expect(
      powerHistory(samples, { ...bare, power: { source: "mains", percent: 90, history } }, now),
    ).toEqual(history);
    // No power block: what was there stays.
    expect(powerHistory(samples, bare, now)).toBe(samples);
  });

  it("the path runs left to right over 24 hours with 100 % at the top; fewer than two samples draw nothing", () => {
    expect(sparklinePath([], now, 240, 48)).toBe("");
    expect(sparklinePath([{ at: "2026-12-05T11:00:00Z", percent: 90 }], now, 240, 48)).toBe("");
    const path = sparklinePath(
      [
        { at: "2026-12-04T12:00:00Z", percent: 100 },
        { at: "2026-12-05T00:00:00Z", percent: 50 },
        { at: "2026-12-05T12:00:00Z", percent: 0 },
      ],
      now,
      240,
      48,
    );
    expect(path).toBe("M 0.0 0.0 L 120.0 24.0 L 240.0 48.0");
    // A sample older than the window sits on the left edge; a percentage is clamped.
    expect(
      sparklinePath(
        [
          { at: "2026-12-03T12:00:00Z", percent: 120 },
          { at: "2026-12-05T12:00:00Z", percent: -5 },
        ],
        now,
        240,
        48,
      ),
    ).toBe("M 0.0 0.0 L 240.0 48.0");
  });
});

describe("the takeover sentence (P5-28)", () => {
  it("names the box taken over from only when its name is not this box's own", () => {
    // Another box's copy: named.
    expect(takeoverSentenceKey("nord", "syd")).toBe("box.takeover.tookOverNamed");
    // The same name (the box kept the old one's name, or took over from its own copy): not.
    expect(takeoverSentenceKey("nord", "nord")).toBe("box.takeover.tookOver");
    expect(takeoverSentenceKey(" nord ", "nord")).toBe("box.takeover.tookOver");
    // No name in the manifest, or the agent has not said yet: not.
    expect(takeoverSentenceKey(null, "nord")).toBe("box.takeover.tookOver");
    expect(takeoverSentenceKey(undefined, "nord")).toBe("box.takeover.tookOver");
    expect(takeoverSentenceKey("", "nord")).toBe("box.takeover.tookOver");
    // This box's own name not read yet: the name in the manifest is not this box's.
    expect(takeoverSentenceKey("nord", "")).toBe("box.takeover.tookOverNamed");
  });
});
