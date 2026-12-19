// The setup wizard's state machine (P4-10, P4-18; contract/sync-protocol.md "Box lifecycle"):
// five numbered steps on a box in setup mode — welcome (the button, watched live over the public
// `GET /box/presence` before anyone logs in, then the admin card's setup passphrase), association
// (name and box name), staff wifi (SSID and a generated passphrase), uplink (none / wifi /
// Ethernet / tethering / LTE), passwords (two generated, the pairing code and the certificate) —
// then the apply: the configuration is saved (PUT /box/config), applied (POST /box/apply, the
// agent's per-item result), the box is paired with the internet hub when a code was typed and
// the uplink is up, and the status is watched for the uplink, the certificate and the switch to
// operational mode; once the box has switched the polling stops for good (P5-03: nothing answers
// here any more) and the screen sends the operator to the new address. The apply restarts the
// box's wifi under the tab (P5-35): an apply whose answer is lost on the way is read off the
// status's `lastApply` once the box answers again, and a wizard opened on a box that has applied
// a configuration — a reload after Apply — opens at its last step. The wizard enrols no device (the contract's first-device rule: a browser on
// http://192.168.4.1 has no key store; the first browser on https://<name> comes in with the
// admin password). The passwords step also makes the association's backup key (P5-12,
// lib/backupKey.ts): its public half goes into the configuration, its private half onto the
// admin card and nowhere else. And the first screen has a second way out: a spare box takes
// over from a backup stick — the copies on the stick are listed, one is picked, the backup key
// is typed, encrypted in this browser to a one-time key of the box and posted; the box checks
// every file before it changes anything, then restores and restarts as the box the copy is of.
// Every rule a field obeys is lib/boxConfig.ts's (the contract's patterns);
// every refusal keeps the hub's code so the screen says one sentence.
//
// A factory over the auth and the box portal, with a clock and a random source, so the test
// drives it against a fake box hub in memory; pages/PortalPage.svelte builds the app's.

import type { Auth } from "../sync/auth.svelte.ts";
import {
  BoxActionError,
  STATUS_POLL_MS,
  translateBoxError,
  type BoxPortal,
} from "../sync/box.svelte.ts";
import { REQUEST_TIMEOUT_MS } from "../sync/hubClient.ts";
import type {
  ApplyResult,
  BackupCopy,
  BoxStatus,
  DisplayLanguage,
  PendingChallenge,
  Peer,
  Presence,
  TakeoverOffer,
  WifiScanEntry,
} from "../sync/boxTypes.ts";
import {
  boxUrl,
  checkAssociation,
  checkCertificate,
  checkPairingCode,
  checkPairingUrl,
  checkPasswords,
  checkUplink,
  checkWifi,
  DEFAULT_DOMAIN,
  defaultSsid,
  draftsFrom,
  emptyDrafts,
  hasFaults,
  internetHubUrl,
  suggestBoxName,
  toBoxConfig,
  type ConfigDrafts,
  type Faults,
} from "./boxConfig.ts";
import { certState, type CertState } from "./boxStatus.ts";
import { browserRandom, generateSecret, type Random } from "./generate.ts";
import {
  cleanBackupKey,
  encryptBackupKey,
  generateBackupKey,
  type BackupKey,
} from "./backupKey.ts";
import { cardDate, setCards, type Cards } from "./cards.svelte.ts";

// "takeover" is the other way out of the first screen (P5-12): a spare box that takes over from
// a backup stick instead of being set up as a new box.
export type WizardStep =
  "welcome" | "association" | "wifi" | "uplink" | "passwords" | "apply" | "done" | "takeover";

//   loading    the box is asked what the stick holds (GET /box/backups/takeover)
//   choosing   the copies are listed; one is picked and the backup key typed
//   sending    the key is encrypted here and posted; the box checks every file before it answers
//   running    accepted: the box restores and restarts as the box the copy is of
//   done       the box has left setup mode (or the setup wifi)
//   failed     the restore failed after it was accepted; `message()` is the agent's word
export type TakeoverPhase = "loading" | "choosing" | "sending" | "running" | "done" | "failed";

export interface WizardTakeover {
  phase(): TakeoverPhase;
  offer(): TakeoverOffer | null;
  // The copy picked, or null.
  copy(): BackupCopy | null;
  // A refusal: the box names the file and says nothing was written.
  error(): BoxActionError | null;
  message(): string | null;
  // The address the box answers at once it has taken over (the copy's box name).
  boxUrl(): string;
  open(): Promise<void>;
  reload(): Promise<void>;
  choose(copy: BackupCopy): void;
  // False when `keyText` is no backup key, or the box refused.
  submit(keyText: string): Promise<boolean>;
  cancel(): void;
}

// The backup key's two operations, so a test can make them deterministic.
export interface BackupKeys {
  generate(): Promise<BackupKey>;
  encrypt(identity: string, recipient: string): Promise<string>;
}

// What the first screen says about the USB stick before the takeover step is opened (P5-20),
// from the box's offer (GET /box/backups/takeover, no session, the button pressed):
//   unknown     the box offers nothing (not asked yet, the window closed, or not answered)
//   none        no stick in the port
//   refused     a stick in a blue port: the box reads nothing from it there (P5-19)
//   unusable    a stick the box cannot read
//   notAdopted  a stick no box has adopted: it holds no backups
//   empty       an adopted stick with no complete copy on it
//   copies      an adopted stick with copies: how many, the newest one's time and box
export type StickSummary =
  | { kind: "unknown" | "none" | "refused" | "unusable" | "notAdopted" | "empty" }
  | { kind: "copies"; count: number; newestAt: string; boxName: string }
  // P5-28: the box has been asked and has not answered yet — how long so far, and how long the
  // hub waits for its agent at most (s), counted as the pairing's wait is.
  | { kind: "reading"; waited: number; max: number }
  // P5-28: no answer came (the hub's 504 agent_timeout, or no hub at all): after how long.
  | { kind: "noAnswer"; waited: number };

// How long the hub waits for the box agent before it answers 504 agent_timeout (the hub's
// Limits.BoxApplyTimeout, which box.error.agent_timeout names too).
export const AGENT_WAIT_SECONDS = 30;

export function stickSummary(offer: TakeoverOffer | null): StickSummary {
  if (offer === null) {
    return { kind: "unknown" };
  }
  const stick = offer.stick;
  if (stick === null) {
    return { kind: "none" };
  }
  if (stick.state === "refused" || stick.state === "unusable") {
    return { kind: stick.state };
  }
  const newest = offer.copies[0];
  if (newest === undefined) {
    return { kind: stick.state === "new" ? "notAdopted" : "empty" };
  }
  return {
    kind: "copies",
    count: offer.copies.length,
    newestAt: newest.at,
    boxName: newest.boxName,
  };
}

// Polls without an answer after which a box that was restoring is taken to have left the setup
// wifi (it restarts its access point under the staff wifi's name).
export const TAKEOVER_AWAY_POLLS = 20;

// The five numbered steps, in order.
export const WIZARD_STEPS: readonly WizardStep[] = [
  "welcome",
  "association",
  "wifi",
  "uplink",
  "passwords",
];

//   idle       nothing started
//   saving     PUT /box/config
//   applying      POST /box/apply, waiting for the agent
//   reconnecting  the apply's answer did not come (P5-35): the box restarts its wifi under the
//                 tab, and the device joins the new one; the status is read until it names the
//                 apply (`lastApply`), which then stands for the answer
//   pairing       the uplink is awaited, then POST /peers/pair
//   watching      done: the status is watched for the uplink, the certificate and the mode
//   failed        a step refused; `error()` says which, Apply again retries from the start
export type ApplyPhase =
  "idle" | "saving" | "applying" | "reconnecting" | "pairing" | "watching" | "failed";

// How long after the apply was sent a status that still names the earlier apply means that this
// one was not made (P5-35): the hub waits for the agent AGENT_WAIT_SECONDS at most (then 504), and
// a request the browser gave up on after REQUEST_TIMEOUT_MS reached the hub before then or never;
// the agent writes its status in the same step as the result.
export const APPLY_CONFIRM_MS = AGENT_WAIT_SECONDS * 1000 + REQUEST_TIMEOUT_MS;

export interface WizardDeps {
  auth: Pick<Auth, "setupLogin" | "hasSetupSession">;
  box: BoxPortal;
  now: () => number;
  // The browser's time zone, when it is one the contract accepts (lib/boxConfig.ts).
  timezone: string;
  // The language the box's display speaks (P5-21): the browser's, by displayLanguageFor.
  displayLanguage: DisplayLanguage;
  random?: Random;
  backupKeys?: BackupKeys;
  // How long the pairing waits for the uplink to come up after the apply (ms), and how often
  // the presence and the status are read (setup mode has no stream).
  uplinkWaitMs?: number;
  pollMs?: number;
}

export interface PairingDrafts {
  url: string;
  code: string;
}

export interface Wizard {
  step(): WizardStep;
  // 1–5 for the numbered steps; 5 on apply and done (they finish step 5). The takeover is
  // outside the five and has no number: null (P5-25).
  stepNumber(): number | null;
  readonly drafts: ConfigDrafts;
  readonly pairing: PairingDrafts;
  // The hub's domain (`BCENTRAL_DOMAIN`), read from its identity; the default until then.
  domain(): string;
  status(): BoxStatus | null;
  // The presence window: before the login from the public `GET /box/presence` (P4-18), after
  // it from the status; null while the box has not answered yet.
  presenceOpen(): boolean | null;
  // The welcome step's password field opens once the button was pressed.
  canLogin(): boolean;
  loggedIn(): boolean;
  busy(): boolean;
  error(): BoxActionError | null;
  // The faults of the current step's fields (lib/boxConfig.ts keys).
  faults(): Faults;
  canProceed(): boolean;
  // The networks the agent's scan lists for the uplink step (`uplink.scan`), newest status.
  wifiScan(): WifiScanEntry[];
  // No wifi adapter is in the UPLINK port (P5-32, `uplink.wifiAdapter` false): the kind wifi is
  // not offered. False while the box has not said.
  noWifiAdapter(): boolean;
  // The box name is accepted provisionally: the internet hub judges it at pairing
  // (`name_mismatch`); true until the box is paired.
  boxNameProvisional(): boolean;
  applyPhase(): ApplyPhase;
  applyResult(): ApplyResult | null;
  pairResult(): Peer | null;
  pairError(): BoxActionError | null;
  // How long the pairing has waited for the uplink so far, and how long it waits at most (s).
  pairingWaitedSeconds(): number;
  pairingWaitSeconds(): number;
  certState(): CertState;
  // The TXT record the manual provider waits for (P5-25), from the status the box reports
  // (`cert.pendingChallenge`, the field Settings → Box and the status page show); null until the
  // box has named one, and once the certificate is there.
  pendingChallenge(): PendingChallenge | null;
  uplinkUp(): boolean;
  modeSwitched(): boolean;
  // The wizard opened at its last step because the box had applied a configuration when the
  // page was loaded (P5-35): the drafts are the box's configuration, the secrets of the passwords
  // step were shown once and are not known here.
  resumed(): boolean;
  // "Set up again" from the last step (P5-35): the five steps from the association on, with the
  // box's configuration in the fields; nothing changes on the box until Apply.
  setUpAgain(): void;
  // The address to open after the switch, and the two cards with everything generated.
  boxUrl(): string;
  cards(): Cards;
  // The backup key made for this box (P5-12): its public half goes into the configuration, its
  // private half onto the admin card. Null until the passwords step has made it.
  backupKey(): BackupKey | null;
  readonly takeover: WizardTakeover;
  // The first screen's word on the USB stick (P5-20), read once the button has been pressed
  // and again on readStick(); "unknown" until the box has answered.
  stick(): StickSummary;
  readStick(): Promise<void>;
  start(): Promise<void>;
  stop(): void;
  login(setupPassword: string): Promise<boolean>;
  next(): void;
  back(): void;
  generatePassphrase(): void;
  generatePasswords(): void;
  apply(): Promise<void>;
  retryPairing(): Promise<void>;
}

export const UPLINK_WAIT_MS = 90_000;

export function createWizard(deps: WizardDeps): Wizard {
  const random = deps.random ?? browserRandom;
  const uplinkWaitMs = deps.uplinkWaitMs ?? UPLINK_WAIT_MS;
  const backupKeys: BackupKeys = deps.backupKeys ?? {
    generate: generateBackupKey,
    encrypt: encryptBackupKey,
  };
  let step: WizardStep = $state("welcome");
  const drafts: ConfigDrafts = $state(emptyDrafts(deps.timezone, deps.displayLanguage));
  const pairing: PairingDrafts = $state({ url: "", code: "" });
  let domain = $state(DEFAULT_DOMAIN);
  let presence: Presence | null = $state.raw(null);
  let loggedIn = $state(false);
  let busy = $state(false);
  let error: BoxActionError | null = $state.raw(null);
  let setupPassword = $state("");
  let applyPhase: ApplyPhase = $state("idle");
  let applyResult: ApplyResult | null = $state.raw(null);
  let pairResult: Peer | null = $state.raw(null);
  let pairError: BoxActionError | null = $state.raw(null);
  let pairingWaited = $state(0);
  // The box has left setup mode: nothing is polled any more.
  let switched = $state(false);
  let stopPolling: (() => void) | null = null;
  // P5-35: opened at the last step on a box with an applied configuration; asked once per wizard.
  let resumed = $state(false);
  let resumeAsked = false;
  // The apply in flight or last sent (P5-35): when it was sent (deps.now()), and the `at` of the
  // status's `lastApply` before it — a status that names another apply names this one.
  let applySentAt: number | null = null;
  let lastApplyBefore: string | null = null;
  let backupKey: BackupKey | null = $state.raw(null);
  let takeoverPhase: TakeoverPhase = $state("loading");
  let takeoverOffer: TakeoverOffer | null = $state.raw(null);
  let takeoverCopy: BackupCopy | null = $state.raw(null);
  let takeoverError: BoxActionError | null = $state.raw(null);
  let takeoverMessage: string | null = $state(null);
  let takeoverAway = 0;
  let stickOffer: TakeoverOffer | null = $state.raw(null);
  let stickAsked = false;
  // The stick read under way (P5-28): since when by deps.now(), or null; how long it has waited
  // (s, moved on every poll as the pairing's wait is); whether the last read had no answer.
  let stickReadingSince: number | null = $state(null);
  let stickWaited = $state(0);
  let stickNoAnswer = $state(false);

  const status = () => deps.box.status();

  // One key per wizard: made when the passwords are, so the admin card that is printed there
  // already carries it.
  let makingKey: Promise<BackupKey> | null = null;
  function ensureBackupKey(): Promise<BackupKey> {
    makingKey ??= backupKeys.generate().then((key) => {
      backupKey = key;
      return key;
    });
    return makingKey;
  }

  function fail(failure: unknown): BoxActionError {
    const translated = translateBoxError(failure);
    error = translated;
    return translated;
  }

  async function start(): Promise<void> {
    if (switched) {
      return;
    }
    if (stopPolling === null) {
      const timer = setInterval(() => void tick(), deps.pollMs ?? STATUS_POLL_MS);
      stopPolling = () => clearInterval(timer);
      void tick();
    }
    try {
      const identity = await deps.box.identity();
      if (typeof identity.domain === "string" && identity.domain !== "") {
        domain = identity.domain;
      }
    } catch {
      // The default domain stands until the hub answers.
    }
    if (pairing.url === "") {
      pairing.url = internetHubUrl(domain);
    }
    await resume();
  }

  // A wizard opened with a setup session still alive (P5-35: a reload, or a second tab) reads
  // what the box has applied: a box whose status reports a `lastApply` holds an applied
  // configuration (the agent applies it again at every start, box/agent/box_agent.py), and the
  // wizard opens at its last step with that configuration — the certificate's state, the TXT
  // record, the address to open next. A session without an applied configuration is the
  // welcome step, logged in.
  async function resume(): Promise<void> {
    if (resumeAsked || loggedIn || step !== "welcome") {
      return;
    }
    resumeAsked = true;
    if (!(await deps.auth.hasSetupSession())) {
      return;
    }
    const current = await deps.box.refreshStatus();
    if (current === null || loggedIn || step !== "welcome") {
      return;
    }
    loggedIn = true;
    if (current.lastApply === undefined) {
      return;
    }
    let config;
    try {
      config = await deps.box.getConfig();
    } catch {
      return;
    }
    if (config === null || step !== "welcome") {
      return;
    }
    Object.assign(drafts, draftsFrom(config));
    applyResult = null;
    applyPhase = "watching";
    resumed = true;
    step = "done";
    error = null;
  }

  // "Set up again" (P5-35): from the last step back to the association, the box's configuration
  // in the fields (the passwords are generated anew on their step).
  function setUpAgain(): void {
    if (step !== "done" || switched) {
      return;
    }
    resumed = false;
    applyPhase = "idle";
    applyResult = null;
    applySentAt = null;
    pairResult = null;
    pairError = null;
    pairingStarted = false;
    pairingStartedAt = null;
    enter("association");
  }

  function stop(): void {
    stopPolling?.();
    stopPolling = null;
  }

  function presenceOpen(): boolean | null {
    if (loggedIn) {
      return status()?.presence.open ?? presence?.open ?? null;
    }
    return presence?.open ?? null;
  }

  async function login(password: string): Promise<boolean> {
    busy = true;
    error = null;
    try {
      await deps.auth.setupLogin(password);
      setupPassword = password;
      loggedIn = true;
      await deps.box.refreshStatus();
      return true;
    } catch (failure) {
      fail(failure);
      return false;
    } finally {
      busy = false;
    }
  }

  function faultsOf(current: WizardStep): Faults {
    switch (current) {
      case "association":
        return checkAssociation(drafts);
      case "wifi":
        return checkWifi(drafts);
      case "uplink":
        return checkUplink(drafts, status()?.uplink?.wifiAdapter);
      case "passwords": {
        const faults: Faults & { pairingCode?: string; pairingUrl?: string } = {
          ...checkPasswords(drafts, true),
          ...checkCertificate(drafts, false),
        };
        if (pairing.code !== "") {
          const code = checkPairingCode(pairing.code);
          if (code !== null) {
            faults.pairingCode = code;
          }
          const url = checkPairingUrl(pairing.url);
          if (url !== null) {
            faults.pairingUrl = url;
          }
        }
        return faults;
      }
      default:
        return {};
    }
  }

  function canProceed(): boolean {
    if (busy) {
      return false;
    }
    if (step === "welcome") {
      return loggedIn;
    }
    return !hasFaults(faultsOf(step));
  }

  // What a step starts with when it is first entered.
  function enter(next: WizardStep): void {
    if (next === "association" && drafts.boxName === "" && drafts.associationName !== "") {
      drafts.boxName = suggestBoxName(drafts.associationName);
    }
    if (next === "wifi") {
      if (drafts.ssid === "") {
        drafts.ssid = defaultSsid(drafts.boxName);
      }
      if (drafts.passphrase === "") {
        drafts.passphrase = generateSecret(random);
      }
    }
    if (next === "passwords") {
      if (drafts.staffPassword === "") {
        drafts.staffPassword = generateSecret(random);
      }
      if (drafts.adminPassword === "") {
        drafts.adminPassword = generateSecret(random);
      }
      if (pairing.url === "") {
        pairing.url = internetHubUrl(domain);
      }
      void ensureBackupKey().catch(() => {
        // Said at Apply, where the key is needed.
        makingKey = null;
      });
    }
    step = next;
    error = null;
  }

  function next(): void {
    if (!canProceed()) {
      return;
    }
    if (step === "association" && drafts.boxName === "") {
      return;
    }
    const index = WIZARD_STEPS.indexOf(step);
    const following = WIZARD_STEPS[index + 1];
    if (following !== undefined) {
      enter(following);
    }
  }

  function back(): void {
    const index = WIZARD_STEPS.indexOf(step);
    if (index > 0) {
      enter(WIZARD_STEPS[index - 1] ?? "welcome");
    } else if (step === "apply" && applyPhase === "failed") {
      enter("passwords");
    }
  }

  function cards(): Cards {
    return {
      associationName: drafts.associationName,
      boxName: drafts.boxName,
      boxUrl: boxUrl(drafts.boxName, domain),
      ssid: drafts.ssid,
      passphrase: drafts.passphrase === "" ? null : drafts.passphrase,
      staffPassword: drafts.staffPassword === "" ? null : drafts.staffPassword,
      setupPassword: setupPassword === "" ? null : setupPassword,
      adminPassword: drafts.adminPassword === "" ? null : drafts.adminPassword,
      backupKey: backupKey?.identity ?? null,
      printedOn: cardDate(deps.now()),
    };
  }

  // --- the takeover (P5-12) -------------------------------------------------------------------

  async function loadOffer(): Promise<void> {
    takeoverPhase = "loading";
    takeoverError = null;
    try {
      takeoverOffer = await deps.box.takeoverOffer();
    } catch (failure) {
      takeoverOffer = null;
      takeoverError = translateBoxError(failure);
    }
    // The newest copy is the one to take unless the operator knows better.
    takeoverCopy = takeoverOffer?.copies[0] ?? null;
    takeoverPhase = "choosing";
  }

  async function openTakeover(): Promise<void> {
    step = "takeover";
    error = null;
    takeoverMessage = null;
    await loadOffer();
  }

  async function submitTakeover(keyText: string): Promise<boolean> {
    const identity = cleanBackupKey(keyText);
    if (takeoverOffer === null || takeoverCopy === null || takeoverPhase !== "choosing") {
      return false;
    }
    if (identity === null) {
      takeoverError = new BoxActionError("backup_key_invalid", "not a backup key");
      return false;
    }
    takeoverPhase = "sending";
    takeoverError = null;
    try {
      // Encrypted here, to the key the box made for this one takeover: the setup wifi is plain HTTP.
      const encrypted = await backupKeys.encrypt(identity, takeoverOffer.recipient);
      await deps.box.takeOver(takeoverCopy.id, takeoverCopy.boxName, encrypted);
      takeoverAway = 0;
      takeoverPhase = "running";
      return true;
    } catch (failure) {
      takeoverError = translateBoxError(failure);
      takeoverPhase = "choosing";
      return false;
    }
  }

  // While the box restores: its status says `failed` with the reason when it does; a box that
  // has left setup mode, or the setup wifi, has taken over.
  async function watchTakeover(): Promise<void> {
    const current = await deps.box.refreshStatus();
    const progress = current?.backup?.takeover ?? null;
    if (progress?.state === "failed") {
      takeoverMessage = progress.message;
      takeoverPhase = "failed";
      return;
    }
    takeoverAway = current === null ? takeoverAway + 1 : 0;
    const left = current === null ? await deps.box.leftSetup() : current.mode === "operational";
    if (left === true || takeoverAway >= TAKEOVER_AWAY_POLLS) {
      takeoverMessage = progress?.message ?? null;
      takeoverPhase = "done";
      switched = true;
      deps.box.noteSwitched();
      stop();
    }
  }

  // The stick (P5-20): the offer is served only while the window is open, so it is asked for
  // once the window is first seen open on the first screen; "Read the stick again" asks again.
  // While the box is asked, the line says so and counts; with no answer (P5-28: the agent is not
  // running, or the hub is gone) it says after how long and what to do. A 403 is an answer: the
  // window closed meanwhile, and the presence line says to press the button.
  async function readStick(): Promise<void> {
    if (stickReadingSince !== null) {
      return;
    }
    stickAsked = true;
    const since = deps.now();
    stickReadingSince = since;
    stickWaited = 0;
    stickNoAnswer = false;
    try {
      stickOffer = await deps.box.takeoverOffer();
    } catch (failure) {
      stickOffer = null;
      stickNoAnswer = translateBoxError(failure).status !== 403;
    } finally {
      stickWaited = Math.round((deps.now() - since) / 1000);
      stickReadingSince = null;
    }
  }

  function stick(): StickSummary {
    if (stickReadingSince !== null) {
      return { kind: "reading", waited: stickWaited, max: AGENT_WAIT_SECONDS };
    }
    if (stickNoAnswer) {
      return { kind: "noAnswer", waited: stickWaited };
    }
    return stickSummary(stickOffer);
  }

  async function firstStickRead(): Promise<void> {
    if (!stickAsked && step === "welcome" && presenceOpen() === true) {
      await readStick();
    }
  }

  // The pairing waits for the uplink the apply brought up: the poll below pairs on the first
  // status that says `uplink.up`, or gives up at the deadline (no sleep: the timer is the wait),
  // saying how long it waited.
  let pairingStartedAt: number | null = null;
  let pairingStarted = false;

  function finishApply(): void {
    applyPhase = "watching";
    step = "done";
  }

  // The agent's result, from the answer or — when that was lost — from the status: the pairing
  // when a code was typed and there is an uplink to pair over, else the last step.
  function applied(result: ApplyResult): void {
    applyResult = result;
    error = null;
    if (drafts.uplinkKind !== "none" && pairing.code !== "") {
      applyPhase = "pairing";
      pairingStarted = false;
      pairingStartedAt = deps.now();
      pairingWaited = 0;
    } else {
      finishApply();
    }
  }

  // While the apply's answer is missing (P5-35), and after an apply that failed once it was sent:
  // a status that names another apply than the one before names this one, and stands for the
  // answer. A status read later than APPLY_CONFIRM_MS after the send that still names the earlier
  // one means the apply was not made; it fails, and a later status may still name it.
  function confirmApply(current: BoxStatus | null): void {
    if (current === null || applySentAt === null || step !== "apply") {
      return;
    }
    const seen = current.lastApply;
    if (seen !== undefined && seen.at !== lastApplyBefore) {
      applied(seen);
      return;
    }
    if (applyPhase === "reconnecting" && deps.now() - applySentAt > APPLY_CONFIRM_MS) {
      applyPhase = "failed";
      fail(
        new BoxActionError(
          "not_applied",
          `the box answers again but names no apply sent ${String(Math.round((deps.now() - applySentAt) / 1000))} s ago`,
        ),
      );
    }
  }

  async function pair(): Promise<void> {
    pairError = null;
    busy = true;
    try {
      pairResult = await deps.box.pair(pairing.url, pairing.code);
    } catch (failure) {
      pairError = translateBoxError(failure);
    } finally {
      busy = false;
    }
  }

  // Whether the box has switched. The switch drops every setup session and moves the box to
  // HTTPS, so the status seldom says it itself: without one the public presence route is asked
  // (404 outside setup mode), and a box that had its certificate and no longer answers here has
  // gone to its own name (http://192.168.4.1 redirects there, which a page cannot follow).
  async function hasSwitched(current: BoxStatus | null): Promise<boolean> {
    if (current !== null) {
      return current.mode === "operational";
    }
    const left = await deps.box.leftSetup();
    return left ?? certState(status(), false) === "issued";
  }

  async function tick(): Promise<void> {
    if (switched) {
      return;
    }
    if (stickReadingSince !== null) {
      stickWaited = Math.round((deps.now() - stickReadingSince) / 1000);
    }
    if (!loggedIn) {
      // Before a session the window is the one public fact of a box in setup mode.
      presence = await deps.box.presence();
      await firstStickRead();
      return;
    }
    await firstStickRead();
    if (step === "takeover") {
      if (takeoverPhase === "running") {
        await watchTakeover();
      }
      return;
    }
    const current = await deps.box.refreshStatus();
    if (applyPhase === "reconnecting" || applyPhase === "failed") {
      confirmApply(current);
      return;
    }
    if (applyPhase === "watching") {
      if (await hasSwitched(current)) {
        switched = true;
        deps.box.noteSwitched();
        stop();
      }
      return;
    }
    if (applyPhase !== "pairing" || pairingStarted || pairingStartedAt === null) {
      return;
    }
    const waitedMs = deps.now() - pairingStartedAt;
    pairingWaited = Math.round(waitedMs / 1000);
    if (current?.uplink?.up === true) {
      pairingStarted = true;
      await pair();
      finishApply();
    } else if (waitedMs >= uplinkWaitMs) {
      pairingStarted = true;
      pairError = new BoxActionError(
        "uplink_down",
        `the uplink did not come up within ${String(pairingWaited)} s`,
        null,
        { waitedSeconds: pairingWaited },
      );
      finishApply();
    }
  }

  async function apply(): Promise<void> {
    if (step === "passwords" && !canProceed()) {
      return;
    }
    step = "apply";
    busy = true;
    error = null;
    applyResult = null;
    applySentAt = null;
    try {
      applyPhase = "saving";
      // The box gets the backup key's public half and nothing else of it.
      const key = await ensureBackupKey();
      await deps.box.putConfig({ ...toBoxConfig(drafts), backups: { recipient: key.recipient } });
      setCards(cards());
      applyPhase = "applying";
      // The apply the box reports now, so that a status naming another one names this one.
      lastApplyBefore = ((await deps.box.refreshStatus()) ?? status())?.lastApply?.at ?? null;
      applySentAt = deps.now();
      let result: ApplyResult;
      try {
        result = await deps.box.apply();
      } catch (failure) {
        const translated = translateBoxError(failure);
        if (translated.code !== "offline") {
          throw translated;
        }
        // No answer (P5-35): the agent restarts the box's wifi during the apply, the device
        // leaves the setup wifi, and the answer is lost on the way — or the request's 10 s ran
        // out while the hub waits up to 30 s for the agent. The apply may well have been made:
        // the status says so once the box answers again (tick → confirmApply).
        applyPhase = "reconnecting";
        return;
      }
      applied(result);
    } catch (failure) {
      applyPhase = "failed";
      fail(failure);
    } finally {
      busy = false;
    }
  }

  async function retryPairing(): Promise<void> {
    if (pairing.code === "" || busy) {
      return;
    }
    await pair();
  }

  return {
    step: () => step,
    stepNumber: () => {
      if (step === "apply" || step === "done") {
        return WIZARD_STEPS.length;
      }
      const index = WIZARD_STEPS.indexOf(step);
      return index === -1 ? null : index + 1;
    },
    drafts,
    pairing,
    domain: () => domain,
    status,
    presenceOpen,
    canLogin: () => !busy && !loggedIn && presenceOpen() === true,
    loggedIn: () => loggedIn,
    busy: () => busy,
    error: () => error,
    faults: () => faultsOf(step),
    canProceed,
    wifiScan: () => status()?.uplink?.scan ?? [],
    noWifiAdapter: () => status()?.uplink?.wifiAdapter === false,
    boxNameProvisional: () => pairResult === null,
    applyPhase: () => applyPhase,
    applyResult: () => applyResult,
    pairResult: () => pairResult,
    pairError: () => pairError,
    pairingWaitedSeconds: () => pairingWaited,
    pairingWaitSeconds: () => Math.round(uplinkWaitMs / 1000),
    // A box switches only with its certificate in place.
    certState: () => (switched ? "issued" : certState(status(), drafts.certProvider === "manual")),
    pendingChallenge: () => (switched ? null : (status()?.cert?.pendingChallenge ?? null)),
    uplinkUp: () => status()?.uplink?.up === true,
    modeSwitched: () => switched,
    resumed: () => resumed,
    setUpAgain,
    boxUrl: () => boxUrl(drafts.boxName, domain),
    cards,
    backupKey: () => backupKey,
    takeover: {
      phase: () => takeoverPhase,
      offer: () => takeoverOffer,
      copy: () => takeoverCopy,
      error: () => takeoverError,
      message: () => takeoverMessage,
      boxUrl: () => (takeoverCopy === null ? "" : boxUrl(takeoverCopy.boxName, domain)),
      open: openTakeover,
      reload: loadOffer,
      choose: (copy) => {
        if (takeoverPhase === "choosing") {
          takeoverCopy = copy;
          takeoverError = null;
        }
      },
      submit: submitTakeover,
      cancel: () => {
        if (
          takeoverPhase === "choosing" ||
          takeoverPhase === "loading" ||
          takeoverPhase === "failed"
        ) {
          step = "welcome";
          takeoverError = null;
        }
      },
    },
    stick,
    readStick,
    start,
    stop,
    login,
    next,
    back,
    generatePassphrase: () => {
      drafts.passphrase = generateSecret(random);
    },
    generatePasswords: () => {
      drafts.staffPassword = generateSecret(random);
      drafts.adminPassword = generateSecret(random);
    },
    apply,
    retryPairing,
  };
}
