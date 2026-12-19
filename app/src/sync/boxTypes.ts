// The contract's box-portal shapes by hand (P4-10; contract/sync-api.openapi.yaml, "box" and
// "admin"): BoxStatus as the agent writes it and the hub merges it, BoxConfig as the wizard
// saves it, ApplyResult as the agent answers, Device and Peer for the portal's lists. The
// agent's blocks may grow (additionalProperties: true), so every block is typed as what the
// portal reads plus an index signature; a block that is absent means the hardware is not
// fitted, never an error.

import type { DevicePublicKey, PreviousDevicePublicKey } from "../store/types.ts";

export type UplinkKind = "none" | "wifi" | "ethernet" | "tether" | "lte";
export type CertificateProvider = "desec" | "cloudflare" | "manual";
export type HubMode = "setup" | "operational";

export interface BoxConfig {
  association: { name: string; boxName: string };
  wifi: { ssid: string; passphrase: string };
  uplink: {
    kind: UplinkKind;
    wifi?: { ssid: string; passphrase: string };
    lte?: { apn: string };
  };
  staffPassword?: string;
  adminPassword?: string;
  certificate: { provider: CertificateProvider; token?: string; email?: string };
  timezone: string;
  ssh?: { enabled: boolean; authorizedKey?: string };
  // Where the box reads its releases (P5-11): "<owner>/<name>" on GitHub.
  updates?: { repository?: string };
  // Backups to the USB stick (P5-12): the backup key's public half and the retention.
  backups?: { recipient?: string; keepHours?: number; keepDays?: number; keepWeeks?: number };
  // The e-paper panel (P5-13): which display is fitted (absent or `none`: no display) and
  // whether a press of the button shows the staff wifi as a QR code (default true).
  // `rotation` (P5-18): 180 for a panel mounted the other way up; absent or 0: as drawn.
  // `language` (P5-21): the words on the screens; absent: Danish.
  display?: {
    model?: DisplayModel;
    showWifiQr?: boolean;
    rotation?: DisplayRotation;
    language?: DisplayLanguage;
  };
  // The UPS's power-loss pin (P5-13): a header GPIO, or null for a UPS without the signal.
  power?: { lossGpio?: number | null };
}

export type DisplayModel = "none" | "waveshare-4in26" | "waveshare-5in" | "waveshare-2in9-v2";
// BoxConfig.display.rotation (P5-18): the picture as drawn, or turned half a turn.
export type DisplayRotation = 0 | 180;
// BoxConfig.display.language (P5-21, docs/open-questions.md 4.23).
export type DisplayLanguage = "da" | "en";

// What the display's service last reported (P5-13).
export interface DisplayBlock {
  model: DisplayModel;
  screen: "operational" | "setup" | "presence" | "powered_off" | "error" | null;
  lastDrawnAt: string | null;
  qr: "shown" | "off" | "too-long";
  error?: string | null;
  at?: string;
}

export type ApplyItemName =
  "association" | "wifi" | "uplink" | "passwords" | "certificate" | "timezone" | "ssh" | "mode";
export type ApplyItemResult = "applied" | "failed" | "needs_reboot" | "unchanged";

export interface ApplyItem {
  item: ApplyItemName;
  result: ApplyItemResult;
  reason: string | null;
}

export interface ApplyResult {
  at: string;
  items: ApplyItem[];
  needsReboot: boolean;
}

export interface Presence {
  open: boolean;
  until: string | null;
}

// Every block carries `at`, the time the agent read it (P4-09).
export interface Timed {
  at?: string;
  [key: string]: unknown;
}

export interface InterfaceBlock extends Timed {
  name: string;
  role: "ap" | "uplink" | "ethernet" | "wifi" | "tether" | "lte" | "container" | "other";
  mac?: string | null;
  ipv4?: string | null;
  // The kernel driver (P4-19), e.g. "mt76x2u"; null or absent when the agent names none.
  driver?: string | null;
  state: string;
}

export interface ApClient extends Timed {
  mac: string;
  ip?: string | null;
  hostname?: string | null;
  signal?: number | null;
  since?: string | null;
}

export interface ApBlock extends Timed {
  ssid: string;
  channel?: number | null;
  band?: string | null;
  state?: string | null;
  clients: ApClient[];
  // Which radio the staff wifi is on, chosen at boot (P5-32), and how many devices it lets in.
  radio?: "adapter" | "built-in";
  maxClients?: number;
}

// A network the uplink adapter can see; the agent writes the list into the uplink block
// (`uplink.scan`, a P4-09 follow-up) and the wizard offers it.
export interface WifiScanEntry {
  ssid: string;
  signal?: number | null;
  band?: string | null;
}

export interface UplinkBlock extends Timed {
  kind: UplinkKind;
  up: boolean;
  interface?: string;
  ip?: string | null;
  ssid?: string | null;
  apn?: string | null;
  signal?: number | null;
  gateway?: string | null;
  dns?: string[] | null;
  publicIp?: string | null;
  since?: string | null;
  reason?: string | null;
  // The agent's once-a-minute reconcile (P5-05): how many looks had to put something back,
  // when the last did, and what it did in the agent's words.
  reconcileCount?: number;
  reconciledAt?: string | null;
  reconcileReason?: string | null;
  // A wifi adapter is in the UPLINK port (P5-32): without one the kind wifi is refused.
  wifiAdapter?: boolean;
  scan?: WifiScanEntry[];
}

export interface PowerSample {
  at: string;
  percent: number;
}

export interface PowerBlock extends Timed {
  source: "mains" | "battery";
  percent?: number | null;
  voltage?: number | null;
  minutesLeft?: number | null;
  powerOffPercent?: number | null;
  inputCurrentA?: number | null;
  history?: PowerSample[];
  shutdown?: { at: string; percent: number; reason: string } | null;
}

export interface TimeBlock extends Timed {
  source: "gnss" | "ntp" | "rtc" | "none";
  stratum?: number | null;
  offsetMs?: number | null;
  gnssFix?: boolean | null;
  // Why (P5-17), put into the block by the hub from its own reading; null without one.
  gnssFixReason?: "fix" | "searching" | "receiver_off" | "no_receiver" | "not_reported" | null;
  companionOffsetSeconds?: number | null;
  // When the agent last handed a companion reading to chrony (P4-15), and the GNSS reference
  // clock's last sample offset as chrony measured it.
  gnssFedAt?: string | null;
  gnssOffsetMs?: number | null;
}

export interface DiskBlock extends Timed {
  dataUsedBytes: number;
  dataFreeBytes: number;
  nvmeTempC?: number | null;
  smartHealthy?: boolean | null;
  lastBackupAt?: string | null;
  lastBackupBytes?: number | null;
}

export interface ThrottledFlags {
  raw?: string;
  underVoltageNow?: boolean;
  frequencyCappedNow?: boolean;
  throttledNow?: boolean;
  underVoltageOccurred?: boolean;
  throttledOccurred?: boolean;
}

export interface SystemBlock extends Timed {
  imageVersion: string;
  hubVersion: string;
  hostname?: string;
  uptimeSeconds?: number;
  socTempC?: number | null;
  throttled?: ThrottledFlags | null;
  load?: number[];
  memFreeBytes?: number;
  memTotalBytes?: number;
  // The swap the kernel has switched on (P5-05): anything but 0 is an image that came out wrong.
  swapBytes?: number;
  overlayRoot?: boolean;
  watchdog?: boolean;
}

export interface RadioBlock extends Timed {
  devicePresent: boolean;
  state?: "disconnected" | "connecting" | "connected" | "blind";
  board?: string | null;
  firmware?: string | null;
  publicKey?: string | null;
  lastHeardAt?: string | null;
  contacts?: { known: number; registered: number; max: number } | null;
  queuePhase?: string | null;
}

// The manual provider's TXT record the admin must publish while the box waits (P4-11).
export interface PendingChallenge {
  name: string;
  type: "TXT";
  value: string;
  since: string;
}

export interface CertBlock extends Timed {
  name: string;
  daysLeft: number | null;
  notAfter?: string | null;
  issuer?: string | null;
  lastRenewalAt?: string | null;
  lastRenewalResult?: string | null;
  provider?: CertificateProvider | null;
  pendingChallenge?: PendingChallenge | null;
}

export interface SyncOutcome {
  at: string;
  ok: boolean;
  pulled: number;
  pushed: number;
  error: string | null;
}

export interface Peer {
  id: string;
  url: string;
  hubId: string;
  name: string;
  role: "box" | "internet";
  pairedAt: string;
  lastAttempt: SyncOutcome | null;
  lastSuccessAt: string | null;
  syncing: boolean;
  updatedAt: string;
  // In the answer of POST /peers/pair only (P5-15): the box took this peer's association id.
  associationAdopted?: boolean;
}

// POST /peers/pair/preview (P5-15): the peer as the box read it, the two association ids, and
// whether the box holds no journal — the one condition under which it takes `theirs`.
export interface PairPreview {
  hubId: string;
  name: string;
  role: "box" | "internet";
  ours: string;
  theirs: string;
  adoptable: boolean;
  alreadyPaired: boolean;
}

// What the pairing card says before Pair: nothing while the ids are equal, that the box will
// join the internet hub's association (a box without a journal), or that it cannot (a box
// with one: the pairing would be refused `association_mismatch`).
export type PairingAdvice = "same" | "willJoin" | "cannot";

export function pairingAdvice(preview: PairPreview): PairingAdvice {
  if (preview.ours === preview.theirs) {
    return "same";
  }
  return preview.adoptable ? "willJoin" : "cannot";
}

export interface BoxStatus {
  mode: HubMode;
  at: string;
  presence: Presence;
  // What the status LED shows (P5-05). Not shown by the portal: the LED shows it (P5-20).
  led?: string;
  interfaces?: InterfaceBlock[];
  lastApply?: ApplyResult;
  ap?: ApBlock;
  uplink?: UplinkBlock;
  power?: PowerBlock;
  time?: TimeBlock;
  disk?: DiskBlock;
  system?: SystemBlock;
  radio?: RadioBlock;
  cert?: CertBlock;
  update?: BoxUpdateStatus;
  backup?: BackupStatus;
  display?: DisplayBlock;
  takeover?: TakeoverStatus;
  peers?: Peer[];
}

// Backups to the USB stick and the takeover from one (P5-12; contract BackupStick, BackupCopy,
// BackupOutcome, BoxBackups, BackupStatus, TakeoverStatus, TakeoverOffer).
export type BackupReason = "weekly" | "activity" | "manual" | "before-update";
// `refused` (P5-19): the stick runs at SuperSpeed — it is in a blue port — and the box does not
// use it there: not adopted, not mounted, nothing written.
export type BackupStickState = "adopted" | "new" | "foreign" | "unusable" | "refused";

export interface BackupStick {
  state: BackupStickState;
  reason: "filesystem" | "partitions" | "unreadable" | "superspeed" | null;
  label: string | null;
  filesystem: string | null;
  sizeBytes: number | null;
  freeBytes: number | null;
  boxName: string | null;
  adoptedAt: string | null;
}

export interface BackupCopy {
  id: string;
  at: string;
  reason: BackupReason;
  boxName: string;
  sizeBytes: number;
  entries: number;
  incidents: number;
  register: number;
  hubVersion: string | null;
  schemaVersion: number | null;
}

export type BackupResult = "ok" | "nothing" | "no_stick" | "no_key" | "stick_full" | "failed";

export interface BackupOutcome {
  at: string;
  result: BackupResult;
  reason: BackupReason | null;
  copy: string | null;
  sizeBytes: number | null;
  message: string | null;
}

export interface BoxBackups {
  recipient: string | null;
  known: boolean;
  stick: BackupStick | null;
  copies: BackupCopy[];
  last: BackupOutcome | null;
  newestGoodAt: string | null;
  nextCheckAt: string | null;
  running: boolean;
  keep: { hours: number; days: number; weeks: number; beforeUpdateDays: number };
}

export type TakeoverState = "verifying" | "restoring" | "done" | "failed";

export interface BackupStatus {
  stick: {
    present: boolean;
    known: boolean;
    label: string | null;
    freeBytes: number | null;
    // A stick is in the port and the box does not use it there (P5-19).
    refused?: "superspeed" | null;
  };
  last: BackupOutcome | null;
  newestGoodAt: string | null;
  nextCheckAt: string | null;
  copies: number;
  running: boolean;
  takeover?: {
    state: TakeoverState;
    copy: string | null;
    message: string | null;
    // The agent's own sighting of the box this one replaced, on the wifi (P5-19).
    oldBoxSeenAt?: string | null;
    oldBoxBssid?: string | null;
    // Whether the copy's manifest named the old box's access point (P5-24): without an address
    // the wifi is not watched for it.
    oldBoxWatched?: boolean;
    // The box the copy is of, from its manifest (P5-25).
    previousBoxName?: string | null;
  } | null;
  at?: string;
}

// The hub's own block on a box that took over from a backup; absent on every other box.
export interface TakeoverStatus {
  at: string | null;
  backupAt: string | null;
  previousHubId: string;
  announced: boolean;
  oldBoxSeenAt: string | null;
  // The old box's access point as the agent's scan saw it (P5-19); null when the old box was
  // seen by an entry only, or not at all.
  oldBoxBssid?: string | null;
  // The agent's word on whether it has an address to know the old box by on the wifi (P5-24);
  // absent until the agent has reported.
  oldBoxWatched?: boolean;
  // The name of the box taken over from, from the copy's manifest (P5-25); absent until the
  // agent has reported, null when it named none.
  previousBoxName?: string | null;
}

export interface TakeoverOffer {
  // The agent's one-time age recipient: the backup key is encrypted to it in the browser.
  recipient: string;
  stick: BackupStick | null;
  copies: BackupCopy[];
}

// The box's own updates (P5-11; contract BoxUpdateStatus, BoxRelease, BoxUpdateOutcome,
// BoxUpdates): the install under way as the status carries it, and the list GET /box/updates
// answers — the releases of the box's repository, each judged by the box.
export type BoxUpdateState =
  "idle" | "downloading" | "verifying" | "writing" | "rebooting" | "trial" | "failed";

// Why the box will not install a release or why an update did not happen (P5-19; the contract's
// UpdateReasonCode). A string, not a union: a box may run a newer version than this app and send
// a code it has no words for — the box's own sentence is shown then (lib/boxUpdates.ts).
export type UpdateReasonCode = string;

export interface BoxUpdateStatus extends Timed {
  state: BoxUpdateState;
  tag: string | null;
  progress: { doneBytes: number; totalBytes: number } | null;
  message?: string | null;
  // With `failed`: the reason's code beside the sentence in `message`.
  reasonCode?: UpdateReasonCode | null;
  checkedAt?: string | null;
}

export type BoxReleaseState = "installed" | "newer" | "older" | "cannot_install";

export interface BoxRelease {
  tag: string;
  version: string;
  name?: string | null;
  publishedAt?: string | null;
  prerelease: boolean;
  notes?: string | null;
  sizeBytes?: number | null;
  schemaVersion?: number | null;
  state: BoxReleaseState;
  reasonCode?: UpdateReasonCode | null;
  reason?: string | null;
}

export interface BoxUpdateOutcome {
  tag: string;
  version: string;
  fromVersion?: string | null;
  slot?: "a" | "b" | null;
  result: "installed" | "failed";
  message?: string | null;
  reasonCode?: UpdateReasonCode | null;
  at: string;
}

export interface BoxUpdates {
  running: { version: string; slot: "a" | "b" | null };
  repository: string;
  checkedAt: string | null;
  checkError: string | null;
  dataSchemaVersion?: number | null;
  // An operation is open: installing needs the typed sentence (lib/boxUpdates.ts).
  operationOpen: boolean;
  releases: BoxRelease[];
  last: BoxUpdateOutcome | null;
}

export interface Device {
  deviceId: string;
  associationId: string;
  name: string;
  role: "staff" | "admin" | "hub";
  // The device's enrolment key, and the keys a re-enrolment replaced (P4-16): what its entries'
  // signatures verify against.
  publicKey: DevicePublicKey;
  previousKeys?: PreviousDevicePublicKey[];
  enrolledAt: string;
  enrolledBy: { kind: "invitation" | "pairing" | "setup" | "admin"; deviceId?: string };
  enrolledOnHub: string;
  revoked: boolean;
  revokedAt?: string;
  updatedAt: string;
  lastSeenAt?: string;
  // The device's live sessions on the hub that answers (P5-02).
  sessions?: number;
}

// What /box/verify-journal answers (P4-16, contract JournalVerification): every entry of the
// association checked against the devices' keys, as `bcentral verify` does on an export. POST
// runs the check, GET answers the last report the box kept (P5-10). `signedByRevoked` counts the
// entries that verify and whose device has since been revoked: they stay valid, and are named.
export type VerificationReason = "bad_signature" | "unsigned" | "unknown_device";

export interface VerificationFailure {
  id: string;
  deviceId: string;
  deviceSeq: number;
  reason: VerificationReason;
}

export interface SequenceGap {
  deviceId: string;
  afterSeq: number;
  beforeSeq: number;
}

export interface DeviceVerification {
  deviceId: string;
  name: string;
  role: string;
  known: boolean;
  revoked: boolean;
  entries: number;
  verified: number;
  failed: number;
  unsigned: number;
  maxSeq: number;
}

export interface JournalVerification {
  at: string;
  ok: boolean;
  entries: number;
  verified: number;
  failed: number;
  unsigned: number;
  unknownDevices: number;
  signedByRevoked: number;
  failures: VerificationFailure[];
  gaps: SequenceGap[];
  devices: DeviceVerification[];
}

export interface HubIdentity {
  hubId: string;
  name: string;
  hubRole: "box" | "internet";
  domain?: string;
  appVersion: string;
  hubVersion: string;
}

export interface HubVersion {
  hubVersion: string;
  appVersion: string;
  imageVersion?: string;
  contractVersion: string;
}
