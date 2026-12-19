// Every screen under the header (P5-23). The walkthrough and its two neighbours open most of the
// app under the hub's Content-Security-Policy; this spec opens what they do not reach, so that
// no screen is first seen under the real header by the staff:
//
//   on the box in setup mode (`http://localhost:8081`, the e2e stand-in for http://192.168.4.1):
//   the header itself, the takeover step with the backup key encrypted in the browser, the
//   wizard's five steps, the two cards' print view, the apply's progress and the done screen —
//   since P5-35 with the apply's answer lost in a network gap while the box's wifi restarts, the
//   TXT record, a reload that opens the last step again, and the box's switch to operational
//   mode seen from the open tab (its plain-HTTP address redirects);
//
//   on a hub in operation (`short`, an association of its own, apart from the walkthrough's
//   journal): settings, the style guide, the register's CSV import with and without errors,
//   the register's and the journal's print views, the handover, the queue, the radio page, the
//   cards without their secrets, and the board.
//
// Nothing is asserted about a refusal here: every context is watched (support.ts,
// `watchPolicy`) and a step that ends with one recorded fails, naming the directive, what was
// blocked and the source line. What the steps assert is that the screen is there and — where a
// style is set from script — that it took effect.
//
// The stack has no box agent: the spec answers the hub's request flags as the agent would
// (support.ts, `answerAgent`). The takeover is refused by that agent, so nothing is restored;
// the apply is answered with one item of every outcome. Runs after first-device.spec.ts (file
// order), which needs the setup-mode box untouched, and leaves the `short` hub with one open
// operation — the one the smoke spec writes into — and two contacts without radios.
import {
  expect,
  test,
  type BrowserContext,
  type Page,
  type Request,
  type Route,
} from "@playwright/test";
import {
  SETUP_PASSWORD,
  SETUP_URL,
  SHORT_OPERATION,
  SHORT_URL,
  addNote,
  answerAgent,
  composeLogs,
  contextOptions,
  da,
  endPolicyWatch,
  enrolAdmin,
  expectBoard,
  expectSyncLive,
  dropScreenshotRefusals,
  failOnRefusals,
  openSharedIncident,
  prepareContext,
  setPresence,
  takeRefusals,
  takeoverKeys,
  timelineRow,
  watchPolicy,
} from "./support";

// The header a hub serves while it is paired with nobody (hub/BCentral.Hub/Http/Middleware.cs,
// `SecurityHeaders.Csp`): the setup portal's, word for word.
const POLICY =
  "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; " +
  "connect-src 'self'; manifest-src 'self'; worker-src 'self'; " +
  "frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";
const NOTE = "En note, så udskriften og tavlen har en linje";
// A copy as the agent lists it off a stick (contract BackupCopy), of a box that is gone.
const COPY = {
  id: "20261208T181500Z-activity",
  at: "2026-12-08T18:15:00Z",
  reason: "activity",
  boxName: "gvf",
  sizeBytes: 3 * 1024 * 1024,
  entries: 42,
  incidents: 1,
  register: 3,
  hubVersion: "0.0.1",
  schemaVersion: 1,
};
const STICK = {
  state: "adopted",
  reason: null,
  label: "BCENTRAL",
  filesystem: "exfat",
  sizeBytes: 32_000_000_000,
  freeBytes: 31_000_000_000,
  boxName: "gvf",
  adoptedAt: "2026-11-01T10:00:00Z",
};
// Every request of the setup tab to the box (P5-35: the network gap, then the box's redirect).
const SETUP_ORIGIN = new URL(SETUP_URL).origin;
const onSetupBox = (url: URL): boolean => url.origin === SETUP_ORIGIN;
// The manual provider's record as the agent names it (contract CertBlock.pendingChallenge).
const CHALLENGE = {
  name: "_acme-challenge.proeve.box.bcentral.dk",
  type: "TXT",
  value: "acme-challenge-value-not-real-0035",
  since: "2026-12-19T10:00:00Z",
};
const CERT_WAITING = {
  name: "proeve.box.bcentral.dk",
  daysLeft: null,
  provider: "manual",
  pendingChallenge: CHALLENGE,
};

test.describe.configure({ mode: "serial" });

let setupContext: BrowserContext;
let hubContext: BrowserContext;
let setup: Page;
let hub: Page;
const pageErrors: string[] = [];
const keys = takeoverKeys();

test.beforeAll(async ({ browser }, testInfo) => {
  const options = contextOptions(testInfo);
  setupContext = await browser.newContext({ ...options, baseURL: SETUP_URL });
  hubContext = await browser.newContext({ ...options, baseURL: SHORT_URL });
  for (const [context, name, operator] of [
    [setupContext, "setup", "Opsætter"],
    [hubContext, "hub", "Skærme"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  setup = await setupContext.newPage();
  hub = await hubContext.newPage();
  setup.on("pageerror", (error) => pageErrors.push(`setup: ${error.message}`));
  hub.on("pageerror", (error) => pageErrors.push(`hub: ${error.message}`));
});

test.afterEach(async ({}, testInfo) => {
  const unexpected = takeRefusals();
  const failedAlready = testInfo.status !== testInfo.expectedStatus;
  if (!failedAlready && unexpected.length === 0) {
    return;
  }
  for (const [name, page] of [
    ["setup", setup],
    ["hub", hub],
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
  endPolicyWatch();
  await setupContext?.close();
  await hubContext?.close();
});

// The offer the agent answers `GET /box/backups/takeover` with: the stick, its one copy, and a
// one-time recipient for the backup key.
function offer(requestId: string): unknown {
  return { requestId, recipient: keys.recipient, stick: STICK, copies: [COPY] };
}

// The computed value of a CSS property on the first element a selector finds.
function computed(page: Page, selector: string, property: string): Promise<string> {
  return page
    .locator(selector)
    .first()
    .evaluate((element, name) => getComputedStyle(element).getPropertyValue(name).trim(), property);
}

test("S1. the setup portal is served with the hub's policy, no hub named", async () => {
  setPresence(false);
  const response = await setup.goto("/");
  expect(response?.status()).toBe(200);
  expect(response?.headers()["content-security-policy"]).toBe(POLICY);
  await expect(setup.locator('[data-portal][data-wizard-step="welcome"]')).toBeVisible();
  // The assets of the page come with it too, and so does an answer of the API.
  const others = await setup.evaluate(async () => {
    const found: Record<string, string | null> = {};
    const script = document.querySelector("script[src]")?.getAttribute("src") ?? "/";
    for (const path of [script, "/box/presence", "/healthz"]) {
      found[path] = (await fetch(path)).headers.get("content-security-policy");
    }
    return found;
  });
  expect(Object.keys(others)).toHaveLength(3);
  for (const [path, policy] of Object.entries(others)) {
    expect(policy, path).toBe(POLICY);
  }
});

test("S2. the takeover step: the stick's copies, the backup key encrypted in the browser, the agent's refusal", async () => {
  // The button is pressed; the wizard asks the box what the stick holds, and says it.
  setPresence(true);
  await expect(setup.locator('[data-presence="open"]')).toBeVisible({ timeout: 15_000 });
  await answerAgent("takeover-offer.flag", "takeover-offer.json", offer);
  await expect(setup.locator('[data-wizard-stick="copies"]')).toBeVisible();
  await setup.locator("#setup-password").fill(SETUP_PASSWORD);
  await setup.locator("#setup-password").press("Enter");
  await expect(setup.locator("[data-wizard-takeover]")).toBeVisible();

  await setup.locator("[data-wizard-takeover]").click();
  await answerAgent("takeover-offer.flag", "takeover-offer.json", offer);
  await expect(setup.locator('[data-takeover="choosing"]')).toBeVisible();
  await expect(setup.locator(`[data-takeover-copy="${COPY.id}"]`)).toBeChecked();
  await setup.locator("[data-takeover-key]").fill(keys.identity);
  await setup.locator("[data-takeover-submit]").click();
  // What the hub hands the agent: the copy, and the key as ciphertext — `age`'s binary format,
  // made in this browser under the header, for the recipient of the offer. The agent of this
  // test refuses it, as a real one refuses a key that opens nothing.
  const request = await answerAgent("takeover.flag", "takeover-result.json", (text) => ({
    requestId: (JSON.parse(text) as { requestId: string }).requestId,
    accepted: false,
    code: "takeover_refused",
    reason: "manifest.json.age: the backup key does not open this copy (played by the e2e agent)",
  }));
  const sent = JSON.parse(request) as { copy: string; boxName: string; encryptedKey: string };
  expect(sent.copy).toBe(COPY.id);
  expect(sent.boxName).toBe(COPY.boxName);
  const cipher = Buffer.from(sent.encryptedKey, "base64").toString("latin1");
  expect(cipher.startsWith("age-encryption.org/v1\n-> X25519 ")).toBe(true);
  expect(cipher).not.toContain(keys.identity);
  await expect(setup.locator('[data-takeover-error="takeover_refused"]')).toBeVisible();
  await expect(setup.locator("[data-takeover-key]")).toHaveValue(keys.identity);
  await setup.locator("[data-takeover-back]").click();
  await expect(setup.locator('[data-portal][data-wizard-step="welcome"]')).toBeVisible();
});

test("S3. the wizard's steps, and the two cards as they print", async () => {
  await setup.locator("[data-wizard-new]").click();
  await expect(setup.locator('[data-wizard-step="association"]')).toBeVisible();
  await setup.locator("#association-name").fill("Grundejerforeningen Prøvemarken");
  await setup.locator("#box-name").fill("proeve");
  await setup.locator("[data-wizard-next]").click();

  await expect(setup.locator('[data-wizard-step="wifi"]')).toBeVisible();
  await expect(setup.locator('[data-secret="passphrase"]')).not.toHaveValue("");
  // "Print the two cards" at step 3: the kit card with the wifi's QR code, the admin card
  // still without the backup key.
  await setup.getByRole("button", { name: da["box.wizard.printCards"]!, exact: true }).click();
  await expect(setup.locator('[data-printed-card="kit"]')).toBeVisible();
  await expect(setup.locator('[data-printed-card="admin"]')).toBeVisible();
  await expect(setup.locator("[data-card-qr]")).toHaveCount(1);
  await setup.getByRole("link", { name: da["box.cards.back"]!, exact: true }).click();

  await expect(setup.locator('[data-wizard-step="wifi"]')).toBeVisible();
  await setup.locator("[data-wizard-next]").click();
  await expect(setup.locator('[data-wizard-step="uplink"]')).toBeVisible();
  // The wifi uplink's fields are drawn, then no uplink is chosen (nothing is paired here).
  await setup.locator('input[name="uplink-kind"][value="wifi"]').check();
  await expect(setup.locator("#uplink-ssid")).toBeVisible();
  await setup.locator('input[name="uplink-kind"][value="none"]').check();
  await setup.locator("[data-wizard-next]").click();

  await expect(setup.locator('[data-wizard-step="passwords"]')).toBeVisible();
  await expect(setup.locator('[data-secret="staffPassword"]')).not.toHaveValue("");
  // The backup key is made in this browser (WebCrypto and `age`, under the header).
  await expect(setup.locator('[data-secret="backupKey"]')).toHaveValue(/^AGE-SECRET-KEY-1/, {
    timeout: 30_000,
  });
  await setup.locator('input[name="cert-provider"][value="manual"]').check();

  // The cards at step 5, on screen and as the printer gets them: two A6 sheets, both QR codes
  // drawn (an SVG path in black on white — no image, no inline style).
  await setup.getByRole("button", { name: da["box.wizard.printCards"]!, exact: true }).click();
  await expect(setup.locator("[data-cards-once]")).toBeVisible();
  await expect(setup.locator("[data-card-qr]")).toHaveCount(2);
  await expect(setup.locator('[data-printed-card="admin"] [data-card-value]')).not.toHaveCount(0);
  await setup.emulateMedia({ media: "print" });
  await expect(setup.locator('[data-printed-card="kit"]')).toBeVisible();
  await expect(setup.locator('[data-printed-card="admin"] [data-card-qr] path')).toHaveAttribute(
    "d",
    /^M/,
  );
  // The toolbar is not printed.
  await expect(setup.locator(".toolbar.no-print")).toBeHidden();
  await setup.emulateMedia({ media: "screen" });
  await setup.getByRole("link", { name: da["box.cards.back"]!, exact: true }).click();
  await expect(setup.locator('[data-wizard-step="passwords"]')).toBeVisible();
});

test("S4. Apply: the text before the wifi goes, the answer lost while it restarts, and the same tab on to the last step and its TXT record", async () => {
  // The first setup on the real box (2026-12-19, P5-35): the agent restarts the box's wifi during
  // the apply. The hub takes the request and the agent makes the apply, but the answer never
  // reaches the browser — and for a while nothing does: the device is between the setup wifi and
  // the staff wifi. The stand-in: the browser's POST is passed to the hub and its answer dropped,
  // and every request of the tab fails until the gap ends.
  let gap = false;
  let answerDropped = false;
  const between = async (route: Route, request: Request) => {
    if (request.method() === "POST" && new URL(request.url()).pathname === "/box/apply") {
      await route.fetch({ timeout: 60_000 });
      answerDropped = true;
      gap = true;
      await route.abort("internetdisconnected");
      return;
    }
    if (gap) {
      await route.abort("internetdisconnected");
      return;
    }
    await route.fallback();
  };
  await setupContext.route(onSetupBox, between);

  await setup.locator('input[name="cert-provider"][value="manual"]').check();
  await setup.locator("[data-wizard-next]").click();
  await expect(setup.locator("[data-wizard-apply] [data-apply-phase]")).toBeVisible();
  // Before the wifi goes: which network to join, and that this page carries on by itself.
  await expect(setup.locator("[data-wizard-rejoin]")).toContainText("BCentral-");
  // The agent's answer, one item of every outcome the progress draws; it writes its status in
  // the same step, with the same result as `lastApply`.
  const result = {
    at: new Date().toISOString(),
    items: [
      { item: "association", result: "applied", reason: null },
      { item: "wifi", result: "applied", reason: null },
      { item: "uplink", result: "unchanged", reason: null },
      { item: "certificate", result: "failed", reason: "no uplink (played by the e2e agent)" },
      { item: "timezone", result: "needs_reboot", reason: null },
    ],
    needsReboot: true,
  };
  await answerAgent("apply.flag", "apply-result.json", (requestId) => ({ requestId, ...result }));
  setPresence(true, { lastApply: result });

  // The answer is lost: the tab waits for the box, and says so — no red box.
  await expect(setup.locator('[data-apply-phase="reconnecting"]')).toBeVisible();
  expect(answerDropped).toBe(true);
  await expect(setup.locator('[data-wizard-apply] [role="alert"]')).toHaveCount(0);
  await expect(setup.locator("[data-wizard-rejoin]")).toBeVisible();
  // The device is on the staff wifi: the box answers again, and its status names the apply.
  gap = false;
  await expect(setup.locator('[data-portal][data-wizard-step="done"]')).toBeVisible({
    timeout: 15_000,
  });
  await setupContext.unroute(onSetupBox, between);
  const items = setup.locator("[data-apply-items] > li");
  await expect(items).not.toHaveCount(0);
  for (const [item, outcome] of [
    ["association", "applied"],
    ["uplink", "unchanged"],
    // The hub's own outcome, carried in the status's lastApply: the passwords are the box's.
    ["passwords", "applied"],
    ["certificate", "failed"],
    ["timezone", "needs_reboot"],
  ] as const) {
    await expect(
      setup.locator(`[data-apply-item="${item}"][data-apply-result="${outcome}"]`),
    ).toBeVisible();
  }
  await expect(setup.locator('[data-apply-item="certificate"] .reason')).toContainText("no uplink");
  await expect(setup.locator('[data-wizard-done="setup"]')).toBeVisible();
  await expect(setup.locator("[data-first-device] > li")).toHaveCount(3);
  await expect(setup.locator('[data-done-mode="setup"]')).toBeVisible();
  await expect(setup.locator('[data-done-cert="manual"]')).toBeVisible();

  // The manual provider: waiting for the box to name the record, then the record.
  await expect(setup.locator('[data-done-record="waiting"]')).toBeVisible();
  setPresence(true, { lastApply: result, cert: CERT_WAITING });
  await expect(setup.locator("[data-record-value]")).toHaveValue(CHALLENGE.value);
  await expect(setup.locator("[data-record-name]")).toHaveValue(CHALLENGE.name);
});

test("S4b. a reload after Apply opens the last step: the TXT record again, and Set up again one click away", async () => {
  await setup.reload();
  await expect(setup.locator('[data-portal][data-wizard-step="done"]')).toBeVisible();
  await expect(setup.locator("[data-wizard-resumed]")).toBeVisible();
  await expect(setup.locator("[data-record-value]")).toHaveValue(CHALLENGE.value);
  await expect(setup.locator("[data-record-name]")).toHaveValue(CHALLENGE.name);
  await expect(setup.locator('[data-record-copy="value"]')).toBeVisible();
  await expect(setup.locator("[data-first-device]")).toContainText("https://proeve.box.");
  // Set up again: the five steps from the association, the box's configuration in the fields.
  await setup.locator("[data-wizard-again]").click();
  await expect(setup.locator('[data-portal][data-wizard-step="association"]')).toBeVisible();
  await expect(setup.locator("#box-name")).toHaveValue("proeve");
  // Nothing changed on the box: loaded again, the last step again.
  await setup.reload();
  await expect(setup.locator('[data-portal][data-wizard-step="done"]')).toBeVisible();
  await expect(setup.locator("[data-record-value]")).toHaveValue(CHALLENGE.value);
});

test("S4c. the certificate came and the box switched: its plain-HTTP address redirects, and the open tab says so and links to the box's own name", async () => {
  await expect(setup.locator('[data-done-mode="setup"]')).toBeVisible();
  // The stand-in for box/caddy/Caddyfile.operational: every plain-HTTP request is sent to the
  // box's HTTPS name with 308. The tab follows none of them (the page's connect-src would
  // refuse the other origin), so nothing is refused here.
  const operational = async (route: Route, request: Request) => {
    await route.fulfill({
      status: 308,
      headers: { location: `https://proeve.box.bcentral.dk${new URL(request.url()).pathname}` },
    });
  };
  await setupContext.route(onSetupBox, operational);
  await expect(setup.locator('[data-wizard-done="operational"]')).toBeVisible({ timeout: 15_000 });
  await expect(setup.locator("[data-wizard-open]")).toHaveAttribute(
    "href",
    /^https:\/\/proeve\.box\.[a-z0-9.-]+$/,
  );
  await expect(setup.locator('[data-done-mode="operational"]')).toBeVisible();
  await expect(setup.locator('[data-done-cert="issued"]')).toBeVisible();
  await expect(setup.locator("[data-done-record]")).toHaveCount(0);
  await expect(setup.locator("[data-wizard-again]")).toHaveCount(0);
  await setupContext.unroute(onSetupBox, operational);
});

test("S5. a hub in operation: settings, the style guide, the register's import and print view", async () => {
  await enrolAdmin(hub, "E2E skærme");
  await expectSyncLive(hub);

  await hub.goto("/#/settings");
  await expect(hub.locator("[data-settings-hubs]")).toBeVisible();
  await expect(hub.locator("[data-settings-devices]")).toBeVisible();

  // The style guide sets its samples' colours and sizes from script (Svelte's `style:`, the
  // element's style object): under the header they must still take effect.
  await hub.goto("/#/styleguide");
  await expect(hub.locator(".swatch-colour").first()).toBeVisible();
  expect(await computed(hub, ".swatch-colour", "background-color")).not.toBe("rgba(0, 0, 0, 0)");
  const ink = await computed(hub, ".pair-sample", "color");
  const ground = await computed(hub, ".pair-sample", "background-color");
  expect(ground).not.toBe("rgba(0, 0, 0, 0)");
  expect(ink).not.toBe(ground);
  const widths = await hub
    .locator(".space-bar")
    .evaluateAll((bars) => bars.map((bar) => bar.getBoundingClientRect().width));
  expect(widths.length).toBeGreaterThanOrEqual(7);
  expect(widths[0]).toBeGreaterThan(0);
  expect(widths.at(-1)).toBeGreaterThan(widths[0]!);
  const sizes = await hub
    .locator(".type-row > span")
    .evaluateAll((spans) => spans.map((span) => getComputedStyle(span).fontSize));
  expect(new Set(sizes).size).toBeGreaterThanOrEqual(5);
  expect(await computed(hub, ".radius-sample", "border-top-left-radius")).not.toBe("0px");
  await expect(hub.locator('[data-sample="batch"]')).toBeVisible();

  // The CSV import: a file with a fault shows its rows and the error and imports nothing …
  await hub.goto("/#/register");
  await hub.getByRole("button", { name: da["register.import"]!, exact: true }).click();
  await hub.locator("#register-import-file").setInputFiles({
    name: "fejl.csv",
    mimeType: "text/csv",
    buffer: Buffer.from(
      "label;person;street;publicKey\nSøndergade 4;Hans;Søndergade;ikke-en-nøgle\n",
    ),
  });
  await expect(hub.locator('.import-form tr[data-status="error"]')).toHaveCount(1);
  await expect(hub.locator(".import-form .row-errors li")).not.toHaveCount(0);
  await expect(hub.locator('.import-form button[type="submit"]')).toBeDisabled();
  // … and a clean one is previewed and imported: two contacts without radios.
  await hub.locator("#register-import-file").setInputFiles({
    name: "register.csv",
    mimeType: "text/csv",
    buffer: Buffer.from(
      "label;person;street\nSøndergade 4;Hans Hansen;Søndergade\nNørregade 12;Anne Jensen;Nørregade\n",
    ),
  });
  await expect(hub.locator('.import-form tr[data-status="noRadio"]')).toHaveCount(2);
  await hub.locator('.import-form button[type="submit"]').click();
  await expect(hub.locator(".import-form")).toHaveCount(0);
  await expect(hub.locator("main")).toContainText("Nørregade 12");

  await hub.goto("/#/register/print");
  await expect(hub.locator('tr[data-radio="false"]')).toHaveCount(2);
  await hub.emulateMedia({ media: "print" });
  await expect(hub.locator('tr[data-radio="false"]').first()).toBeVisible();
  await hub.emulateMedia({ media: "screen" });
});

test("S6. a hub in operation: the journal's print view, the handover, the queue, the radio page, the cards and the board", async () => {
  await hub.goto("/#/journal");
  await openSharedIncident(hub);
  await addNote(hub, NOTE);
  await expect(timelineRow(hub, NOTE)).toBeVisible();

  await hub.goto("/#/print");
  await expect(hub.locator("article.doc")).toContainText(NOTE);
  await hub.emulateMedia({ media: "print" });
  await expect(hub.locator("article.doc")).toBeVisible();
  await hub.emulateMedia({ media: "screen" });

  await hub.goto("/#/handover");
  await expect(hub.locator("[data-handover-head]")).toBeVisible();
  await expect(hub.locator('[data-list="quiet"]')).toBeVisible();

  await hub.goto("/#/queue");
  await expect(hub.locator(".queue-card")).toBeVisible();

  await hub.goto("/#/radio");
  await expect(hub.locator("[data-radio-state]")).toBeVisible();

  // The cards from a hub in operation: the secrets are blanks to fill in by hand.
  await hub.goto("/#/box/cards");
  await expect(hub.locator('[data-printed-card="kit"]')).toBeVisible();
  await expect(hub.locator("[data-card-blank]")).not.toHaveCount(0);

  await hub.goto("/#/board");
  await expectBoard(hub, "live");
  await expect(hub.locator("[data-board-incident]")).toHaveText(SHORT_OPERATION);
  await expect(hub.locator("[data-board-latest] > li", { hasText: NOTE })).toBeVisible();
  // The size the board sets on the root (an attribute, not a style) is in force.
  await hub.goto("/#/board?size=xl");
  await expect(hub.locator('[data-board][data-size="xl"]')).toBeVisible();

  // The operation stays open for the smoke spec (support.ts, `openSharedIncident`).
  await hub.goto("/#/journal");
  await expect(hub.locator(".compose-card")).toBeVisible();
});

test("S7. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
