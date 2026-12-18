// The box status as the staff read it (P4-10; contract BoxStatus, the agent's blocks of
// P4-09): one pure rule over the status object — ten blocks (network, power, time, storage,
// backup, system, display, radio, certificate, peers), each with its time of measurement and its rows as
// display strings with their unit; a block whose source the agent did not report reads "not
// fitted", never an error. Also the chips the bar gets on a box (uplink, certificate, backup), the
// certificate's state after the wizard, and the 24-hour power sparkline's path. Texts go
// through t() so the status page and its "copy as text" say the same words.

import { t, language } from "../i18n/index.svelte.ts";
import type {
  BackupOutcome,
  BoxStatus,
  CertBlock,
  Peer,
  PowerSample,
  UplinkBlock,
} from "../sync/boxTypes.ts";
import { formatBytes } from "./persistence.svelte.ts";
import type { ChipTint } from "./statusChips.ts";

export type BlockId =
  | "network"
  | "power"
  | "time"
  | "storage"
  | "backup"
  | "system"
  | "display"
  | "radio"
  | "certificate"
  | "peers";

export const BLOCK_IDS: readonly BlockId[] = [
  "network",
  "power",
  "time",
  "storage",
  "backup",
  "system",
  "display",
  "radio",
  "certificate",
  "peers",
];

export interface StatusRow {
  // The row's word (box.status.row.<key>) and its value with the unit, as shown.
  key: string;
  value: string;
  // A fact that is wrong on a box (P5-20: swap switched on, the panel's last failure): the
  // page shows the row as a warning.
  warn?: boolean;
}

// The GNSS receiver's state as the firmware reports it (P5-17, `time.gnssFixReason`).
export const GNSS_FIX_REASONS = [
  "fix",
  "searching",
  "receiver_off",
  "no_receiver",
  "not_reported",
] as const;

export interface StatusTable {
  key: string;
  columns: string[];
  rows: string[][];
}

export interface StatusBlock {
  id: BlockId;
  // The time the block was read, as the agent stamped it; null when the block is not there.
  at: string | null;
  // False when the agent reported nothing for it: "not fitted".
  fitted: boolean;
  rows: StatusRow[];
  tables: StatusTable[];
}

// The certificate warning (docs: warn under 14 days, danger expired or absent).
export const CERT_WARN_DAYS = 14;

export function formatAt(iso: string | null | undefined): string {
  if (iso === null || iso === undefined) {
    return "";
  }
  return new Date(iso).toLocaleTimeString(language(), { timeStyle: "medium" });
}

function formatDateTime(iso: string | null | undefined): string {
  if (iso === null || iso === undefined) {
    return t("box.status.none");
  }
  return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
}

function number(value: number | null | undefined, unit: string, digits = 0): string {
  if (value === null || value === undefined) {
    return t("box.status.none");
  }
  const text = new Intl.NumberFormat(language(), {
    maximumFractionDigits: digits,
    minimumFractionDigits: digits,
  }).format(value);
  return unit === "" ? text : `${text} ${unit}`;
}

function yesNo(value: boolean | null | undefined): string {
  if (value === null || value === undefined) {
    return t("box.status.none");
  }
  return t(value ? "box.status.yes" : "box.status.no");
}

function text(value: string | null | undefined): string {
  return value === null || value === undefined || value === "" ? t("box.status.none") : value;
}

// "3 d 2 h" / "2 h 5 min" / "45 s".
export function formatUptime(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined) {
    return t("box.status.none");
  }
  const days = Math.floor(seconds / 86_400);
  const hours = Math.floor((seconds % 86_400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  if (days > 0) {
    return t("box.uptime.days", { d: days, h: hours });
  }
  if (hours > 0) {
    return t("box.uptime.hours", { h: hours, m: minutes });
  }
  if (minutes > 0) {
    return t("elapsed.minutes", { n: minutes });
  }
  return t("elapsed.seconds", { n: seconds });
}

function block(
  id: BlockId,
  at: string | null | undefined,
  rows: StatusRow[],
  tables: StatusTable[] = [],
): StatusBlock {
  return { id, at: at ?? null, fitted: true, rows, tables };
}

function notFitted(id: BlockId): StatusBlock {
  return { id, at: null, fitted: false, rows: [], tables: [] };
}

function networkBlock(status: BoxStatus): StatusBlock {
  const interfaces = status.interfaces;
  const ap = status.ap;
  const uplink = status.uplink;
  if (interfaces === undefined && ap === undefined && uplink === undefined) {
    return notFitted("network");
  }
  const rows: StatusRow[] = [];
  const tables: StatusTable[] = [];
  if (interfaces !== undefined) {
    tables.push({
      key: "interfaces",
      columns: ["name", "role", "driver", "mac", "ipv4", "state"],
      rows: interfaces.map((item) => [
        item.name,
        t(`box.role.${item.role}`),
        text(item.driver),
        text(item.mac),
        text(item.ipv4),
        item.state,
      ]),
    });
  }
  if (ap !== undefined) {
    rows.push({ key: "apSsid", value: ap.ssid });
    rows.push({
      key: "apChannel",
      value:
        ap.channel === null || ap.channel === undefined
          ? t("box.status.none")
          : `${ap.channel}${ap.band ? ` · ${ap.band}` : ""}`,
    });
    rows.push({ key: "apClients", value: String(ap.clients.length) });
    // The Pi's built-in wifi in the adapter's place (P5-32): one line, with its client limit.
    if (ap.radio === "built-in" && ap.maxClients !== undefined) {
      rows.push({
        key: "apRadio",
        value: t("box.status.apBuiltIn", { n: ap.maxClients }),
        warn: true,
      });
    }
    tables.push({
      key: "clients",
      columns: ["hostname", "ip", "mac", "signal", "since"],
      rows: ap.clients.map((client) => [
        text(client.hostname),
        text(client.ip),
        client.mac,
        number(client.signal, "dBm"),
        formatDateTime(client.since),
      ]),
    });
  }
  if (uplink !== undefined) {
    rows.push({ key: "uplinkKind", value: t(`box.uplink.kind.${uplink.kind}`) });
    rows.push({ key: "uplinkUp", value: yesNo(uplink.up) });
    if (uplink.kind === "wifi") {
      rows.push({ key: "uplinkSsid", value: text(uplink.ssid) });
      rows.push({ key: "uplinkSignal", value: number(uplink.signal, "dBm") });
    }
    if (uplink.kind === "lte") {
      rows.push({ key: "uplinkApn", value: text(uplink.apn) });
      rows.push({ key: "uplinkSignal", value: number(uplink.signal, "dBm") });
    }
    rows.push({ key: "uplinkIp", value: text(uplink.ip) });
    rows.push({ key: "uplinkGateway", value: text(uplink.gateway) });
    rows.push({
      key: "uplinkDns",
      value: uplink.dns && uplink.dns.length > 0 ? uplink.dns.join(", ") : t("box.status.none"),
    });
    rows.push({ key: "uplinkPublicIp", value: text(uplink.publicIp) });
    rows.push({ key: "uplinkSince", value: formatDateTime(uplink.since) });
    // How often the agent's once-a-minute look had to put the uplink back (P5-05), and what it
    // did the last time, in the agent's words with its time.
    if (uplink.reconcileCount !== undefined) {
      rows.push({ key: "uplinkReconcileCount", value: String(uplink.reconcileCount) });
      rows.push({
        key: "uplinkReconcileReason",
        value:
          uplink.reconcileReason === null || uplink.reconcileReason === undefined
            ? t("box.status.none")
            : `${formatDateTime(uplink.reconciledAt)} · ${uplink.reconcileReason}`,
      });
    }
  }
  return block("network", uplink?.at ?? ap?.at ?? interfaces?.[0]?.at, rows, tables);
}

function powerBlock(status: BoxStatus): StatusBlock {
  const power = status.power;
  if (power === undefined) {
    return notFitted("power");
  }
  const rows: StatusRow[] = [
    { key: "powerSource", value: t(`box.power.source.${power.source}`) },
    { key: "powerPercent", value: number(power.percent, "%") },
    { key: "powerVoltage", value: number(power.voltage, "V", 2) },
    { key: "powerMinutesLeft", value: number(power.minutesLeft, "min") },
    { key: "powerOffPercent", value: number(power.powerOffPercent, "%") },
  ];
  if (power.inputCurrentA !== undefined && power.inputCurrentA !== null) {
    rows.push({ key: "powerInputCurrent", value: number(power.inputCurrentA, "A", 2) });
  }
  if (power.shutdown) {
    rows.push({
      key: "powerShutdown",
      value: `${formatDateTime(power.shutdown.at)} · ${power.shutdown.reason}`,
    });
  }
  return block("power", power.at, rows);
}

function timeBlock(status: BoxStatus): StatusBlock {
  const time = status.time;
  if (time === undefined) {
    return notFitted("time");
  }
  const rows: StatusRow[] = [
    { key: "timeSource", value: t(`box.time.source.${time.source}`) },
    { key: "timeStratum", value: number(time.stratum, "") },
    { key: "timeOffset", value: number(time.offsetMs, "ms", 3) },
    {
      key: "timeGnssFix",
      value:
        time.gnssFix === null || time.gnssFix === undefined
          ? t("box.status.notFitted")
          : yesNo(time.gnssFix),
    },
    {
      key: "timeCompanionOffset",
      value:
        time.companionOffsetSeconds === null || time.companionOffsetSeconds === undefined
          ? t("box.status.none")
          : number(time.companionOffsetSeconds, "s", 3),
    },
    {
      // The firmware's word on its receiver (P5-17), as a sentence; null: no reading.
      key: "timeGnssFixReason",
      value:
        time.gnssFixReason === null || time.gnssFixReason === undefined
          ? t("box.gnss.reason.none")
          : t(`box.gnss.reason.${time.gnssFixReason}`),
    },
    { key: "timeGnssFedAt", value: formatDateTime(time.gnssFedAt) },
    { key: "timeGnssOffset", value: number(time.gnssOffsetMs, "ms", 3) },
  ];
  return block("time", time.at, rows);
}

function storageBlock(status: BoxStatus): StatusBlock {
  const disk = status.disk;
  if (disk === undefined) {
    return notFitted("storage");
  }
  const locale = language();
  const rows: StatusRow[] = [
    { key: "diskUsed", value: formatBytes(disk.dataUsedBytes, locale) },
    { key: "diskFree", value: formatBytes(disk.dataFreeBytes, locale) },
    { key: "diskTemp", value: number(disk.nvmeTempC, "°C", 1) },
    {
      key: "diskSmart",
      value:
        disk.smartHealthy === null || disk.smartHealthy === undefined
          ? t("box.status.none")
          : t(disk.smartHealthy ? "box.status.healthy" : "box.status.unhealthy"),
    },
    { key: "diskBackupAt", value: formatDateTime(disk.lastBackupAt) },
    {
      key: "diskBackupBytes",
      value:
        disk.lastBackupBytes === null || disk.lastBackupBytes === undefined
          ? t("box.status.none")
          : formatBytes(disk.lastBackupBytes, locale),
    },
  ];
  return block("storage", disk.at, rows);
}

function systemBlock(status: BoxStatus): StatusBlock {
  const system = status.system;
  if (system === undefined) {
    return notFitted("system");
  }
  const locale = language();
  const throttled = system.throttled ?? null;
  const flags: string[] = [];
  if (throttled !== null) {
    for (const flag of [
      "underVoltageNow",
      "frequencyCappedNow",
      "throttledNow",
      "underVoltageOccurred",
      "throttledOccurred",
    ] as const) {
      if (throttled[flag]) {
        flags.push(t(`box.throttled.${flag}`));
      }
    }
  }
  const rows: StatusRow[] = [
    { key: "imageVersion", value: system.imageVersion },
    { key: "hubVersion", value: system.hubVersion },
    { key: "hostname", value: text(system.hostname) },
    { key: "uptime", value: formatUptime(system.uptimeSeconds) },
    { key: "socTemp", value: number(system.socTempC, "°C", 1) },
    {
      key: "throttled",
      value:
        throttled === null
          ? t("box.status.none")
          : flags.length === 0
            ? t("box.throttled.none")
            : flags.join(", "),
    },
    {
      key: "load",
      value:
        system.load && system.load.length > 0
          ? system.load.map((value) => number(value, "", 2)).join(" · ")
          : t("box.status.none"),
    },
    {
      key: "memory",
      value:
        system.memFreeBytes === undefined || system.memTotalBytes === undefined
          ? t("box.status.none")
          : t("box.status.memoryOf", {
              free: formatBytes(system.memFreeBytes, locale),
              total: formatBytes(system.memTotalBytes, locale),
            }),
    },
    { key: "watchdog", value: yesNo(system.watchdog) },
    { key: "overlayRoot", value: yesNo(system.overlayRoot) },
  ];
  // The box runs without swap (P5-05): a size above 0 is an image that came out wrong, said
  // as a warning; 0 or absent says nothing.
  if (system.swapBytes !== undefined && system.swapBytes > 0) {
    rows.push({
      key: "swap",
      value: t("box.status.swapOn", { size: formatBytes(system.swapBytes, locale) }),
      warn: true,
    });
  }
  return block("system", system.at, rows);
}

// The e-paper panel (P5-13): the model, what is on the glass, when it was drawn, what a press
// of the button shows of the wifi, and the panel's last failure as a warning while it is set.
function displayBlock(status: BoxStatus): StatusBlock {
  const display = status.display;
  if (display === undefined) {
    return notFitted("display");
  }
  const rows: StatusRow[] = [
    { key: "displayModel", value: t(`box.display.model.${display.model}`) },
    {
      key: "displayScreen",
      value:
        display.screen === null ? t("box.status.none") : t(`box.display.screen.${display.screen}`),
    },
    { key: "displayDrawnAt", value: formatDateTime(display.lastDrawnAt) },
    { key: "displayQr", value: t(`box.display.qr.${display.qr}`) },
  ];
  if (display.error !== null && display.error !== undefined && display.error !== "") {
    rows.push({ key: "displayError", value: display.error, warn: true });
  }
  return block("display", display.at, rows);
}

// Backups to the USB stick (P5-12): the stick, the last run, the newest good copy, and — on a
// box that took over from a copy — what it took over and whether the old box has been seen.
function backupBlock(status: BoxStatus): StatusBlock {
  const backup = status.backup;
  if (backup === undefined) {
    return notFitted("backup");
  }
  const locale = language();
  const last = backup.last;
  const rows: StatusRow[] = [
    {
      key: "backupStick",
      value: t(
        backup.stick.refused === "superspeed"
          ? "box.backups.stick.refused"
          : backup.stick.present
            ? backup.stick.known
              ? "box.backups.stick.adopted"
              : "box.backups.stick.notAdopted"
            : backup.stick.known
              ? "box.backups.stick.absent"
              : "box.backups.stick.none",
      ),
    },
    { key: "backupLabel", value: text(backup.stick.label) },
    {
      key: "backupFree",
      value:
        backup.stick.freeBytes === null
          ? t("box.status.none")
          : formatBytes(backup.stick.freeBytes, locale),
    },
    { key: "backupCopies", value: String(backup.copies) },
    { key: "backupNewestGood", value: formatDateTime(backup.newestGoodAt) },
    { key: "backupLastAt", value: formatDateTime(last?.at ?? null) },
    {
      key: "backupLastResult",
      value: last === null ? t("box.status.none") : backupResultText(last),
    },
    {
      key: "backupLastSize",
      value:
        last === null || last.sizeBytes === null
          ? t("box.status.none")
          : formatBytes(last.sizeBytes, locale),
    },
    { key: "backupNextCheck", value: formatDateTime(backup.nextCheckAt) },
  ];
  const takeover = status.takeover;
  if (takeover !== undefined) {
    rows.push(
      { key: "takeoverAt", value: formatDateTime(takeover.at) },
      { key: "takeoverBackupAt", value: formatDateTime(takeover.backupAt) },
      { key: "takeoverPrevious", value: takeover.previousHubId },
      { key: "takeoverAnnounced", value: yesNo(takeover.announced) },
      { key: "takeoverOldBoxSeen", value: formatDateTime(takeover.oldBoxSeenAt) },
    );
    if (takeover.oldBoxBssid !== null && takeover.oldBoxBssid !== undefined) {
      // The agent saw the old box's access point on the wifi (P5-19): its address.
      rows.push({ key: "takeoverOldBoxBssid", value: takeover.oldBoxBssid });
    }
    if (takeover.oldBoxWatched !== undefined) {
      // Whether the copy named the old box's access point (P5-24): "no" means the wifi is not
      // watched for the old box, and only an entry of it would tell.
      rows.push({ key: "takeoverOldBoxWatched", value: yesNo(takeover.oldBoxWatched) });
    }
  }
  return block("backup", backup.at ?? status.at, rows);
}

// How a run ended, with its reason when it made a copy: "Copy written (weekly)".
export function backupResultText(outcome: BackupOutcome): string {
  const result = t(`box.backups.result.${outcome.result}`);
  const parts = [
    outcome.reason === null
      ? result
      : t("box.backups.resultWithReason", {
          result,
          reason: t(`box.backups.reason.${outcome.reason}`),
        }),
  ];
  if (outcome.message !== null && outcome.message !== "") {
    parts.push(outcome.message);
  }
  return parts.join(" · ");
}

function radioBlock(status: BoxStatus): StatusBlock {
  const radio = status.radio;
  if (radio === undefined) {
    return notFitted("radio");
  }
  const rows: StatusRow[] = [
    { key: "radioPresent", value: yesNo(radio.devicePresent) },
    {
      key: "radioState",
      value: radio.state === undefined ? t("box.status.none") : t(`radio.status.${radio.state}`),
    },
    { key: "radioBoard", value: text(radio.board) },
    { key: "radioFirmware", value: text(radio.firmware) },
    { key: "radioPublicKey", value: text(radio.publicKey) },
    { key: "radioLastHeard", value: formatDateTime(radio.lastHeardAt) },
    {
      key: "radioContacts",
      value: radio.contacts
        ? t("radio.contacts.loaded", {
            known: radio.contacts.known,
            n: radio.contacts.registered,
            max: radio.contacts.max,
          })
        : t("box.status.none"),
    },
    { key: "radioQueue", value: text(radio.queuePhase) },
  ];
  return block("radio", radio.at, rows);
}

function certificateBlock(status: BoxStatus): StatusBlock {
  const cert = status.cert;
  if (cert === undefined) {
    return notFitted("certificate");
  }
  const pending = cert.pendingChallenge ?? null;
  const rows: StatusRow[] = [
    { key: "certName", value: cert.name },
    { key: "certIssuer", value: text(cert.issuer) },
    {
      key: "certDaysLeft",
      value:
        cert.daysLeft === null
          ? t("box.status.none")
          : t("box.cert.daysLeft", { n: cert.daysLeft }),
    },
    { key: "certNotAfter", value: formatDateTime(cert.notAfter) },
    {
      key: "certProvider",
      value: cert.provider ? t(`box.cert.provider.${cert.provider}`) : t("box.status.none"),
    },
    { key: "certRenewalAt", value: formatDateTime(cert.lastRenewalAt) },
    { key: "certRenewalResult", value: text(cert.lastRenewalResult) },
    {
      key: "certPendingRecord",
      value: pending === null ? t("box.status.none") : `${pending.name} TXT ${pending.value}`,
    },
  ];
  return block("certificate", cert.at, rows);
}

function peersBlock(status: BoxStatus): StatusBlock {
  const peers = status.peers;
  if (peers === undefined) {
    return notFitted("peers");
  }
  const tables: StatusTable[] = [
    {
      key: "peers",
      columns: ["peerName", "peerUrl", "peerLastSync", "peerOutcome"],
      rows: peers.map((peer) => [
        peer.name,
        peer.url,
        formatDateTime(peer.lastAttempt?.at ?? null),
        peerOutcomeText(peer),
      ]),
    },
  ];
  return block("peers", status.at, [{ key: "peerCount", value: String(peers.length) }], tables);
}

// The takeover sentence's key (P5-28): the box taken over from is named only when its name, from
// the copy's manifest (P5-25), is not this box's own — a box restored from its own copy, or one
// that kept the old box's name, would otherwise read "took over from box Nord" on box Nord.
export function takeoverSentenceKey(
  previousBoxName: string | null | undefined,
  ownBoxName: string | null | undefined,
): "box.takeover.tookOverNamed" | "box.takeover.tookOver" {
  const previous = previousBoxName?.trim() ?? "";
  const own = ownBoxName?.trim() ?? "";
  return previous !== "" && previous !== own
    ? "box.takeover.tookOverNamed"
    : "box.takeover.tookOver";
}

export function peerOutcomeText(peer: Peer): string {
  if (peer.syncing) {
    return t("box.peers.syncing");
  }
  if (peer.lastAttempt === null) {
    return t("box.peers.never");
  }
  if (peer.lastAttempt.ok) {
    return t("box.peers.ok", { pulled: peer.lastAttempt.pulled, pushed: peer.lastAttempt.pushed });
  }
  return t("box.peers.failed", { error: peer.lastAttempt.error ?? "" });
}

// The ten blocks, in the page's order, from the status; every block "not fitted" from null.
export function statusBlocks(status: BoxStatus | null): StatusBlock[] {
  if (status === null) {
    return BLOCK_IDS.map(notFitted);
  }
  return [
    networkBlock(status),
    powerBlock(status),
    timeBlock(status),
    storageBlock(status),
    backupBlock(status),
    systemBlock(status),
    displayBlock(status),
    radioBlock(status),
    certificateBlock(status),
    peersBlock(status),
  ];
}

// One block as text for a support message: the title, the time, every row and table.
export function blockText(block: StatusBlock): string {
  const lines: string[] = [t(`box.status.block.${block.id}`)];
  if (!block.fitted) {
    lines.push(t("box.status.notFitted"));
    return lines.join("\n");
  }
  if (block.at !== null) {
    lines.push(t("box.status.measuredAt", { time: formatAt(block.at) }));
  }
  for (const row of block.rows) {
    lines.push(`${t(`box.status.row.${row.key}`)}: ${row.value}`);
  }
  for (const table of block.tables) {
    lines.push(t(`box.status.table.${table.key}`));
    lines.push(table.columns.map((column) => t(`box.status.column.${column}`)).join(" | "));
    for (const row of table.rows) {
      lines.push(row.join(" | "));
    }
  }
  return lines.join("\n");
}

// --- the chips -------------------------------------------------------------------------------

export type UplinkChipState = "ok" | "warn" | "off";

export interface UplinkChip {
  state: UplinkChipState;
  tint: ChipTint;
  // The kind, and the SSID or APN after it.
  detail: string | null;
}

// The uplink chip's rule: ok (grey) while up, warn while configured and down, off (grey "no
// uplink") when none is configured; null when the status carries no uplink block.
export function uplinkChip(uplink: UplinkBlock | undefined): UplinkChip | null {
  if (uplink === undefined) {
    return null;
  }
  const name = uplink.kind === "wifi" ? uplink.ssid : uplink.kind === "lte" ? uplink.apn : null;
  const detail =
    uplink.kind === "none"
      ? null
      : `${t(`box.uplink.kind.${uplink.kind}`)}${name ? ` ${name}` : ""}`;
  if (uplink.kind === "none") {
    return { state: "off", tint: "neutral", detail };
  }
  return uplink.up
    ? { state: "ok", tint: "neutral", detail }
    : { state: "warn", tint: "warn", detail };
}

export type CertChipState = "fine" | "warn" | "danger";

// The certificate chip's rule, on an operational box: hidden while fine, warn under 14 days,
// danger when expired or absent. `cert` undefined is absent (the agent reports no certificate).
export function certChip(cert: CertBlock | undefined): {
  state: CertChipState;
  daysLeft: number | null;
} {
  if (cert === undefined || cert.daysLeft === null || cert.daysLeft <= 0) {
    return { state: "danger", daysLeft: cert?.daysLeft ?? null };
  }
  if (cert.daysLeft < CERT_WARN_DAYS) {
    return { state: "warn", daysLeft: cert.daysLeft };
  }
  return { state: "fine", daysLeft: cert.daysLeft };
}

// The backup chip's rule (P5-12), on an operational box; null while there is nothing to say.
//   oldBox       this box took over from a copy and the box it replaced has been seen since
//   stickRefused a stick is in a blue port: the box does not use it there (P5-19) — said for a
//                box with a stick of its own and for one that was never given one, because
//                the stick in the port is doing harm to the radios until it is moved
//   stickAbsent  the box has a stick for its backups and it is not in the port
//   stale        the newest good copy is older than 8 days (a weekly copy is overdue), or the
//                box has a stick, has tried, and holds no good copy at all
// A box that was never given a stick says nothing: the card under Settings → Box does.
export const BACKUP_STALE_DAYS = 8;

export type BackupWarning = "oldBox" | "stickRefused" | "stickAbsent" | "stale";

export function backupWarning(status: BoxStatus | null, nowMs: number): BackupWarning | null {
  if (status === null) {
    return null;
  }
  if (status.takeover !== undefined && status.takeover.oldBoxSeenAt !== null) {
    return "oldBox";
  }
  const backup = status.backup;
  if (backup !== undefined && backup.stick.refused === "superspeed") {
    return "stickRefused";
  }
  if (backup === undefined || !backup.stick.known) {
    return null;
  }
  if (!backup.stick.present) {
    return "stickAbsent";
  }
  if (backup.newestGoodAt === null) {
    return backup.last !== null && backup.last.result !== "ok" && !backup.running ? "stale" : null;
  }
  const age = nowMs - Date.parse(backup.newestGoodAt);
  return age > BACKUP_STALE_DAYS * 86_400_000 ? "stale" : null;
}

// --- after the wizard --------------------------------------------------------------------------

export type CertState = "issued" | "waitingUplink" | "waiting" | "manual";

// What the done screen says about the certificate: issued (the agent reports one with days
// left), waiting for the uplink (the configured uplink is not up), waiting (the uplink is up,
// lego has not delivered yet), or manual (the operator brings one, P4-11).
export function certState(status: BoxStatus | null, manual: boolean): CertState {
  if (status?.cert !== undefined && status.cert.daysLeft !== null && status.cert.daysLeft > 0) {
    return "issued";
  }
  if (manual) {
    return "manual";
  }
  if (status?.uplink === undefined || !status.uplink.up) {
    return "waitingUplink";
  }
  return "waiting";
}

// --- the power sparkline -------------------------------------------------------------------

export const SPARKLINE_HOURS = 24;
export const SPARKLINE_MAX_SAMPLES = 2_000;

// The samples the page has: the agent's own history when the block carries one
// (`power.history`), else the readings this browser has seen while open, one per status,
// kept to the last 24 hours.
export function powerHistory(
  previous: PowerSample[],
  status: BoxStatus | null,
  nowMs: number,
): PowerSample[] {
  const power = status?.power;
  if (power === undefined) {
    return previous;
  }
  let samples = previous;
  if (power.history !== undefined && power.history.length > 0) {
    samples = power.history;
  } else if (power.percent !== null && power.percent !== undefined) {
    const at = power.at ?? status?.at ?? new Date(nowMs).toISOString();
    if (previous[previous.length - 1]?.at !== at) {
      samples = [...previous, { at, percent: power.percent }];
    }
  }
  const since = nowMs - SPARKLINE_HOURS * 3_600_000;
  return samples.filter((sample) => Date.parse(sample.at) >= since).slice(-SPARKLINE_MAX_SAMPLES);
}

// The SVG path of the samples over the last 24 hours in a width × height box: x is time (the
// right edge is now), y is the percentage (100 at the top). Empty with fewer than two samples.
export function sparklinePath(
  samples: readonly PowerSample[],
  nowMs: number,
  width: number,
  height: number,
): string {
  if (samples.length < 2) {
    return "";
  }
  const span = SPARKLINE_HOURS * 3_600_000;
  const start = nowMs - span;
  const points = samples.map((sample) => {
    const x = ((Math.max(start, Date.parse(sample.at)) - start) / span) * width;
    const y = height - (Math.min(100, Math.max(0, sample.percent)) / 100) * height;
    return `${x.toFixed(1)} ${y.toFixed(1)}`;
  });
  return `M ${points.join(" L ")}`;
}
