// One hub over HTTP (P4-06): fetch with the session cookie, the CSRF header on every
// state-changing call, the contract's 10 s request timeout, and the one error body turned into
// one of two errors — the hub answered (a 4xx, `HubRequestError` with the contract's code), or
// the hub did not (a network error, a timeout, a 5xx: `HubUnreachableError`, which is what the
// failover rule counts; contract/sync-protocol.md "Client failover"). `fetch` is injected so
// the sync tests run against hubs in memory.

export const REQUEST_TIMEOUT_MS = 10_000;
export const CSRF_HEADER = "X-BCentral-Request";

export interface HubErrorBody {
  code: string;
  message: string;
  details?: Record<string, unknown>;
}

// The hub answered with 4xx: a fact, not a failure.
export class HubRequestError extends Error {
  readonly status: number;
  readonly code: string;
  readonly details: Record<string, unknown>;
  constructor(status: number, body: HubErrorBody) {
    super(`${status} ${body.code}: ${body.message}`);
    this.name = "HubRequestError";
    this.status = status;
    this.code = body.code;
    this.details = body.details ?? {};
  }
}

// The hub did not answer: a network error, a timeout, a 5xx, or something that is not a hub.
export class HubUnreachableError extends Error {
  override readonly cause: unknown;
  constructor(message: string, cause?: unknown) {
    super(message);
    this.name = "HubUnreachableError";
    this.cause = cause;
  }
}

// The hub's origin answered with a redirect to another address, which was not followed (P5-35):
// a box that has switched to operational mode sends every plain-HTTP request of the setup portal's
// old tab to its HTTPS name with 308 (box/caddy/Caddyfile.operational). A failure to the failover
// rule, as any answer that is not the hub's.
export class HubMovedError extends HubUnreachableError {
  constructor(message: string) {
    super(message);
    this.name = "HubMovedError";
  }
}

export type FetchLike = (input: string, init: RequestInit) => Promise<Response>;

export interface HubClientDeps {
  fetch: FetchLike;
  timeoutMs?: number;
}

export interface RequestOptions {
  keepalive?: boolean;
  // "manual" (P5-35): a redirect is not followed but thrown as HubMovedError — the page's policy
  // (connect-src 'self') would refuse the other origin anyway, and the wizard needs to know.
  redirect?: "manual";
}

export interface HubClient {
  readonly origin: string;
  get(path: string, options?: RequestOptions): Promise<unknown>;
  // `keepalive` (P5-29): the request outlives the page (a push made as the page is hidden).
  post(path: string, body?: unknown, options?: RequestOptions): Promise<unknown>;
  // The portal's two other verbs (P4-10): PUT /box/config, DELETE /admin/devices/{id}.
  put(path: string, body: unknown): Promise<unknown>;
  delete(path: string): Promise<unknown>;
}

function isErrorBody(value: unknown): value is HubErrorBody {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as HubErrorBody).code === "string" &&
    typeof (value as HubErrorBody).message === "string"
  );
}

export function createHubClient(origin: string, deps: HubClientDeps): HubClient {
  const base = origin.replace(/\/+$/, "");
  const timeoutMs = deps.timeoutMs ?? REQUEST_TIMEOUT_MS;

  async function send(
    method: "GET" | "POST" | "PUT" | "DELETE",
    path: string,
    body?: unknown,
    options: RequestOptions = {},
  ): Promise<unknown> {
    const headers: Record<string, string> = { Accept: "application/json" };
    if (method !== "GET") {
      headers[CSRF_HEADER] = "1";
    }
    if (body !== undefined) {
      headers["Content-Type"] = "application/json";
    }
    let response: Response;
    try {
      response = await deps.fetch(base + path, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        credentials: "include",
        signal: AbortSignal.timeout(timeoutMs),
        ...(options.keepalive === true ? { keepalive: true } : {}),
        ...(options.redirect === "manual" ? { redirect: "manual" as const } : {}),
      });
    } catch (error) {
      throw new HubUnreachableError(`${method} ${base}${path}: no answer`, error);
    }
    if (response.type === "opaqueredirect") {
      throw new HubMovedError(`${method} ${base}${path}: redirected elsewhere`);
    }
    if (response.status === 204) {
      return null;
    }
    let text: string;
    try {
      text = await response.text();
    } catch (error) {
      throw new HubUnreachableError(`${method} ${base}${path}: the body did not arrive`, error);
    }
    if (text.trim() === "") {
      // 202 on reboot and factory reset carries no body; anything else without one is not a hub.
      if (response.ok) {
        return null;
      }
      throw new HubUnreachableError(`${method} ${base}${path}: ${response.status} without a body`);
    }
    let parsed: unknown;
    try {
      parsed = JSON.parse(text) as unknown;
    } catch (error) {
      // A hub answers JSON on every route; anything else is not a hub (the Pages host, a
      // captive portal), or a proxy in front of a hub that is down.
      throw new HubUnreachableError(`${method} ${base}${path}: not JSON`, error);
    }
    if (response.ok) {
      return parsed;
    }
    // A 5xx is a failure (the failover rule) — unless the hub itself answered it with one of its
    // codes about something else: 501 not_a_box / not_implemented, 502 peer_unreachable, 503
    // no_radio_here / setup_mode, 504 agent_timeout (P4-10). 500 and 503 store_unavailable stay
    // failures: the hub is not well.
    if (
      response.status >= 500 &&
      (response.status === 500 || !isErrorBody(parsed) || parsed.code === "store_unavailable")
    ) {
      throw new HubUnreachableError(`${method} ${base}${path}: ${response.status}`);
    }
    if (isErrorBody(parsed)) {
      throw new HubRequestError(response.status, parsed);
    }
    throw new HubUnreachableError(`${method} ${base}${path}: ${response.status} without a body`);
  }

  return {
    origin: base,
    get: (path, options) => send("GET", path, undefined, options),
    post: (path, body, options) => send("POST", path, body ?? {}, options),
    put: (path, body) => send("PUT", path, body),
    delete: (path) => send("DELETE", path),
  };
}
