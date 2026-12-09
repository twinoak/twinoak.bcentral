// The status cluster (P2-02, docs/design.md §The shell): what each chip — sync, radio, clock,
// storage, update — says and in which tint, and what its popover says and offers, as one pure
// rule over the stores' states. No new logic: every state here is one the stores already
// report (sync/syncClient, sync/radio, lib/clock, lib/persistence, lib/updates); this is only
// the surface. Texts are i18n keys with their params so components/StatusChips.svelte renders
// them through t() and a test needs no catalog.
//
// A chip that is fine is grey and short; a chip that needs a decision is tinted: warn for
// something to decide (clock not confirmed, storage not persistent, an update waiting, the sync
// stale), danger for something broken (not connected to the box, no radio, blind). Storage is
// hidden while the browser keeps the storage; update is hidden until a new build waits.
//
// Since P4-06 the radio is the hub's: the chip shows the hub's RadioState, and on a hub
// without a radio (the internet hub) or with no hub reachable it says why there is none. The
// "Last synced" chip is new: ok while the stream is live, warn when stale, danger when no hub
// is reachable — "Not connected to the box" — and its popover carries the numbers.

import type { RadioAvailability } from "../sync/radio.svelte.ts";
import type { DisconnectReason, RadioConnection } from "../sync/radioTypes.ts";
import type { HubRole } from "../sync/hubs.ts";
import type { SyncPhase, SyncStats } from "../sync/syncClient.svelte.ts";
import type { ClockTrust } from "../store/types.ts";
import type { BackupWarning, CertChipState, UplinkChip } from "./boxStatus.ts";
import type { IconName } from "./icons.ts";
import type { CheckedParams, Params } from "../i18n/numberPlaceholders.ts";

// The box's two chips (P4-10) sit after the radio: uplink (ok / warn / off) and the
// certificate warning, which folds into the clock-like pattern — hidden while fine, warn
// under 14 days, danger expired or absent.
// The backup chip (P5-12) is hidden while fine too: warn when the box's stick is not in the port
// or its newest good copy is older than 8 days, danger when a box that was replaced is back.
export type ChipId =
  "sync" | "radio" | "uplink" | "cert" | "backup" | "clock" | "storage" | "update";
export type ChipTint = "neutral" | "ok" | "warn" | "danger";

export interface Text {
  key: string;
  params?: Params;
}

export type ChipActionKind =
  "openRadio" | "openSettings" | "openBoxStatus" | "reload" | "syncNow" | "login";

export interface ChipAction {
  kind: ChipActionKind;
  label: Text;
}

export interface ChipModel {
  id: ChipId;
  visible: boolean;
  tint: ChipTint;
  // The glyph on the chip: an icon, or the radio's dot.
  icon: IconName | "dot";
  // The chip's word, and a short detail after it ("heard 3 min", "via box").
  label: Text;
  detail: Text | null;
  // The popover: a title, the sentence(s), one action. The clock popover has no action
  // button; it carries the confirm checkbox itself (the component draws it).
  title: Text;
  sentences: Text[];
  action: ChipAction | null;
}

// The box's own round with the internet hub (P4-12), as the peer row and the uplink read; null
// off a box or before the box has named its peer.
export interface PeerLineInput {
  // Whether the box's agent reports the uplink up; the box syncs with the internet hub only then.
  uplinkUp: boolean;
  // "40 s", formatted by the caller, since the last round that succeeded; null before one.
  sinceText: string | null;
  // The last attempt's error code when it failed; null when it succeeded or none was made.
  lastError: string | null;
  syncing: boolean;
}

export interface SyncInput {
  phase: SyncPhase;
  // The active hub's role, or null while none; "via box" / "via internet hub".
  hubRole: HubRole | null;
  hubName: string | null;
  // "3 min", formatted by the caller, since the last round or event; null before one.
  sinceText: string | null;
  // Seconds to the next attempt while retrying; null otherwise.
  nextAttemptInSeconds: number | null;
  stats: SyncStats;
  peer?: PeerLineInput | null;
  // The hub list has an origin the page's own Content-Security-Policy does not (P5-16,
  // lib/hubReload.svelte.ts): the page has to be loaded again before it can fail over to it.
  reloadForHub?: boolean;
  // The setup wizard saw the box leave setup mode (P5-20): the page is still the setup portal's
  // and nothing syncs, but the box is no longer "in setup".
  boxSwitched?: boolean;
}

export interface RadioInput {
  availability: RadioAvailability;
  state: RadioConnection | null;
  // "3 min", formatted by the caller (lib/elapsed.ts), or null when nothing was heard yet.
  elapsedText: string | null;
  reason: DisconnectReason | null;
  blindAfterMinutes: number | null;
  // The hub that has the radio, when this one has none (503 no_radio_here).
  radioHubUrl: string | null;
}

export interface ClockInput {
  trust: ClockTrust;
  // The PC's clock as the operator reads it, formatted by the caller.
  timeText: string;
}

export interface StorageInput {
  // What navigator.storage.persist() said on start (lib/persistence.svelte.ts); null until
  // it has answered.
  persisted: boolean | null;
}

export interface UpdateInput {
  available: boolean;
}

export interface BoxInput {
  // Whether the hub this app talks to is a box in operational mode; the two chips exist
  // nowhere else.
  onBox: boolean;
  // The uplink as lib/boxStatus.ts reads the status; null while the status says nothing.
  uplink: UplinkChip | null;
  // The certificate's state; null before the status has been read once.
  cert: { state: CertChipState; daysLeft: number | null } | null;
  // What the backups have to say (lib/boxStatus.ts backupWarning); null or absent: nothing.
  backup?: BackupWarning | null;
}

export interface ChipInputs {
  sync: SyncInput;
  radio: RadioInput;
  box: BoxInput;
  clock: ClockInput;
  storage: StorageInput;
  update: UpdateInput;
}

// The params are checked here, where they are made (P5-25: a number only as `{n}` or a listed
// non-count), and rendered by tText().
function text<P extends Params>(key: string, params?: P & CheckedParams<P>): Text {
  return params === undefined ? { key } : { key, params };
}

const OPEN_RADIO: ChipAction = { kind: "openRadio", label: text("popover.radio.open") };
const OPEN_SETTINGS: ChipAction = { kind: "openSettings", label: text("nav.settings") };
const OPEN_BOX_STATUS: ChipAction = { kind: "openBoxStatus", label: text("box.status.open") };
const SYNC_NOW: ChipAction = { kind: "syncNow", label: text("sync.now") };

// "via box" / "via internet hub" — the hub the client talks to.
export function viaText(role: HubRole | null): Text | null {
  if (role === null) {
    return null;
  }
  return text(role === "box" ? "sync.via.box" : "sync.via.internet");
}

// The peer line of the sync popover on a box (P4-12): what the box's own round with the internet
// hub says — "Internet hub: 40 s ago" while the uplink is up and the rounds succeed, "waiting
// for uplink" while it is down (nothing is tried then), the error of a failed attempt otherwise.
export function peerLine(peer: PeerLineInput): Text {
  if (!peer.uplinkUp) {
    return text("sync.peer.waiting");
  }
  if (peer.syncing) {
    return text("sync.peer.syncing");
  }
  if (peer.lastError !== null) {
    return peer.sinceText === null
      ? text("sync.peer.failed", { error: peer.lastError })
      : text("sync.peer.failedAfter", { elapsed: peer.sinceText, error: peer.lastError });
  }
  if (peer.sinceText !== null) {
    return text("sync.peer.synced", { elapsed: peer.sinceText });
  }
  return text("sync.peer.never");
}

export function syncChip(sync: SyncInput): ChipModel {
  const title = text("sync.title");
  const via = viaText(sync.hubRole);
  const numbers: Text[] = [];
  // The page was loaded before the box named its internet hub (P5-16): until the reload the
  // browser will not let the page talk to it, and the popover says so before anything else.
  if (sync.reloadForHub === true) {
    numbers.push(text("sync.reloadForHub"));
  }
  if (sync.peer !== undefined && sync.peer !== null) {
    numbers.push(peerLine(sync.peer));
  }
  numbers.push(
    // `n` is the entries received: the one number a word agrees with (P5-21, plural forms).
    text("sync.numbers", {
      n: sync.stats.pulled,
      pushed: sync.stats.pushed,
      pending: sync.stats.pendingPush,
    }),
  );
  // The refused objects are not a sentence here (P5-16): the popover draws their number as a
  // button that opens the list (components/StatusChips.svelte, lib/rejections.ts).
  switch (sync.phase) {
    case "idle":
    case "syncing":
      return {
        id: "sync",
        visible: true,
        tint: "neutral",
        icon: "update",
        label: text("sync.syncing"),
        detail: via,
        title,
        sentences: [text("popover.sync.syncing"), ...numbers],
        action: null,
      };
    case "live":
      return {
        id: "sync",
        visible: true,
        tint: "neutral",
        icon: "check",
        label:
          sync.sinceText === null
            ? text("sync.live")
            : text("sync.synced", { elapsed: sync.sinceText }),
        detail: via,
        title,
        sentences: [
          via === null
            ? text("popover.sync.live")
            : text(`popover.sync.live.${sync.hubRole ?? "box"}`),
          ...numbers,
        ],
        action: SYNC_NOW,
      };
    case "stale":
      return {
        id: "sync",
        visible: true,
        tint: "warn",
        icon: "clock",
        label:
          sync.sinceText === null
            ? text("sync.stale")
            : text("sync.synced", { elapsed: sync.sinceText }),
        detail: via,
        title,
        sentences: [
          text("popover.sync.stale"),
          ...(sync.nextAttemptInSeconds === null
            ? []
            : [text("popover.sync.retry", { seconds: sync.nextAttemptInSeconds })]),
          ...numbers,
        ],
        action: SYNC_NOW,
      };
    case "loggedOut":
      return {
        id: "sync",
        visible: true,
        tint: "warn",
        icon: "warning",
        label: text("sync.loggedOut"),
        detail: via,
        title,
        sentences: [
          text("popover.sync.loggedOut"),
          ...(sync.reloadForHub === true ? [text("sync.reloadForHub")] : []),
        ],
        action: { kind: "login", label: text("login.action") },
      };
    case "setup":
      if (sync.boxSwitched === true) {
        return {
          id: "sync",
          visible: true,
          tint: "neutral",
          icon: "check",
          label: text("sync.switched"),
          detail: null,
          title,
          sentences: [text("popover.sync.switched")],
          action: null,
        };
      }
      return {
        id: "sync",
        visible: true,
        tint: "warn",
        icon: "warning",
        label: text("sync.setup"),
        detail: null,
        title,
        sentences: [text("popover.sync.setup")],
        action: null,
      };
    case "unreachable":
    default:
      return {
        id: "sync",
        visible: true,
        tint: "danger",
        icon: "warning",
        label: text("sync.offline"),
        detail: null,
        title,
        sentences: [
          text("popover.sync.offline"),
          ...(sync.nextAttemptInSeconds === null
            ? []
            : [text("popover.sync.retry", { seconds: sync.nextAttemptInSeconds })]),
          ...numbers,
        ],
        action: SYNC_NOW,
      };
  }
}

export function radioChip(radio: RadioInput): ChipModel {
  const title = text("topbar.radio");
  const heard =
    radio.elapsedText === null ? null : text("chip.radio.heard", { elapsed: radio.elapsedText });
  const base = { id: "radio" as const, visible: true, icon: "dot" as const, title };
  if (radio.availability === "offline") {
    return {
      ...base,
      tint: "danger",
      label: text("radio.status.disconnected"),
      detail: null,
      sentences: [text("popover.radio.offline")],
      action: null,
    };
  }
  if (radio.availability === "loggedOut") {
    // Without a session nothing is known of the hub's radio (P5-16): not "connected" from the
    // last state seen, and not "disconnected" either.
    return {
      ...base,
      tint: "neutral",
      label: text("radio.status.unknown"),
      detail: null,
      sentences: [text("popover.radio.loggedOut")],
      action: null,
    };
  }
  if (radio.availability === "noRadioHere") {
    return {
      ...base,
      tint: "danger",
      label: text("radio.status.elsewhere"),
      detail: null,
      sentences: [text("popover.radio.elsewhere")],
      action: null,
    };
  }
  if (radio.availability === "unknown" || radio.state === null) {
    return {
      ...base,
      tint: "neutral",
      label: text("radio.status.unknown"),
      detail: null,
      sentences: [text("popover.radio.unknown")],
      action: OPEN_RADIO,
    };
  }
  if (radio.state === "disconnected") {
    return {
      ...base,
      tint: "danger",
      label: text("radio.status.disconnected"),
      detail: null,
      sentences: [
        radio.reason === null
          ? text("popover.radio.disconnected")
          : text(`radio.reason.${radio.reason}`),
        text("popover.radio.hubReconnects"),
      ],
      action: OPEN_RADIO,
    };
  }
  if (radio.state === "connecting") {
    return {
      ...base,
      tint: "warn",
      label: text("radio.status.connecting"),
      detail: null,
      sentences: [text("popover.radio.connecting")],
      action: OPEN_RADIO,
    };
  }
  if (radio.state === "blind") {
    return {
      ...base,
      tint: "danger",
      label: text("radio.status.blind"),
      detail: heard,
      sentences: [text("radio.blindHelp", { minutes: radio.blindAfterMinutes ?? 15 })],
      action: OPEN_RADIO,
    };
  }
  return {
    ...base,
    tint: "neutral",
    label: text("radio.status.connected"),
    detail: heard,
    sentences: [
      radio.elapsedText === null
        ? text("handover.radio.never")
        : text("radio.heard", { elapsed: radio.elapsedText }),
    ],
    action: OPEN_RADIO,
  };
}

// The uplink chip (P4-10), on a box: grey "Uplink · wifi Hjemmenet" while up, warn "Uplink
// down" while a configured uplink is down, grey "No uplink" when none is configured; the
// popover's one action opens the box status page. Hidden off a box and before the status
// says anything.
export function uplinkChipModel(box: BoxInput): ChipModel {
  const base = {
    id: "uplink" as const,
    icon: "export" as const,
    title: text("box.uplink.title"),
    action: OPEN_BOX_STATUS,
  };
  const uplink = box.uplink;
  if (!box.onBox || uplink === null) {
    return {
      ...base,
      visible: false,
      tint: "neutral",
      label: text("box.uplink.title"),
      detail: null,
      sentences: [],
    };
  }
  if (uplink.state === "off") {
    return {
      ...base,
      visible: true,
      tint: "neutral",
      label: text("box.uplink.none"),
      detail: null,
      sentences: [text("popover.uplink.none")],
    };
  }
  const detail =
    uplink.detail === null ? null : text("box.uplink.detail", { detail: uplink.detail });
  if (uplink.state === "warn") {
    return {
      ...base,
      visible: true,
      tint: "warn",
      label: text("box.uplink.down"),
      detail,
      sentences: [text("popover.uplink.down")],
    };
  }
  return {
    ...base,
    visible: true,
    tint: "neutral",
    label: text("box.uplink.title"),
    detail,
    sentences: [text("popover.uplink.up")],
  };
}

// The certificate chip (P4-10), on a box: hidden while fine, warn "Certificate: 9 days" under
// 14, danger "Certificate expired" / "No certificate"; the action opens the box status page.
export function certChipModel(box: BoxInput): ChipModel {
  const base = {
    id: "cert" as const,
    icon: "warning" as const,
    title: text("box.cert.title"),
    detail: null,
    action: OPEN_BOX_STATUS,
  };
  const cert = box.cert;
  if (!box.onBox || cert === null || cert.state === "fine") {
    return {
      ...base,
      visible: false,
      tint: "neutral",
      label: text("box.cert.title"),
      sentences: [],
    };
  }
  if (cert.state === "warn") {
    return {
      ...base,
      visible: true,
      tint: "warn",
      icon: "clock",
      label: text("box.cert.days", { n: cert.daysLeft ?? 0 }),
      sentences: [text("popover.cert.warn", { n: cert.daysLeft ?? 0 })],
    };
  }
  return {
    ...base,
    visible: true,
    tint: "danger",
    label: text(cert.daysLeft === null ? "box.cert.absent" : "box.cert.expired"),
    sentences: [text("popover.cert.danger")],
  };
}

// The backup chip (P5-12), on a box: hidden while there is nothing to say; the action opens the
// box status page, whose backup block has the numbers.
export function backupChipModel(box: BoxInput): ChipModel {
  const warning = box.onBox ? (box.backup ?? null) : null;
  return {
    id: "backup",
    visible: warning !== null,
    tint: warning === "oldBox" ? "danger" : warning === null ? "neutral" : "warn",
    icon: "warning",
    label: text(warning === null ? "box.backups.title" : `chip.backup.${warning}`),
    detail: null,
    title: text("box.backups.title"),
    sentences: warning === null ? [] : [text(`popover.backup.${warning}`)],
    action: OPEN_BOX_STATUS,
  };
}

// The clock chip: a warning until the clock is trusted; grey with a check once the operator has
// confirmed it; green once it has been taken from the hub (P4-15: the box's chrony has a
// synchronised source), with nothing for the operator to do.
export function clockChip(clock: ClockInput): ChipModel {
  const confirmed = clock.trust !== "unknown";
  const synced = clock.trust === "ntp";
  return {
    id: "clock",
    visible: true,
    tint: synced ? "ok" : confirmed ? "neutral" : "warn",
    icon: confirmed ? "check" : "clock",
    label: text(
      synced ? "chip.clock.synced" : confirmed ? "chip.clock.confirmed" : "chip.clock.notConfirmed",
    ),
    detail: null,
    title: text("settings.clock"),
    sentences: [
      text("settings.clockNow", { time: clock.timeText }),
      text(`settings.clockTrust.${clock.trust}`),
    ],
    action: null,
  };
}

// The storage chip: hidden once the browser has promised to keep the journal; a warning when
// it has not (this browser may clear its local copy; the box keeps the journal, P4-00); grey
// and short while the answer is not in yet. The one action opens the settings, where About
// says what the browser holds.
export function storageChip(storage: StorageInput): ChipModel {
  const base = {
    id: "storage" as const,
    icon: "storage" as const,
    title: text("settings.storage"),
    detail: null,
    action: OPEN_SETTINGS,
  };
  if (storage.persisted === false) {
    return {
      ...base,
      visible: true,
      tint: "warn",
      label: text("chip.storage.notPersisted"),
      sentences: [text("settings.storage.notPersisted")],
    };
  }
  return {
    ...base,
    visible: storage.persisted === null,
    tint: "neutral",
    label: text("settings.storage"),
    sentences: [text("settings.storage.unknown")],
  };
}

export function updateChip(update: UpdateInput): ChipModel {
  return {
    id: "update",
    visible: update.available,
    tint: "warn",
    icon: "update",
    label: text("chip.update"),
    detail: null,
    title: text("popover.update.title"),
    sentences: [text("update.available")],
    action: { kind: "reload", label: text("update.reload") },
  };
}

// The seven chips in the bar's order; a hidden chip is in the list with visible false.
export function statusChips(inputs: ChipInputs): ChipModel[] {
  return [
    syncChip(inputs.sync),
    radioChip(inputs.radio),
    uplinkChipModel(inputs.box),
    certChipModel(inputs.box),
    backupChipModel(inputs.box),
    clockChip(inputs.clock),
    storageChip(inputs.storage),
    updateChip(inputs.update),
  ];
}
