// The box's first ten minutes, as far as a workstation can play them (P4-18, acceptance line 2):
// a fresh browser on a box in setup mode sees "press the button" turn into "the button was
// pressed" without logging in — the public presence window, polled by the wizard's welcome step —
// and the setup password's field open with it; then, on the operational box of the stack (the
// e2e stand-in for the box after its switch: the same image, over HTTPS like the box), a fresh
// browser enrols as the association's
// first device with the admin password through the enrol card, is an admin, is listed as let in by
// the admin password, and vouches a second browser in with a code. Runs first (file order) on a
// fresh stack; it creates no incident and sends nothing on the radio, and leaves two devices on the
// box's list, which the specs after it do not count.
import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import {
  ADMIN_PASSWORD,
  SETUP_URL,
  chip,
  composeLogs,
  contextOptions,
  da,
  deviceIdOf,
  endPolicyWatch,
  enrolWithCode,
  expectSyncLive,
  dropScreenshotRefusals,
  failOnRefusals,
  mintInvitation,
  prepareContext,
  setPresence,
  takeRefusals,
  watchPolicy,
} from "./support";

test.describe.configure({ mode: "serial" });

let setupContext: BrowserContext;
let firstContext: BrowserContext;
let secondContext: BrowserContext;
// On the setup wifi: a browser at the fresh box. On the staff wifi afterwards: the first device
// and the one it vouches in.
let setup: Page;
let first: Page;
let second: Page;
const pageErrors: string[] = [];
const timings: string[] = [];

test.beforeAll(async ({ browser }, testInfo) => {
  const options = contextOptions(testInfo);
  setupContext = await browser.newContext({ ...options, baseURL: SETUP_URL });
  firstContext = await browser.newContext(options);
  secondContext = await browser.newContext(options);
  // Each browser enforces the hub's Content-Security-Policy — the setup-mode box serves the
  // same header — and a refusal fails the step (P5-23, support.ts).
  for (const [context, name, operator] of [
    [setupContext, "setup", "Opsætter"],
    [firstContext, "first", "Første"],
    [secondContext, "second", "Anden"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  setup = await setupContext.newPage();
  first = await firstContext.newPage();
  second = await secondContext.newPage();
  for (const [name, page] of [
    ["setup", setup],
    ["first", first],
    ["second", second],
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
    ["setup", setup],
    ["first", first],
    ["second", second],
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
  await setupContext?.close();
  await firstContext?.close();
  await secondContext?.close();
});

test("F1. a fresh browser on a box in setup mode sees the button watched live, without logging in", async () => {
  setPresence(false);
  await setup.goto("/");
  // The wizard is the screen; the welcome step says to press the button and keeps the password
  // field closed: no session, no cookie.
  await expect(setup.locator('[data-portal][data-wizard-step="welcome"]')).toBeVisible();
  await expect(setup.locator('[data-presence="closed"]')).toBeVisible();
  await expect(setup.locator('[data-presence="closed"]')).toContainText(
    da["box.wizard.welcome.pressButton"]!.slice(0, 30),
  );
  await expect(setup.locator("#setup-password")).toBeDisabled();
  expect(await setupContext.cookies()).toEqual([]);
  const closed = await setup.evaluate(async () => {
    const response = await fetch("/box/presence", { credentials: "include" });
    return { status: response.status, body: (await response.json()) as { open: boolean } };
  });
  expect(closed.status).toBe(200);
  expect(closed.body.open).toBe(false);

  // The button is pressed (the agent writes the window): the welcome step says so live, and the
  // password field opens — still without any login.
  const pressed = Date.now();
  setPresence(true);
  await expect(setup.locator('[data-presence="open"]')).toBeVisible({ timeout: 15_000 });
  timings.push(`F1: "the button was pressed" showed ${Date.now() - pressed} ms after the press`);
  await expect(setup.locator('[data-presence="open"]')).toContainText(
    da["box.wizard.welcome.pressed"]!.slice(0, 30),
  );
  await expect(setup.locator("#setup-password")).toBeEnabled();
  expect(await setupContext.cookies()).toEqual([]);
  const open = await setup.evaluate(async () => {
    const response = await fetch("/box/presence", { credentials: "include" });
    return {
      status: response.status,
      body: (await response.json()) as { open: boolean; until: string | null },
      cookie: response.headers.has("set-cookie"),
    };
  });
  expect(open.status).toBe(200);
  expect(open.body.open).toBe(true);
  expect(open.body.until).not.toBeNull();
  expect(open.cookie).toBe(false);
  // And the window closing shows the same way.
  setPresence(false);
  await expect(setup.locator('[data-presence="closed"]')).toBeVisible({ timeout: 15_000 });
  await expect(setup.locator("#setup-password")).toBeDisabled();
});

test("F2. on the operational box a fresh browser enrols as the first device with the admin password, then vouches a second browser in", async () => {
  // The presence route is a setup-mode box's only: the operational box answers 404 to anyone.
  await first.goto("/#/journal");
  await expect(first.locator("[data-enrol-card]")).toBeVisible();
  const elsewhere = await first.evaluate(async () => {
    const response = await fetch("/box/presence", { credentials: "include" });
    return { status: response.status, code: ((await response.json()) as { code: string }).code };
  });
  expect(elsewhere).toEqual({ status: 404, code: "not_found" });

  // "Enrol this device with the admin password" under the code boxes: the device name, the admin
  // password from the admin card, Enrol — the card goes, the device is in.
  const started = Date.now();
  await first.locator("[data-enrol-admin] button").click();
  await first.locator("#enrol-device-name").fill("E2E første enhed");
  await first.locator("#enrol-admin-password").fill(ADMIN_PASSWORD);
  await first.locator("[data-enrol-admin-submit]").click();
  await expect(first.locator("[data-enrol-card]")).toBeHidden();
  await expectSyncLive(first);
  timings.push(`F2: the first device was enrolled and live ${Date.now() - started} ms after Enrol`);
  const firstId = await deviceIdOf(first);
  expect(firstId).toMatch(/^[0-9A-HJKMNP-TV-Z]{26}$/);

  // It is an admin: Settings → Box opens, and the devices card lists it as let in by the admin
  // password (the contract's first-device rule; nothing says "the setup wizard").
  await first.goto("/#/box");
  const row = first.locator(`tr[data-device="${firstId}"]`);
  await expect(row).toBeVisible();
  await expect(row).toContainText(da["box.devices.by.admin"]!);
  await expect(row).toContainText(da["box.devices.role.admin"]!);
  // Nobody is listed as let in by the setup wizard: the list holds this device and the box's own
  // (named "e2e", so the browsers' rows are matched by their full names, case-sensitively).
  const browserRows = first.locator("[data-box-devices] tbody tr", {
    hasText: /E2E (første|anden) enhed/,
  });
  await expect(browserRows).toHaveCount(1);
  await expect(first.locator("[data-box-devices] tbody tr")).toHaveCount(2);
  // The one row "let in by the box itself" is the hub's own device of role hub, nobody else's.
  const ownRow = first.locator("[data-box-devices] tbody tr", {
    hasText: da["box.devices.by.setup"]!,
  });
  await expect(ownRow).toHaveCount(1);
  await expect(ownRow).toContainText(da["box.devices.role.hub"]!);

  // Vouching takes over: a code from the first device lets the second browser in as staff.
  await first.goto("/#/journal");
  await expectSyncLive(first);
  const code = await mintInvitation(first);
  await enrolWithCode(second, code, "E2E anden enhed");
  await expectSyncLive(second);
  await expect(chip(second, "sync")).toBeVisible();
  await first.goto("/#/box");
  const secondId = await deviceIdOf(second);
  const secondRow = first.locator(`tr[data-device="${secondId}"]`);
  await expect(secondRow).toBeVisible();
  await expect(secondRow).toContainText(da["box.devices.role.staff"]!);
  // Let in by a code from the first device, by name.
  await expect(secondRow).toContainText("E2E første enhed");
  await expect(browserRows).toHaveCount(2);
});

test("F3. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
