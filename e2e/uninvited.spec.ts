// "The uninvited" (P4-17, docs/threat-model.md): the controls of docs/security.md attacked from a
// browser, against the same stack as the walkthrough (e2e/docker-compose.e2e.yml). Three people
// who should get nowhere: a stranger on the box's wifi who opens the box's URL without a code; a
// device an admin revokes from the portal while it is logged in; and someone who types a
// vouching code after its time is up. The scenario runs before the walkthrough (file order) on a
// fresh stack and leaves it usable: it creates no incident and sends nothing on the radio; it
// enrols an admin of its own on the box and leaves one revoked device in the box's list.
//
// U3 runs on a hub of its own, `short`, with BCENTRAL_INVITATION_LIFETIME_SECONDS=20 (the knob can
// only shorten the contract's five minutes), so the expiry is tested in seconds; the box and the
// internet hub keep the five minutes.
import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import {
  SHORT_URL,
  chipLabel,
  composeLogs,
  contextOptions,
  da,
  deviceIdOf,
  endPolicyWatch,
  enrolAdmin,
  enrolWithCode,
  expectSyncLive,
  dropScreenshotRefusals,
  failOnRefusals,
  mintInvitation,
  prepareContext,
  takeRefusals,
  typeCode,
  watchPolicy,
} from "./support";

// The `short` hub's code lifetime in the stack (docker-compose.e2e.yml).
const SHORT_LIFETIME_SECONDS = 20;
// A well-formed id nobody holds, for the path parameters of the route walk.
const NOBODY = "01JEJ00000000000000000N0B0";
// The routes the contract serves without a session (sync-api.openapi.yaml, the description).
// GET /box/presence (P4-18) answers a box in setup mode only: here, on the operational box, it is
// 404 to everyone, which is what "public" means for it. GET /openapi.json is the contract itself,
// an operation of its own document since P5-02 (the walk below reads it as a stranger).
const PUBLIC_ROUTES = new Set([
  "GET /openapi.json",
  "GET /auth/challenge",
  "POST /auth/enroll",
  "POST /auth/login",
  "GET /auth/me",
  "GET /.well-known/bcentral-hub.json",
  "GET /healthz",
  "GET /version",
  "GET /box/presence",
  // P5-12: a spare box's takeover has no session; outside setup mode both are 404.
  "GET /box/backups/takeover",
  "POST /box/backups/takeover",
]);

test.describe.configure({ mode: "serial" });

let hostContext: BrowserContext;
let strangerContext: BrowserContext;
let victimContext: BrowserContext;
let homeContext: BrowserContext;
let lateContext: BrowserContext;
// The box's admin for this spec, the stranger, the device that gets revoked; on the `short` hub,
// the admin who mints a code and the one who types it too late.
let host: Page;
let stranger: Page;
let victim: Page;
let home: Page;
let late: Page;
const pageErrors: string[] = [];
const timings: string[] = [];

test.beforeAll(async ({ browser }, testInfo) => {
  const options = contextOptions(testInfo);
  hostContext = await browser.newContext(options);
  strangerContext = await browser.newContext(options);
  victimContext = await browser.newContext(options);
  homeContext = await browser.newContext({ ...options, baseURL: SHORT_URL });
  lateContext = await browser.newContext({ ...options, baseURL: SHORT_URL });
  // Each browser enforces the hub's Content-Security-Policy, and a refusal fails the step
  // (P5-23, support.ts).
  for (const [context, name, operator] of [
    [hostContext, "host", "Vært"],
    [strangerContext, "stranger", "Fremmed"],
    [victimContext, "victim", "Mistet"],
    [homeContext, "home", "Hjemme"],
    [lateContext, "late", "Forsinket"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  host = await hostContext.newPage();
  stranger = await strangerContext.newPage();
  victim = await victimContext.newPage();
  home = await homeContext.newPage();
  late = await lateContext.newPage();
  for (const [name, page] of [
    ["host", host],
    ["stranger", stranger],
    ["victim", victim],
    ["home", home],
    ["late", late],
  ] as const) {
    page.on("pageerror", (error) => pageErrors.push(`${name}: ${error.message}`));
  }
});

test.afterEach(async ({}, testInfo) => {
  const unexpected = takeRefusals();
  const failedAlready = testInfo.status !== testInfo.expectedStatus;
  if (!failedAlready && unexpected.length === 0) {
    return;
  }
  for (const [name, page] of [
    ["host", host],
    ["stranger", stranger],
    ["victim", victim],
    ["home", home],
    ["late", late],
  ] as const) {
    const file = testInfo.outputPath(`${name}.png`);
    await page.screenshot({ path: file, fullPage: true });
    await testInfo.attach(`screen ${name}`, { path: file, contentType: "image/png" });
  }
  dropScreenshotRefusals();
  await testInfo.attach("compose logs", { body: composeLogs(), contentType: "text/plain" });
  failOnRefusals(unexpected, failedAlready);
});

test.afterAll(async () => {
  for (const line of timings) {
    console.log(`timing: ${line}`);
  }
  endPolicyWatch();
  await hostContext?.close();
  await strangerContext?.close();
  await victimContext?.close();
  await homeContext?.close();
  await lateContext?.close();
});

test("U1. a browser on the box's URL without a code sees only the enrol card and gets 401 or 404 on every API call", async () => {
  await stranger.goto("/#/journal");
  await expect(stranger.locator("[data-enrol-card]")).toBeVisible();
  // No journal, no compose card, no action: the card is the screen.
  await expect(stranger.locator(".compose-card")).toHaveCount(0);
  await expect(stranger.locator(".timeline .rows > li")).toHaveCount(0);
  await expect(stranger.locator("[data-invitation]")).toHaveCount(0);
  for (const route of ["/#/register", "/#/queue", "/#/handover", "/#/box", "/#/box/status"]) {
    await stranger.goto(route);
    await expect(stranger.locator("[data-enrol-card]")).toBeVisible();
    await expect(stranger.locator(".timeline .rows > li")).toHaveCount(0);
    await expect(stranger.locator("[data-device]")).toHaveCount(0);
  }
  await stranger.goto("/#/journal");

  // Every operation of the served contract, issued from the stranger's page with the CSRF header
  // and an empty body, the path parameters filled with an id nobody holds: the public routes
  // answer, everything else is 401 session_required. The walk reads the hub's own document.
  const outcomes = await stranger.evaluate(async (nobody) => {
    const document = (await (await fetch("/openapi.json")).json()) as {
      paths: Record<string, Record<string, unknown>>;
    };
    const results: { key: string; status: number; code: string | null; cookie: boolean }[] = [];
    for (const [path, item] of Object.entries(document.paths)) {
      for (const method of ["get", "post", "put", "delete"]) {
        if (!(method in item)) {
          continue;
        }
        const target = path.replace("{deviceId}", nobody).replace("{peerId}", nobody);
        const response = await fetch(target, {
          method: method.toUpperCase(),
          credentials: "include",
          headers:
            method === "get"
              ? {}
              : { "Content-Type": "application/json", "X-BCentral-Request": "1" },
          body: method === "get" ? undefined : "{}",
        });
        let code: string | null;
        try {
          code = ((await response.json()) as { code?: string }).code ?? null;
        } catch {
          code = null;
        }
        results.push({
          key: `${method.toUpperCase()} ${path}`,
          status: response.status,
          code,
          cookie: response.headers.has("set-cookie"),
        });
      }
    }
    return results;
  }, NOBODY);
  expect(outcomes.length).toBeGreaterThanOrEqual(40);
  for (const outcome of outcomes) {
    if (PUBLIC_ROUTES.has(outcome.key)) {
      // A public route answers the request on its merits: 200, 400 for the empty body, or 404
      // for the presence window outside setup mode.
      expect([200, 400, 404], outcome.key).toContain(outcome.status);
    } else {
      expect(
        outcome.status,
        `${outcome.key} answered ${outcome.status} ${outcome.code ?? ""}`,
      ).toBe(401);
      expect(outcome.code, outcome.key).toBe("session_required");
    }
    // No answer to a stranger sets a cookie (the browser hides HttpOnly cookies from scripts;
    // the header is absent, not hidden, on every one of these).
    expect(outcome.cookie, outcome.key).toBe(false);
  }
  const unknownPaths = await stranger.evaluate(async () => {
    const statuses: number[] = [];
    for (const path of [
      "/sync/nope",
      "/admin",
      "/box",
      "/api/v1/entries",
      "/data/bcentral.sqlite",
    ]) {
      statuses.push((await fetch(path, { credentials: "include" })).status);
    }
    return statuses;
  });
  // Unknown API-looking paths are 404; anything else falls back to the app's page (200), which
  // holds no data.
  expect(unknownPaths[0]).toBe(404);
  for (const status of unknownPaths) {
    expect([200, 404]).toContain(status);
  }
});

test("U2. a device revoked from the portal loses its SSE within 5 s and its next action shows the logged-out state", async () => {
  await enrolAdmin(host, "E2E uninvited (admin)");
  await expectSyncLive(host);
  const code = await mintInvitation(host);
  await enrolWithCode(victim, code, "E2E mistet laptop");
  await expectSyncLive(victim);
  const victimId = await deviceIdOf(victim);
  // The victim writes nothing yet opens a second, raw event stream from the test, so the hub's
  // own closing of it is what is measured (the app's stream is closed the same way).
  await victim.evaluate(async () => {
    const state = window as unknown as { __sse: string };
    const response = await fetch("/events", { credentials: "include" });
    if (response.status !== 200 || response.body === null) {
      throw new Error(`events answered ${response.status}`);
    }
    state.__sse = "open";
    const reader = response.body.getReader();
    const drain = async () => {
      while (!(await reader.read()).done) {
        // Events and heartbeats; only the end counts.
      }
      state.__sse = "closed";
    };
    void drain();
  });
  const rawStream = () => victim.evaluate(() => (window as unknown as { __sse: string }).__sse);
  expect(await rawStream()).toBe("open");

  // The admin revokes the device from the portal: Settings → Box, the devices card, two clicks.
  await host.goto("/#/box");
  const row = host.locator(`tr[data-device="${victimId}"]`);
  await expect(row).toBeVisible();
  await row.getByRole("button", { name: da["box.devices.revoke"]!, exact: true }).click();
  const revokedAt = Date.now();
  await row.getByRole("button", { name: da["box.devices.revokeConfirm"]!, exact: true }).click();
  await expect(row).toHaveAttribute("data-revoked", "true");

  // The raw stream ends within 5 s of the revocation (the contract's "closed within 5 s").
  await expect.poll(rawStream, { timeout: 5_000, intervals: [100] }).toBe("closed");
  const closedAfter = Date.now() - revokedAt;
  timings.push(`U2: the revoked device's stream was closed ${closedAfter} ms after the revocation`);

  // The app follows: the hub's next answer is 401 device_revoked, the chip says not logged in,
  // and the next action — a note — has nowhere to go: no compose card, and the enrol card says
  // the device is revoked (the victim never picked an incident, so there is no journal to show
  // read-only; the card is the screen).
  await expect(chipLabel(victim, "sync")).toHaveText(da["sync.loggedOut"]!, { timeout: 20_000 });
  await expect(victim.locator(".compose-card")).toHaveCount(0);
  await expect(victim.locator('[data-enrol-error="revoked"]')).toBeVisible({ timeout: 20_000 });
  await expect(victim.locator('[data-enrol-error="revoked"]')).toHaveText(
    new RegExp(da["enrol.error.revoked"]!.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")),
  );
  // And the API agrees, with the cookie the browser still holds: 401, then nothing.
  const afterwards = await victim.evaluate(async () => {
    const statuses: { status: number; code: string | null }[] = [];
    for (let i = 0; i < 2; i++) {
      const response = await fetch("/sync/summary", { credentials: "include" });
      let code: string | null;
      try {
        code = ((await response.json()) as { code?: string }).code ?? null;
      } catch {
        code = null;
      }
      statuses.push({ status: response.status, code });
    }
    return statuses;
  });
  for (const answer of afterwards) {
    expect(answer.status).toBe(401);
    expect(["device_revoked", "session_required"]).toContain(answer.code);
  }
  // The code the victim came in with is spent: it enrols nobody else.
  await typeCode(stranger, code, "E2E genbrugt kode");
  await expect(stranger.locator('[data-enrol-error="code_gone"]')).toBeVisible();
});

test("U3. the vouching code stops working when its time is up", async () => {
  await enrolAdmin(home, "E2E uninvited (hjemme)");
  await expectSyncLive(home);
  // This hub's code lives 20 s: the popover's countdown starts at 0:20 or 0:19.
  const code = await mintInvitation(home, /0:(19|20)/);
  const minted = Date.now();
  // Meanwhile the code works for someone who types it in time — proven by U2 on the box; here the
  // clock runs out first. The one wait on the clock in these specs: there is nothing to poll
  // that would not spend the code.
  await late.waitForTimeout(SHORT_LIFETIME_SECONDS * 1_000 + 1_500);
  await typeCode(late, code, "E2E for sent");
  await expect(late.locator('[data-enrol-error="code_gone"]')).toBeVisible();
  await expect(late.locator("[data-enrol-card]")).toBeVisible();
  timings.push(`U3: the code was refused ${Date.now() - minted} ms after it was minted`);
  // The API's word for it: 410 code_expired, and a fresh key is not enrolled.
  const direct = await late.evaluate(async (code) => {
    const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, false, [
      "sign",
      "verify",
    ]);
    const jwk = await crypto.subtle.exportKey("jwk", pair.publicKey);
    const response = await fetch("/auth/enroll", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-BCentral-Request": "1" },
      credentials: "include",
      body: JSON.stringify({
        code,
        deviceName: "for sent",
        publicKey: { kty: "EC", crv: "P-256", x: jwk.x, y: jwk.y },
      }),
    });
    return { status: response.status, body: (await response.json()) as { code?: string } };
  }, code);
  expect(direct.status).toBe(410);
  expect(direct.body.code).toBe("code_expired");
  // A code that is minted and used in time still works on this hub: the lifetime is short, not off.
  const fresh = await mintInvitation(home, /0:(19|20)/);
  await enrolWithCode(late, fresh, "E2E lige til tiden");
});

test("U4. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
