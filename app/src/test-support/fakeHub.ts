// Hubs in memory for the sync tests (P4-06): each FakeHub speaks the contract's routes the
// client uses — /auth/me, /auth/challenge, /auth/login (the signature verified against the
// enrolled JWK with WebCrypto), /auth/enroll, /auth/invitations, /healthz, /sync/summary,
// /sync/since, /sync/register, /sync/incidents, /sync/entries, /radio/state — over a fetch
// that dispatches by origin and carries a cookie jar per origin like a browser. A hub can be
// made unreachable (every request fails like a network error), can publish events to the fake
// EventSources open on it, and two hubs can run a mocked peer sync (the union of what they
// hold, both ways).

import type { Envelope, Incident, JournalEntry, RegisterEntry } from "../store/types.ts";
import type { FetchLike } from "../sync/hubClient.ts";
import type { HubLink, HubRole } from "../sync/hubs.ts";
import type { RadioState } from "../sync/radioTypes.ts";
import type { StreamLike } from "../sync/syncClient.svelte.ts";

export interface FakeDevice {
  deviceId: string;
  publicKey: JsonWebKey;
  role: "staff" | "admin";
  revoked: boolean;
}

interface Request {
  method: string;
  path: string;
  body: unknown;
}

export interface FakeHubOptions {
  origin: string;
  role: HubRole;
  name: string;
  hubId: string;
  hasRadio?: boolean;
  staffPassword?: string;
}

export const STAFF_PASSWORD = "stab-kaffe-lygte-9-nord";

export class FakeHub {
  readonly origin: string;
  readonly role: HubRole;
  readonly name: string;
  readonly hubId: string;
  hasRadio: boolean;
  reachable = true;
  mode: "setup" | "operational" = "operational";
  readonly staffPassword: string;
  // The hubs this one announces after itself (the peers).
  peers: HubLink[] = [];
  readonly devices = new Map<string, FakeDevice>();
  // Devices that have logged in with the password once (no password asked again).
  readonly knownDevices = new Set<string>();
  // Session token → deviceId.
  readonly sessions = new Map<string, string>();
  readonly entries = new Map<string, JournalEntry>();
  readonly incidents = new Map<string, Incident>();
  readonly register = new Map<string, RegisterEntry>();
  readonly invitations = new Map<string, { expiresAt: string; used: boolean }>();
  readonly nonces = new Set<string>();
  readonly requests: Request[] = [];
  readonly streams = new Set<FakeEventSource>();
  readonly events: { seq: number; event: string; data: unknown }[] = [];
  eventSeq = 0;
  radioState: RadioState | null = null;
  // The clock the hub stamps its answers with; the tests move it.
  now: () => number = () => Date.now();
  private counter = 0;

  constructor(options: FakeHubOptions) {
    this.origin = options.origin;
    this.role = options.role;
    this.name = options.name;
    this.hubId = options.hubId;
    this.hasRadio = options.hasRadio ?? options.role === "box";
    this.staffPassword = options.staffPassword ?? STAFF_PASSWORD;
  }

  // --- what a test does to a hub ---------------------------------------------------------

  // The hub holds an entry of its own (a radio fact) and tells its clients.
  hold(entry: JournalEntry, publish = true): void {
    this.entries.set(entry.id, entry);
    if (publish) {
      this.publish("entry", entry);
    }
  }

  holdRegister(entry: RegisterEntry, publish = true): void {
    const held = this.register.get(entry.id);
    if (held === undefined || Date.parse(entry.updatedAt) > Date.parse(held.updatedAt)) {
      this.register.set(entry.id, entry);
      if (publish) {
        this.publish("register", entry);
      }
    }
  }

  holdIncident(incident: Incident, publish = true): void {
    const held = this.incidents.get(incident.id);
    if (held === undefined || Date.parse(incident.updatedAt) > Date.parse(held.updatedAt)) {
      this.incidents.set(incident.id, incident);
      if (publish) {
        this.publish("incident", incident);
      }
    }
  }

  publish(event: string, data: unknown): number {
    this.eventSeq += 1;
    const seq = this.eventSeq;
    this.events.push({ seq, event, data });
    for (const stream of [...this.streams]) {
      stream.deliver(seq, event, data);
    }
    return seq;
  }

  heartbeat(): void {
    for (const stream of [...this.streams]) {
      stream.deliver(this.eventSeq, "heartbeat", { at: new Date(this.now()).toISOString() });
    }
  }

  // Every stream on this hub closes (the hub restarted, the network dropped).
  dropStreams(): void {
    for (const stream of [...this.streams]) {
      stream.fail();
    }
  }

  enrolDevice(device: FakeDevice): void {
    this.devices.set(device.deviceId, device);
  }

  mintInvitation(code: string, expiresAt: string): void {
    this.invitations.set(code, { expiresAt, used: false });
  }

  // The peer round (contract/sync-protocol.md "One round between hubs"), mocked: the union of
  // the two hubs' entries, incidents, register and devices, both ways.
  static peerSync(a: FakeHub, b: FakeHub): void {
    for (const [from, to] of [
      [a, b],
      [b, a],
    ] as const) {
      for (const entry of from.entries.values()) {
        if (!to.entries.has(entry.id)) {
          to.hold(entry);
        }
      }
      for (const incident of from.incidents.values()) {
        to.holdIncident(incident);
      }
      for (const entry of from.register.values()) {
        to.holdRegister(entry);
      }
      for (const device of from.devices.values()) {
        if (!to.devices.has(device.deviceId)) {
          to.devices.set(device.deviceId, device);
        }
      }
    }
  }

  requestsTo(path: string): Request[] {
    return this.requests.filter(
      (request) => request.path === path || request.path.startsWith(path + "?"),
    );
  }

  paths(): string[] {
    return this.requests.map((request) => `${request.method} ${request.path.split("?")[0]}`);
  }

  // --- the routes ------------------------------------------------------------------------

  private summary() {
    const marks = new Map<string, number>();
    for (const entry of this.entries.values()) {
      marks.set(entry.deviceId, Math.max(marks.get(entry.deviceId) ?? 0, entry.deviceSeq));
    }
    const newest = (items: Iterable<{ updatedAt: string }>) => {
      let latest: string | null = null;
      for (const item of items) {
        if (latest === null || Date.parse(item.updatedAt) > Date.parse(latest)) {
          latest = item.updatedAt;
        }
      }
      return latest;
    };
    return {
      hubId: this.hubId,
      devices: [...marks.entries()].map(([deviceId, maxSeq]) => ({ deviceId, maxSeq })),
      incidentsUpdatedAt: newest(this.incidents.values()),
      registerUpdatedAt: newest(this.register.values()),
      devicesUpdatedAt: null,
      eventSeq: this.eventSeq,
    };
  }

  private me(deviceId: string | null) {
    const self: HubLink = { url: this.origin, role: this.role, name: this.name, hubId: this.hubId };
    const device = deviceId === null ? undefined : this.devices.get(deviceId);
    const me: Record<string, unknown> = {
      authenticated: device !== undefined,
      hubId: this.hubId,
      hubRole: this.role,
      mode: this.mode,
      appVersion: "test",
      hasRadio: this.hasRadio,
      hubs: device === undefined ? [self] : [self, ...this.peers],
    };
    if (device !== undefined) {
      me["role"] = device.role;
      me["deviceId"] = device.deviceId;
      me["deviceName"] = "test device";
      me["associationId"] = "01JEJ00000000000000000GVF1";
    }
    return me;
  }

  private error(status: number, code: string, message: string, details?: Record<string, unknown>) {
    return { status, body: { code, message, ...(details === undefined ? {} : { details }) } };
  }

  async handle(
    method: string,
    url: URL,
    body: unknown,
    cookie: string | null,
  ): Promise<{ status: number; body: unknown; setCookie?: string }> {
    const path = url.pathname;
    this.requests.push({ method, path: path + url.search, body });
    const deviceId = cookie === null ? null : (this.sessions.get(cookie) ?? null);
    const device = deviceId === null ? undefined : this.devices.get(deviceId);

    if (path === "/healthz") {
      return { status: 200, body: { ok: true } };
    }
    if (path === "/auth/me") {
      return { status: 200, body: this.me(deviceId) };
    }
    if (path === "/auth/challenge") {
      const nonce = `n${String(++this.counter).padStart(42, "0")}`;
      this.nonces.add(nonce);
      return {
        status: 200,
        body: { nonce, expiresAt: new Date(this.now() + 60_000).toISOString() },
      };
    }
    if (path === "/auth/enroll" && method === "POST") {
      const request = body as { code?: string; deviceName: string; publicKey: JsonWebKey };
      const invitation =
        request.code === undefined ? undefined : this.invitations.get(request.code);
      if (invitation === undefined) {
        return this.error(403, "bad_code", "Wrong code.");
      }
      if (invitation.used) {
        return this.error(410, "code_used", "This code has been used.");
      }
      if (Date.parse(invitation.expiresAt) <= this.now()) {
        return this.error(410, "code_expired", "This code has expired.");
      }
      invitation.used = true;
      const id = `01JEJ0000000000000000${String(++this.counter).padStart(5, "0")}`
        .slice(0, 26)
        .toUpperCase();
      const minted = id.replace(/[ILOU]/g, "X");
      this.devices.set(minted, {
        deviceId: minted,
        publicKey: request.publicKey,
        role: "staff",
        revoked: false,
      });
      this.knownDevices.add(minted);
      const token = `t${this.counter}`;
      this.sessions.set(token, minted);
      return {
        status: 201,
        body: { deviceId: minted, role: "staff", associationId: "01JEJ00000000000000000GVF1" },
        setCookie: token,
      };
    }
    if (path === "/auth/login" && method === "POST") {
      const request = body as {
        deviceId: string;
        unixTime: number;
        signature: string;
        nonce: string;
        password?: string;
      };
      const known = this.devices.get(request.deviceId);
      if (known === undefined) {
        return this.error(403, "device_not_enrolled", "This device is not enrolled on this hub.");
      }
      if (!this.nonces.delete(request.nonce)) {
        return this.error(401, "bad_nonce", "The nonce is unknown, used or expired.");
      }
      if (
        !(await verify(
          known.publicKey,
          `${request.nonce}|${this.origin}|${request.unixTime}`,
          request.signature,
        ))
      ) {
        return this.error(401, "bad_signature", "The signature does not verify.");
      }
      if (known.revoked) {
        return this.error(403, "device_revoked", "This device has been revoked.");
      }
      if (!this.knownDevices.has(known.deviceId)) {
        if (request.password === undefined) {
          return this.error(401, "password_required", "Send the staff password.");
        }
        if (request.password !== this.staffPassword) {
          return this.error(401, "bad_password", "Wrong password.");
        }
        this.knownDevices.add(known.deviceId);
      }
      const token = `t${++this.counter}`;
      this.sessions.set(token, known.deviceId);
      return { status: 200, body: this.me(known.deviceId), setCookie: token };
    }
    if (path === "/auth/logout" && method === "POST") {
      if (cookie !== null) {
        this.sessions.delete(cookie);
      }
      return { status: 204, body: null };
    }

    // Everything below needs a session.
    if (device === undefined) {
      return this.error(401, "session_required", "Log in.");
    }
    if (path === "/auth/invitations" && method === "POST") {
      const code = String(100000 + (++this.counter % 900000));
      const expiresAt = new Date(this.now() + 5 * 60_000).toISOString();
      this.invitations.set(code, { expiresAt, used: false });
      return { status: 201, body: { code, expiresAt, role: "staff" } };
    }
    if (path === "/sync/summary") {
      return { status: 200, body: this.summary() };
    }
    if (path === "/sync/since") {
      const wanted = url.searchParams.get("device") ?? "";
      const seq = Number(url.searchParams.get("seq") ?? "0");
      const limit = Number(url.searchParams.get("limit") ?? "500");
      const all = [...this.entries.values()]
        .filter((entry) => entry.deviceId === wanted)
        .sort((a, b) => a.deviceSeq - b.deviceSeq);
      if (all.length === 0) {
        return this.error(404, "not_found", "No such device.");
      }
      const above = all.filter((entry) => entry.deviceSeq > seq);
      const page = above.slice(0, limit);
      const last = page[page.length - 1];
      return {
        status: 200,
        body: {
          hubId: this.hubId,
          deviceId: wanted,
          entries: page,
          nextSeq: above.length > page.length && last !== undefined ? last.deviceSeq : null,
        },
      };
    }
    if (path === "/sync/register" || path === "/sync/incidents") {
      const since = url.searchParams.get("since");
      const field = path === "/sync/register" ? "register" : "incidents";
      const source: Iterable<{ updatedAt: string; id: string }> =
        field === "register" ? this.register.values() : this.incidents.values();
      const items = [...source]
        .filter((item) => since === null || Date.parse(item.updatedAt) > Date.parse(since))
        .sort(
          (a, b) => Date.parse(a.updatedAt) - Date.parse(b.updatedAt) || (a.id < b.id ? -1 : 1),
        );
      return { status: 200, body: { [field]: items, next: null } };
    }
    if (path === "/sync/entries" && method === "POST") {
      const envelope = body as Envelope;
      let accepted = 0;
      let known = 0;
      const rejected: { id: string; kind: string; reason: string }[] = [];
      for (const entry of envelope.entries) {
        if (entry.deviceId !== device.deviceId) {
          rejected.push({ id: entry.id, kind: "entry", reason: "not_your_device" });
          continue;
        }
        if (
          entry.type === "message_in" ||
          (entry.type === "status_change" &&
            ["sent", "delivered", "given_up"].includes(entry.newStatus ?? ""))
        ) {
          rejected.push({ id: entry.id, kind: "entry", reason: "hub_only" });
          continue;
        }
        if (this.entries.has(entry.id)) {
          known += 1;
          continue;
        }
        this.hold(entry);
        accepted += 1;
      }
      for (const incident of envelope.incidents) {
        const held = this.incidents.get(incident.id);
        if (held !== undefined && Date.parse(held.updatedAt) >= Date.parse(incident.updatedAt)) {
          known += 1;
        } else {
          this.holdIncident(incident);
          accepted += 1;
        }
      }
      for (const entry of envelope.register) {
        const held = this.register.get(entry.id);
        if (held !== undefined && Date.parse(held.updatedAt) >= Date.parse(entry.updatedAt)) {
          known += 1;
        } else {
          this.holdRegister(entry);
          accepted += 1;
        }
      }
      return { status: 200, body: { accepted, known, rejected } };
    }
    if (path === "/radio/state") {
      if (!this.hasRadio) {
        const box = this.peers.find((peer) => peer.role === "box");
        return this.error(503, "no_radio_here", "This hub has no radio.", {
          ...(box === undefined ? {} : { radioHubUrl: box.url }),
        });
      }
      return { status: 200, body: this.radioState };
    }
    return this.error(404, "not_found", `no route ${method} ${path}`);
  }
}

async function verify(jwk: JsonWebKey, message: string, signature: string): Promise<boolean> {
  try {
    const key = await crypto.subtle.importKey(
      "jwk",
      { ...jwk, ext: true },
      { name: "ECDSA", namedCurve: "P-256" },
      true,
      ["verify"],
    );
    const padded =
      signature.replace(/-/g, "+").replace(/_/g, "/") +
      "=".repeat((4 - (signature.length % 4)) % 4);
    const binary = atob(padded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
      bytes[i] = binary.charCodeAt(i);
    }
    return await crypto.subtle.verify(
      { name: "ECDSA", hash: "SHA-256" },
      key,
      bytes,
      new TextEncoder().encode(message),
    );
  } catch {
    return false;
  }
}

// The browser: its cookie jar per origin, and the fetch the client gets.
export class FakeBrowser {
  readonly jars = new Map<string, string>();
  readonly hubs: FakeHub[];
  // Every stream url opened, in order.
  readonly openedStreams: string[] = [];

  constructor(hubs: FakeHub[]) {
    this.hubs = hubs;
  }

  hub(origin: string): FakeHub | undefined {
    return this.hubs.find((hub) => hub.origin === origin);
  }

  fetch(): FetchLike {
    return async (input, init) => {
      const url = new URL(input);
      const hub = this.hub(url.origin);
      if (hub === undefined || !hub.reachable) {
        throw new TypeError("Failed to fetch");
      }
      const method = init.method ?? "GET";
      const body = typeof init.body === "string" ? (JSON.parse(init.body) as unknown) : undefined;
      const cookie = init.credentials === "include" ? (this.jars.get(hub.origin) ?? null) : null;
      const answer = await hub.handle(method, url, body, cookie);
      if (answer.setCookie !== undefined) {
        this.jars.set(hub.origin, answer.setCookie);
      }
      if (answer.status === 204) {
        return new Response(null, { status: 204 });
      }
      return new Response(JSON.stringify(answer.body), {
        status: answer.status,
        headers: { "Content-Type": "application/json" },
      });
    };
  }

  // The EventSource factory: a stream on the hub of the url, with the jar's session.
  openStream(): (url: string) => StreamLike {
    return (url) => {
      this.openedStreams.push(url);
      const parsed = new URL(url);
      const hub = this.hub(parsed.origin);
      const source = new FakeEventSource(url);
      if (hub === undefined || !hub.reachable) {
        queueMicrotask(() => source.fail());
        return source;
      }
      const cookie = this.jars.get(hub.origin);
      if (cookie === undefined || !hub.sessions.has(cookie)) {
        queueMicrotask(() => source.fail());
        return source;
      }
      hub.streams.add(source);
      source.hub = hub;
      // Replay after lastEventId, as the hub does.
      const after = Number(parsed.searchParams.get("lastEventId") ?? "0");
      queueMicrotask(() => {
        for (const event of hub.events) {
          if (event.seq > after) {
            source.deliver(event.seq, event.event, event.data);
          }
        }
      });
      return source;
    };
  }
}

export class FakeEventSource implements StreamLike {
  readonly url: string;
  hub: FakeHub | null = null;
  closed = false;
  onerror: ((event: Event) => void) | null = null;
  private readonly listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();

  constructor(url: string) {
    this.url = url;
  }

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void): void {
    const list = this.listeners.get(type) ?? [];
    list.push(listener);
    this.listeners.set(type, list);
  }

  close(): void {
    this.closed = true;
    this.hub?.streams.delete(this);
  }

  deliver(seq: number, type: string, data: unknown): void {
    if (this.closed) {
      return;
    }
    const event = new MessageEvent<string>(type, {
      data: JSON.stringify(data),
      lastEventId: String(seq),
    });
    for (const listener of this.listeners.get(type) ?? []) {
      listener(event);
    }
  }

  fail(): void {
    if (this.closed) {
      return;
    }
    this.hub?.streams.delete(this);
    this.onerror?.(new Event("error"));
  }
}
