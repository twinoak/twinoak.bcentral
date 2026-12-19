// Getting in (P4-06; docs/security.md, contract/sync-protocol.md "Authorization"): the state
// of this browser towards the hubs it knows, as rune state the login gate reads. A browser
// that is not enrolled sees the enrol card; an enrolled one logs in by challenge-response —
// the hub's nonce signed with the device key (lib/deviceKey.ts) — and types the staff
// password only when the hub asks for it (401 password_required: first contact with that hub,
// or an expired session). Login is per hub origin; a fallback hub that has never seen this
// device asks for the password once, one that does not know the device at all answers 403
// device_not_enrolled and the enrol card says so for that hub.
//
// A factory over an injected client, store and clock so the tests run against hubs in memory;
// sync/index.ts builds the app's.

import { createDeviceKey, loadDeviceKey, loginMessage, type DeviceKey } from "../lib/deviceKey.ts";
import type { JournalStore } from "../store/journalStore.ts";
import { HubRequestError, HubUnreachableError, type HubClient } from "./hubClient.ts";
import type { HubLink, HubRole } from "./hubs.ts";

// The contract's Me.
export interface Me {
  authenticated: boolean;
  role?: "staff" | "admin" | "hub";
  associationId?: string;
  deviceId?: string;
  deviceName?: string;
  hubId: string;
  hubRole: HubRole;
  mode: "setup" | "operational";
  appVersion: string;
  hasRadio: boolean;
  // The hub's own clock trust (P4-15): ntp while its chrony has a synchronised source.
  clockTrust: "ntp" | "unknown";
  hubs: HubLink[];
  sessionExpiresAt?: string;
}

// What the gate shows:
//   starting   nothing known yet
//   loggedIn   a session on the own origin (the fallback hubs' sessions are made as needed)
//   enrol      this browser is not a device on `hub()` — the enrol card
//   password   `hub()` wants the staff password — the password card
//   offline    no hub answers and this browser is enrolled: the cached journal, records allowed
//   setup      the own origin is a box in setup mode: the portal only
export type AuthPhase = "starting" | "loggedIn" | "enrol" | "password" | "offline" | "setup";

// Why the card is shown, or what the last attempt said.
export type AuthReason =
  | "not_enrolled_here"
  | "revoked"
  | "session_expired"
  | "bad_code"
  | "code_gone"
  | "paused"
  | "locked_out"
  | "bad_password"
  | "bad_signature"
  | "stale_time"
  | "unreachable"
  | "other";

// What ensureSession() tells the sync client about one hub.
export type SessionOutcome = "ok" | "password" | "enrol" | "unreachable" | "setup";

export interface AuthDeps {
  // The origin the app was loaded from: the primary hub, the one the device key belongs to.
  origin: string;
  client: (origin: string) => HubClient;
  store: () => Promise<JournalStore>;
  deviceId: () => string;
  // The origin the stored device id was enrolled on (settings.enrolledOn), for the re-enrolment
  // rule below; absent, the own origin.
  enrolledOn?: () => string | null;
  // The name the stored device id was enrolled under (settings.deviceName), for the enrol
  // card's "this browser is now a new device" (P5-16); absent, no name.
  deviceName?: () => string;
  setEnrolled: (deviceId: string, origin: string, deviceName: string) => void;
  now: () => number;
  // The announced hub list, remembered across starts (so the list is there when the own
  // origin is not). Plain strings in, plain strings out.
  readHubs: () => string | null;
  writeHubs: (json: string) => void;
  // Called when one of the cards let this browser in on `origin` (P5-01): an enrolment with a
  // code, with the admin password, a re-enrolment under a kept id, a login with the password.
  // The app runs a sync round here, so the journal is live without a page load.
  onLoggedIn?: (origin: string) => void;
  subtle?: SubtleCrypto;
}

export interface Invitation {
  code: string;
  expiresAt: string;
  // The device the code was minted for (P5-10): whoever enrols with it becomes that device.
  forDeviceId?: string;
}

// An enrolment that gave this browser another device id than the one it held (P5-16, P5-10's
// follow-up): its code was for nobody, or the hub did not know the old id. The browser is a new
// device under `name`; the old one, `previousName`, is still in the devices list.
export interface NewDeviceNotice {
  previousId: string;
  previousName: string;
  id: string;
  name: string;
}

export interface Auth {
  phase(): AuthPhase;
  // The hub the card is about (the own origin unless a fallback hub asked).
  hub(): string;
  reason(): AuthReason | null;
  // Seconds until a paused or locked-out hub takes the next try; null otherwise.
  retryAfterSeconds(): number | null;
  // /auth/me of a hub this browser has a session on, or null.
  me(origin: string): Me | null;
  // The hubs the own origin announced, in priority order; cached across starts.
  announcedHubs(): HubLink[];
  // Whether a hub owns a radio, as its /auth/me said; null before it answered.
  hasRadio(origin: string): boolean | null;
  start(): Promise<SessionOutcome>;
  // A session on `origin`, made by challenge-response when there is none. Sets the card's
  // state when the hub wants the password or does not know the device.
  ensureSession(origin: string): Promise<SessionOutcome>;
  // The enrol card's one action: a new key pair when this browser has none, then
  // POST /auth/enroll; true when enrolled and logged in.
  enrol(code: string, deviceName: string): Promise<boolean>;
  // The bootstrap when every enrolled device is gone (P4-10, docs/security.md "Enrol this
  // device"): the same enrolment with the admin password instead of a code; audited as
  // enrolled by admin. True when enrolled and logged in.
  enrolWithAdminPassword(adminPassword: string, deviceName: string): Promise<boolean>;
  // The wizard's login on a box in setup mode (the admin card's setup passphrase, accepted while
  // the presence window is open): sets the setup cookie. Throws the hub's refusal. The wizard
  // enrols no device (P4-18): the first device comes in with enrolWithAdminPassword on the
  // box's HTTPS address.
  setupLogin(setupPassword: string): Promise<Me>;
  // Whether this browser still holds a live setup session on the own origin (P5-35: a reload of
  // the wizard): GET /auth/me on a box in setup mode says `authenticated` for one. False on any
  // other answer, and when the box does not answer.
  hasSetupSession(): Promise<boolean>;
  // The password card's one action, for hub(); true when logged in.
  loginWithPassword(password: string): Promise<boolean>;
  // POST /auth/invitations; with `forDeviceId` the code re-enrols that device under its id.
  createInvitation(origin: string, forDeviceId?: string): Promise<Invitation>;
  logout(): Promise<void>;
  // Called when a request answered 401 on `origin`: the session is gone; the next
  // ensureSession makes a new one (or shows the card).
  sessionLost(origin: string): void;
  // /auth/me of `origin` read again (P5-16): one request, so the hub list follows a pairing at
  // once. Changes nothing when the hub does not answer or there is no session on it.
  refreshMe(origin: string): Promise<void>;
  // Set by an enrolment that made this browser a new device although it held an id (P5-16):
  // the enrol card stays, in its done state, until the operator has read it.
  newDevice(): NewDeviceNotice | null;
  dismissNewDevice(): void;
}

function isMe(value: unknown): value is Me {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as Me).authenticated === "boolean" &&
    Array.isArray((value as Me).hubs)
  );
}

function parseHubs(json: string | null): HubLink[] {
  if (json === null) {
    return [];
  }
  try {
    const parsed: unknown = JSON.parse(json);
    return Array.isArray(parsed)
      ? parsed.filter(
          (link): link is HubLink =>
            typeof link === "object" &&
            link !== null &&
            typeof (link as HubLink).url === "string" &&
            typeof (link as HubLink).role === "string",
        )
      : [];
  } catch {
    return [];
  }
}

function retryAfter(error: HubRequestError): number | null {
  const seconds = error.details["retryAfterSeconds"];
  return typeof seconds === "number" ? seconds : null;
}

export function createAuth(deps: AuthDeps): Auth {
  let phase: AuthPhase = $state("starting");
  let hub: string = $state(deps.origin);
  let reason: AuthReason | null = $state(null);
  let retrySeconds: number | null = $state(null);
  let hubs: HubLink[] = $state.raw(parseHubs(deps.readHubs()));
  const sessions = new Map<string, Me>();
  let sessionsVersion = $state(0);
  let newDevice: NewDeviceNotice | null = $state.raw(null);

  function show(
    next: AuthPhase,
    origin: string,
    why: AuthReason | null,
    seconds: number | null = null,
  ) {
    phase = next;
    hub = origin;
    reason = why;
    retrySeconds = seconds;
  }

  function remember(origin: string, me: Me) {
    sessions.set(origin, me);
    sessionsVersion += 1;
    if (origin === deps.origin && me.hubs.length > 0) {
      hubs = me.hubs;
      deps.writeHubs(JSON.stringify(me.hubs));
    }
  }

  // The one way out of a card (P5-01): the gate opens and the app is told, once, whichever
  // card it was — the code, the admin password, a re-enrolment under a kept id, the staff
  // password. ensureSession's own "logged in" is not this: the sync client asked for it and is
  // already in its round.
  function entered(origin: string) {
    show("loggedIn", origin, null);
    deps.onLoggedIn?.(origin);
  }

  function forget(origin: string) {
    sessions.delete(origin);
    sessionsVersion += 1;
  }

  async function key(): Promise<DeviceKey | null> {
    return await loadDeviceKey(await deps.store(), deps.subtle);
  }

  // The challenge-response login on one hub, with or without the password. Returns the Me,
  // or the outcome the card needs.
  async function login(origin: string, password: string | null): Promise<Me | SessionOutcome> {
    const deviceKey = await key();
    if (deviceKey === null || deps.deviceId() === "") {
      show("enrol", origin, origin === deps.origin ? null : "not_enrolled_here");
      return "enrol";
    }
    const client = deps.client(origin);
    try {
      const challenge = (await client.get("/auth/challenge")) as { nonce: string };
      const unixTime = Math.floor(deps.now() / 1000);
      const signature = await deviceKey.sign(loginMessage(challenge.nonce, origin, unixTime));
      const body: Record<string, unknown> = {
        deviceId: deps.deviceId(),
        unixTime,
        signature,
        nonce: challenge.nonce,
      };
      if (password !== null) {
        body["password"] = password;
      }
      const me = await client.post("/auth/login", body);
      if (!isMe(me)) {
        throw new HubUnreachableError("the login did not answer with Me");
      }
      remember(origin, me);
      return me;
    } catch (error) {
      if (error instanceof HubUnreachableError) {
        return "unreachable";
      }
      if (!(error instanceof HubRequestError)) {
        throw error;
      }
      switch (error.code) {
        case "password_required":
          show("password", origin, password === null ? null : "other");
          return "password";
        case "bad_password":
          show("password", origin, "bad_password");
          return "password";
        case "locked_out":
        case "rate_limited":
          show("password", origin, "locked_out", retryAfter(error));
          return "password";
        case "device_not_enrolled":
          show("enrol", origin, "not_enrolled_here");
          return "enrol";
        case "device_revoked":
          show("enrol", origin, "revoked");
          return "enrol";
        case "bad_signature":
          // The hub knows another key under this id: this browser is not that device.
          show("enrol", origin, "bad_signature");
          return "enrol";
        case "stale_time":
          show("password", origin, "stale_time");
          return "password";
        default:
          show("password", origin, "other");
          return "password";
      }
    }
  }

  async function ensureSession(origin: string): Promise<SessionOutcome> {
    const client = deps.client(origin);
    let me: unknown;
    try {
      me = await client.get("/auth/me");
    } catch (error) {
      if (error instanceof HubUnreachableError || error instanceof HubRequestError) {
        if (origin === deps.origin && phase !== "loggedIn") {
          // No hub at the own origin (or none that answers): an enrolled browser works on
          // its cache, a browser without a key can only wait for the box.
          show(deps.deviceId() === "" ? "enrol" : "offline", origin, "unreachable");
        }
        return "unreachable";
      }
      throw error;
    }
    if (!isMe(me)) {
      if (origin === deps.origin && phase !== "loggedIn") {
        show(deps.deviceId() === "" ? "enrol" : "offline", origin, "unreachable");
      }
      return "unreachable";
    }
    if (me.mode === "setup") {
      if (origin === deps.origin) {
        show("setup", origin, null);
      }
      return "setup";
    }
    if (me.authenticated) {
      remember(origin, me);
      if (origin === deps.origin) {
        show("loggedIn", origin, null);
      }
      return "ok";
    }
    // Without a session the hub lists itself alone (the peers are tenant data); the cached
    // list from the last session stays.
    const outcome = await login(origin, null);
    if (typeof outcome === "string") {
      return outcome;
    }
    if (origin === deps.origin) {
      show("loggedIn", origin, null);
    }
    return "ok";
  }

  async function start(): Promise<SessionOutcome> {
    return await ensureSession(deps.origin);
  }

  async function refreshMe(origin: string): Promise<void> {
    let me: unknown;
    try {
      me = await deps.client(origin).get("/auth/me");
    } catch (error) {
      if (error instanceof HubUnreachableError || error instanceof HubRequestError) {
        return;
      }
      throw error;
    }
    if (isMe(me) && me.authenticated && me.mode !== "setup") {
      remember(origin, me);
    }
  }

  // POST /auth/enroll with one of the two proofs; the id the hub minted — or kept.
  //
  // Key rotation (P4-16, contract/sync-protocol.md "Signatures"): a browser whose key store was
  // lost (IndexedDB evicted) but whose device id survived in the settings asks the hub to keep
  // the id with its new key, so the entries the old key signed stay this device's and verify
  // against the key the hub moves to `previousKeys`. The hub accepts that for a device it knows
  // in the proof's association; if it does not know the id (another hub, a reset box) the
  // enrolment is done again as a new device. A browser that still holds its key enrols with it
  // (the id the hub minted is for this key); a browser with no id and no key gets both.
  //
  // A code keeps an id only for the device it was minted for (P5-10): "Let someone in" with
  // "for this device" picked. A code made for nobody answers `code_not_for_device` to the claim
  // and is not spent; the enrolment is done again without the claim, and the hub decides — a
  // new device, or the device the code names.
  async function postEnrol(
    origin: string,
    proof: Record<string, unknown>,
    deviceName: string,
  ): Promise<string> {
    const store = await deps.store();
    const existing = await loadDeviceKey(store, deps.subtle);
    const heldId = deps.deviceId();
    const heldName = deps.deviceName?.() ?? "";
    const enrolledOn = deps.enrolledOn?.() ?? origin;
    const keepId = existing === null && heldId !== "" && enrolledOn === origin ? heldId : null;
    const deviceKey = existing ?? (await createDeviceKey(store, deps.subtle));
    const body: Record<string, unknown> = { ...proof, deviceName, publicKey: deviceKey.publicKey };
    const client = deps.client(origin);
    let answer: { deviceId: string; role: string; associationId: string };
    try {
      answer = (await client.post(
        "/auth/enroll",
        keepId === null ? body : { ...body, deviceId: keepId },
      )) as typeof answer;
    } catch (error) {
      if (
        keepId === null ||
        !(error instanceof HubRequestError) ||
        (error.code !== "device_not_enrolled" && error.code !== "code_not_for_device")
      ) {
        throw error;
      }
      // The hub does not know the old id, or the code does not keep it: the hub decides.
      answer = (await client.post("/auth/enroll", body)) as typeof answer;
    }
    deps.setEnrolled(answer.deviceId, origin, deviceName);
    // Another id than the one this browser held (P5-16): it is a new device now, and the card
    // says so with both names; the old device is still in the list.
    newDevice =
      heldId !== "" && answer.deviceId !== heldId
        ? { previousId: heldId, previousName: heldName, id: answer.deviceId, name: deviceName }
        : null;
    return answer.deviceId;
  }

  async function enrol(code: string, deviceName: string): Promise<boolean> {
    return await enrolWith(hub, { code }, deviceName);
  }

  async function enrolWithAdminPassword(adminPassword: string, deviceName: string) {
    return await enrolWith(hub, { adminPassword }, deviceName);
  }

  async function enrolWith(
    origin: string,
    proof: Record<string, unknown>,
    deviceName: string,
  ): Promise<boolean> {
    const client = deps.client(origin);
    try {
      await postEnrol(origin, proof, deviceName);
      // The enrolment set the session cookie; /auth/me says so.
      const me = await client.get("/auth/me");
      if (isMe(me) && me.authenticated) {
        remember(origin, me);
      }
      entered(origin);
      return true;
    } catch (error) {
      if (error instanceof HubUnreachableError) {
        show("enrol", origin, "unreachable");
        return false;
      }
      if (!(error instanceof HubRequestError)) {
        throw error;
      }
      switch (error.code) {
        case "bad_code":
          show("enrol", origin, "bad_code");
          return false;
        case "bad_password":
          show("enrol", origin, "bad_password");
          return false;
        case "code_used":
        case "code_expired":
          show("enrol", origin, "code_gone");
          return false;
        case "invitations_paused":
          show("enrol", origin, "paused", retryAfter(error));
          return false;
        case "locked_out":
        case "rate_limited":
          show("enrol", origin, "locked_out", retryAfter(error));
          return false;
        case "device_revoked":
          // A re-enrolment of a device the hub revoked (P4-16): it stays revoked.
          show("enrol", origin, "revoked");
          return false;
        default:
          show("enrol", origin, "other");
          return false;
      }
    }
  }

  async function setupLogin(setupPassword: string): Promise<Me> {
    const me = await deps.client(deps.origin).post("/auth/login", { setupPassword });
    if (!isMe(me)) {
      throw new HubUnreachableError("the setup login did not answer with Me");
    }
    return me;
  }

  async function hasSetupSession(): Promise<boolean> {
    try {
      const me = await deps.client(deps.origin).get("/auth/me", { redirect: "manual" });
      return isMe(me) && me.mode === "setup" && me.authenticated;
    } catch {
      return false;
    }
  }

  async function loginWithPassword(password: string): Promise<boolean> {
    const origin = hub;
    const outcome = await login(origin, password);
    if (typeof outcome === "string") {
      if (outcome === "unreachable") {
        show("password", origin, "unreachable");
      }
      return false;
    }
    entered(origin);
    return true;
  }

  async function createInvitation(origin: string, forDeviceId?: string): Promise<Invitation> {
    const client = deps.client(origin);
    const answer = (await (forDeviceId === undefined
      ? client.post("/auth/invitations")
      : client.post("/auth/invitations", { forDeviceId }))) as Invitation;
    return {
      code: answer.code,
      expiresAt: answer.expiresAt,
      ...(answer.forDeviceId !== undefined ? { forDeviceId: answer.forDeviceId } : {}),
    };
  }

  async function logout(): Promise<void> {
    for (const origin of [...sessions.keys()]) {
      try {
        await deps.client(origin).post("/auth/logout");
      } catch {
        // A hub that is away keeps a session that expires by itself.
      }
      forget(origin);
    }
    show("password", deps.origin, "session_expired");
  }

  function sessionLost(origin: string) {
    forget(origin);
    if (origin === deps.origin && phase === "loggedIn") {
      show("password", origin, "session_expired");
    }
  }

  return {
    phase: () => phase,
    hub: () => hub,
    reason: () => reason,
    retryAfterSeconds: () => retrySeconds,
    me: (origin) => {
      void sessionsVersion;
      return sessions.get(origin) ?? null;
    },
    announcedHubs: () => hubs,
    hasRadio: (origin) => {
      void sessionsVersion;
      return sessions.get(origin)?.hasRadio ?? null;
    },
    start,
    ensureSession,
    enrol,
    enrolWithAdminPassword,
    setupLogin,
    hasSetupSession,
    loginWithPassword,
    createInvitation,
    logout,
    sessionLost,
    refreshMe,
    newDevice: () => newDevice,
    dismissNewDevice: () => {
      newDevice = null;
    },
  };
}
