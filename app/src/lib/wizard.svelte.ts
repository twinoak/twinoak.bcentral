// The setup wizard's state machine (P4-10; contract/sync-protocol.md "Box lifecycle"): five
// numbered steps on a box in setup mode — welcome (the button, then the kit label's setup
// password: the hub's 403 presence_required is the one word on the button before a session
// exists, since `/box/status` wants one), association (name and box name), staff wifi (SSID and a generated passphrase),
// uplink (none / wifi / Ethernet / tethering / LTE), passwords (two generated, the pairing
// code and the certificate) — then the apply: the device the wizard runs on is enrolled as the
// association's first, the configuration is saved (PUT /box/config), applied (POST /box/apply,
// the agent's per-item result), the box is paired with the internet hub when a code was typed
// and the uplink is up, and the status is watched for the uplink, the certificate and the
// switch to operational mode. Every rule a field obeys is lib/boxConfig.ts's (the contract's
// patterns); every refusal keeps the hub's code so the screen says one sentence.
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
import type { ApplyResult, BoxStatus, Peer, WifiScanEntry } from "../sync/boxTypes.ts";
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
import { setKitLabel, type KitLabel } from "./kitLabel.svelte.ts";

export type WizardStep =
  "welcome" | "association" | "wifi" | "uplink" | "passwords" | "apply" | "done";

// The five numbered steps, in order.
export const WIZARD_STEPS: readonly WizardStep[] = [
  "welcome",
  "association",
  "wifi",
  "uplink",
  "passwords",
];

//   idle       nothing started
//   enrolling  POST /auth/enroll with the setup session
//   saving     PUT /box/config
//   applying   POST /box/apply, waiting for the agent
//   pairing    the uplink is awaited, then POST /peers/pair
//   watching   done: the status is watched for the uplink, the certificate and the mode
//   failed     a step refused; `error()` says which, Apply again retries from the start
export type ApplyPhase =
  "idle" | "enrolling" | "saving" | "applying" | "pairing" | "watching" | "failed";

export interface WizardDeps {
  auth: Pick<Auth, "setupLogin" | "enrolAsSetup">;
  box: BoxPortal;
  now: () => number;
  // How this device is listed among the association's devices.
  deviceName: string;
  // The browser's time zone, when it is one the contract accepts (lib/boxConfig.ts).
  timezone: string;
  random?: Random;
  // How long the pairing waits for the uplink to come up after the apply (ms), and how often
  // the status is read (setup mode has no stream).
  uplinkWaitMs?: number;
  pollMs?: number;
  // Whether this browser can make a device key: WebCrypto's SubtleCrypto exists in secure
  // contexts only, and a box in setup mode is plain http on 192.168.4.1 — there the wizard
  // cannot enrol the device it runs on, and says so (the admin bootstrap on the new address is
  // the way in). The browser's answer unless a test says otherwise.
  canEnrol?: () => boolean;
}

export function browserCanEnrol(): boolean {
  return typeof crypto !== "undefined" && crypto.subtle !== undefined;
}

export interface PairingDrafts {
  url: string;
  code: string;
}

export interface Wizard {
  step(): WizardStep;
  // 1–5 for the numbered steps; 5 on apply and done.
  stepNumber(): number;
  readonly drafts: ConfigDrafts;
  readonly pairing: PairingDrafts;
  // The hub's domain (`BCENTRAL_DOMAIN`), read from its identity; the default until then.
  domain(): string;
  status(): BoxStatus | null;
  // The presence window as the last status said; null before the status could be read (the
  // contract: `/box/status` wants a session, so before the login the window is unknown and the
  // login's 403 presence_required is what says the button was not pressed).
  presenceOpen(): boolean | null;
  loggedIn(): boolean;
  busy(): boolean;
  error(): BoxActionError | null;
  // The faults of the current step's fields (lib/boxConfig.ts keys).
  faults(): Faults;
  canProceed(): boolean;
  // The networks the agent's scan lists for the uplink step (`uplink.scan`), newest status.
  wifiScan(): WifiScanEntry[];
  // The box name is accepted provisionally: no contract route checks it against the internet
  // hub (the report says so); true until the box is paired.
  boxNameProvisional(): boolean;
  applyPhase(): ApplyPhase;
  applyResult(): ApplyResult | null;
  pairResult(): Peer | null;
  pairError(): BoxActionError | null;
  deviceId(): string | null;
  // True when the enrolment of this device was skipped: no key store on a plain-http origin.
  enrolSkipped(): boolean;
  certState(): CertState;
  uplinkUp(): boolean;
  modeSwitched(): boolean;
  // The address to open after the switch, and the label with everything generated.
  boxUrl(): string;
  label(): KitLabel;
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
  let step: WizardStep = $state("welcome");
  const drafts: ConfigDrafts = $state(emptyDrafts(deps.timezone));
  const pairing: PairingDrafts = $state({ url: "", code: "" });
  let domain = $state(DEFAULT_DOMAIN);
  let loggedIn = $state(false);
  let busy = $state(false);
  let error: BoxActionError | null = $state.raw(null);
  let setupPassword = $state("");
  let applyPhase: ApplyPhase = $state("idle");
  let applyResult: ApplyResult | null = $state.raw(null);
  let pairResult: Peer | null = $state.raw(null);
  let pairError: BoxActionError | null = $state.raw(null);
  let deviceId: string | null = $state(null);
  let enrolSkipped = $state(false);
  let stopPolling: (() => void) | null = null;

  const status = () => deps.box.status();

  function fail(failure: unknown): BoxActionError {
    const translated = translateBoxError(failure);
    error = translated;
    return translated;
  }

  async function start(): Promise<void> {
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
  }

  function stop(): void {
    stopPolling?.();
    stopPolling = null;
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
        return checkUplink(drafts);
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

  function label(): KitLabel {
    return {
      associationName: drafts.associationName,
      boxName: drafts.boxName,
      boxUrl: boxUrl(drafts.boxName, domain),
      ssid: drafts.ssid,
      passphrase: drafts.passphrase === "" ? null : drafts.passphrase,
      setupPassword: setupPassword === "" ? null : setupPassword,
      staffPassword: drafts.staffPassword === "" ? null : drafts.staffPassword,
      adminPassword: drafts.adminPassword === "" ? null : drafts.adminPassword,
    };
  }

  // The pairing waits for the uplink the apply brought up: the poll below pairs on the first
  // status that says `uplink.up`, or gives up at the deadline (no sleep: the timer is the wait).
  let pairingDeadline: number | null = null;
  let pairingStarted = false;

  function finishApply(): void {
    applyPhase = "watching";
    step = "done";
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

  async function tick(): Promise<void> {
    const current = await deps.box.refreshStatus();
    if (applyPhase !== "pairing" || pairingStarted) {
      return;
    }
    if (current?.uplink?.up === true) {
      pairingStarted = true;
      await pair();
      finishApply();
    } else if (pairingDeadline !== null && deps.now() >= pairingDeadline) {
      pairingStarted = true;
      pairError = new BoxActionError("uplink_down", "the uplink did not come up in time");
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
    try {
      applyPhase = "enrolling";
      if (deviceId === null && !(deps.canEnrol ?? browserCanEnrol)()) {
        enrolSkipped = true;
      } else if (deviceId === null) {
        try {
          deviceId = await deps.auth.enrolAsSetup(deps.deviceName);
        } catch (failure) {
          // A second attempt after a failed save: the key is enrolled already.
          if (translateBoxError(failure).code !== "public_key_in_use") {
            throw failure;
          }
        }
      }
      applyPhase = "saving";
      await deps.box.putConfig(toBoxConfig(drafts));
      setKitLabel(label());
      applyPhase = "applying";
      applyResult = await deps.box.apply();
      if (drafts.uplinkKind !== "none" && pairing.code !== "") {
        applyPhase = "pairing";
        pairingStarted = false;
        pairingDeadline = deps.now() + (deps.uplinkWaitMs ?? UPLINK_WAIT_MS);
      } else {
        finishApply();
      }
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
      const index = WIZARD_STEPS.indexOf(step);
      return index === -1 ? WIZARD_STEPS.length : index + 1;
    },
    drafts,
    pairing,
    domain: () => domain,
    status,
    presenceOpen: () => status()?.presence.open ?? null,
    loggedIn: () => loggedIn,
    busy: () => busy,
    error: () => error,
    faults: () => faultsOf(step),
    canProceed,
    wifiScan: () => status()?.uplink?.scan ?? [],
    boxNameProvisional: () => pairResult === null,
    applyPhase: () => applyPhase,
    applyResult: () => applyResult,
    pairResult: () => pairResult,
    pairError: () => pairError,
    deviceId: () => deviceId,
    enrolSkipped: () => enrolSkipped,
    certState: () => certState(status(), drafts.certProvider === "manual"),
    uplinkUp: () => status()?.uplink?.up === true,
    modeSwitched: () => status()?.mode === "operational",
    boxUrl: () => boxUrl(drafts.boxName, domain),
    label,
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
