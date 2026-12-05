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

export type FetchLike = (input: string, init: RequestInit) => Promise<Response>;

export interface HubClientDeps {
  fetch: FetchLike;
  timeoutMs?: number;
}

export interface HubClient {
  readonly origin: string;
  get(path: string): Promise<unknown>;
  post(path: string, body?: unknown): Promise<unknown>;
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

  async function send(method: "GET" | "POST", path: string, body?: unknown): Promise<unknown> {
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
      });
    } catch (error) {
      throw new HubUnreachableError(`${method} ${base}${path}: no answer`, error);
    }
    if (response.status >= 500) {
      throw new HubUnreachableError(`${method} ${base}${path}: ${response.status}`);
    }
    if (response.status === 204) {
      return null;
    }
    let parsed: unknown;
    try {
      parsed = await response.json();
    } catch (error) {
      // A hub answers JSON on every route; anything else is not a hub (the Pages host, a
      // captive portal).
      throw new HubUnreachableError(`${method} ${base}${path}: not JSON`, error);
    }
    if (response.ok) {
      return parsed;
    }
    if (isErrorBody(parsed)) {
      throw new HubRequestError(response.status, parsed);
    }
    throw new HubUnreachableError(`${method} ${base}${path}: ${response.status} without a body`);
  }

  return {
    origin: base,
    get: (path) => send("GET", path),
    post: (path, body) => send("POST", path, body ?? {}),
  };
}
