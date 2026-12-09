// A page keeps the Content-Security-Policy it was loaded with (P5-16, docs/open-questions.md
// 4.5): `connect-src` names the hubs that were paired when the hub served the document, so a
// page loaded before the box was paired with the internet hub is refused that hub by its own
// browser, and the failover fails until the page is loaded again. This module says when a
// reload is needed and does it: `#/board` at once and by itself, every other page from a notice
// with a Reload button (no page on which someone can type is reloaded by itself).
//
// Whether the page may talk to a hub is asked of the browser, not guessed: each origin of the
// hub list is probed once per page load with a request that needs no answer, and a request the
// policy stops is reported by the browser as a `securitypolicyviolation` event naming the
// origin. That is right also where a guess would be wrong — a browser let in after the pairing
// has the hub in its policy already, and a browser whose service worker cached the document
// before the pairing does not, however often it is loaded.
//
// For the service worker is the other half: the app's document is in its precache with the
// header it had when it was cached, and that copy is what a reload is served. So before the
// page is reloaded the document is fetched from the hub and put in the cache's place
// (`refreshDocument`). The board reloads only when that worked, and once per refused hub: a
// hub that is away, or a policy that still refuses after the reload, means waiting, not a loop
// — and a board still refused after its reload says so in one line (`stuck`, P5-23).
//
// A factory over injected storage and browser calls, so the tests run without a browser;
// sync/index.ts builds the app's.

export interface HubReloadDeps {
  // The hub origins the client may fail over to (the announced list, without the own origin).
  origins: () => readonly string[];
  // One request to `origin` that needs no answer; the browser reports a refusal by the page's
  // policy through `refused` below.
  probe: (origin: string) => void;
  // The origins the board has already reloaded itself for, across page loads.
  readReloadedFor: () => readonly string[];
  writeReloadedFor: (origins: readonly string[]) => void;
  // Fetches the app's document from the hub into the service worker's cache; true when the
  // cache now holds the hub's current header (or there is no such cache to refresh).
  refreshDocument: () => Promise<boolean>;
  reloadPage: () => void;
}

export interface HubReload {
  // Whether this page must be loaded again before it can reach every hub in the list.
  needed(): boolean;
  // Probes the origins of the list that have not been asked about on this page load.
  check(): void;
  // The browser refused the page a connection to `origin` (a `securitypolicyviolation`).
  refused(origin: string): void;
  // The Reload button: the document is refreshed, then the page is loaded again whether or
  // not that worked (the operator asked; the notice is there again if it did not).
  reload(): Promise<void>;
  // The board's own: the page is loaded again only when the document was refreshed and the
  // board has not already reloaded itself for the same hubs. True when the reload was asked.
  reloadWhenFresh(): Promise<boolean>;
  // The board's one reload is spent and the browser still refuses a hub of the list (P5-23):
  // the board says so in one line instead of waiting silently.
  stuck(): boolean;
}

export function createHubReload(deps: HubReloadDeps): HubReload {
  const asked = new Set<string>();
  let refusedOrigins: readonly string[] = $state.raw([]);
  let working = false;

  // The hubs of the list the page may not talk to.
  function closed(): string[] {
    return deps.origins().filter((origin) => refusedOrigins.includes(origin));
  }

  async function refresh(): Promise<boolean> {
    try {
      return await deps.refreshDocument();
    } catch {
      return false;
    }
  }

  return {
    needed: () => closed().length > 0,
    check: () => {
      for (const origin of deps.origins()) {
        if (!asked.has(origin)) {
          asked.add(origin);
          deps.probe(origin);
        }
      }
    },
    refused: (origin) => {
      if (!refusedOrigins.includes(origin)) {
        refusedOrigins = [...refusedOrigins, origin];
      }
    },
    reload: async () => {
      if (working) {
        return;
      }
      working = true;
      try {
        await refresh();
        deps.writeReloadedFor(closed());
        deps.reloadPage();
      } finally {
        working = false;
      }
    },
    reloadWhenFresh: async () => {
      const reloadedFor = deps.readReloadedFor();
      if (working || closed().every((origin) => reloadedFor.includes(origin))) {
        return false;
      }
      working = true;
      try {
        if (!(await refresh())) {
          return false;
        }
        deps.writeReloadedFor(closed());
        deps.reloadPage();
        return true;
      } finally {
        working = false;
      }
    },
    stuck: () => {
      const refused = closed();
      if (refused.length === 0) {
        return false;
      }
      const reloadedFor = deps.readReloadedFor();
      return refused.every((origin) => reloadedFor.includes(origin));
    },
  };
}

// --- the browser's side ---------------------------------------------------------------------

// The origin a `securitypolicyviolation` of `connect-src` names, or null for any other report.
export function refusedOrigin(event: {
  effectiveDirective: string;
  blockedURI: string;
}): string | null {
  if (event.effectiveDirective !== "connect-src") {
    return null;
  }
  try {
    return new URL(event.blockedURI).origin;
  } catch {
    return null;
  }
}

// The browser's reports, for the life of the page: every connection the policy stops — the
// probe's, or one of the sync client's own — is handed on by its origin.
export function watchPolicy(onRefused: (origin: string) => void): void {
  document.addEventListener("securitypolicyviolation", (event) => {
    const origin = refusedOrigin(event);
    if (origin !== null) {
      onRefused(origin);
    }
  });
}

// The browser's probe: the hub's public identity document, asked for without credentials and
// without reading the answer. The policy stops the request before it leaves; a hub that is
// away is no refusal, and whatever comes back is not looked at.
export function probeOrigin(origin: string): void {
  void fetch(`${origin}/.well-known/bcentral-hub.json`, {
    mode: "no-cors",
    cache: "no-store",
    credentials: "omit",
  }).catch(() => undefined);
}

// The service worker's precache (vite-plugin-pwa / Workbox: `workbox-precache-…`), where the
// app's document lives under `/index.html` with its revision in the query.
const PRECACHE_PREFIX = "workbox-precache";
const DOCUMENT_PATH = "/index.html";

// The browser's refreshDocument: every precached copy of the document is replaced by the one
// the hub serves now, headers and all. A query the precache does not know keeps the service
// worker from answering the fetch itself. With no Cache API, or no precache yet, there is
// nothing to refresh: the reload reads the document from the hub.
export async function refreshCachedDocument(): Promise<boolean> {
  if (typeof caches === "undefined") {
    return true;
  }
  let fresh = true;
  for (const name of await caches.keys()) {
    if (!name.startsWith(PRECACHE_PREFIX)) {
      continue;
    }
    const cache = await caches.open(name);
    for (const request of await cache.keys()) {
      if (new URL(request.url).pathname !== DOCUMENT_PATH) {
        continue;
      }
      const response = await fetch(`${DOCUMENT_PATH}?fresh=${Date.now()}`, {
        cache: "no-store",
        credentials: "same-origin",
      });
      if (!response.ok) {
        fresh = false;
        continue;
      }
      await cache.put(request, response);
    }
  }
  return fresh;
}
