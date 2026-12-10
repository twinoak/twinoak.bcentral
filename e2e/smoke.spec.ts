// The smoke spec (P5-23, docs/open-questions.md 4.36): the app started once in the engine the
// iPads use. The whole suite runs on Chromium; this one story — a device let in with a code, a
// note written, the note seen in a second browser, the board opened — runs in every project of
// playwright.config.ts: Chromium, then Playwright's WebKit (Safari's engine) and Firefox,
// against a real hub and under the header it serves, with every refusal recorded and failing
// the step (support.ts, `watchPolicy`).
//
// The hub is `short` (docker-compose.e2e.yml): an association of its own, so the story neither
// meets nor leaves anything in the walkthrough's journal; the engines write into one operation,
// opened by whichever spec gets there first and left open (support.ts, `openSharedIncident`).
// One shared operation, and it stays that way (P5-27): one operation is open at a time, so three
// engines on one hub cannot each have their own — an engine that made its own beside another's
// would make a second open operation, every screen would say so in a warning line, and the board
// would show the one open the longest, not this engine's. That story is told on purpose in
// open-operations.spec.ts, which runs before this one and leaves no operation open.
// Over HTTPS, because WebKit keeps the session cookie from nothing else. Its vouching codes
// live 20 s; the story needs one, typed at once.
//
// What Playwright's WebKit on a workstation or a runner is not: Safari on an iPad. It has no
// home-screen install, no iPadOS storage eviction, no on-screen keyboard and no Safari content
// blockers; those stay with docs/manual-acceptance.md.
import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import {
  SHORT_OPERATION,
  SHORT_URL,
  addNote,
  composeLogs,
  contextOptions,
  endPolicyWatch,
  enrolAdmin,
  enrolWithCode,
  expectBoard,
  expectSyncLive,
  failOnRefusals,
  mintInvitation,
  openSharedIncident,
  pickIncident,
  prepareContext,
  takeRefusals,
  timelineRow,
  watchPolicy,
} from "./support";

test.describe.configure({ mode: "serial" });

let firstContext: BrowserContext;
let secondContext: BrowserContext;
let first: Page;
let second: Page;
let engine = "";
const pageErrors: string[] = [];
const timings: string[] = [];

test.beforeAll(async ({ browser, browserName }, testInfo) => {
  engine = browserName;
  const options = { ...contextOptions(testInfo), baseURL: SHORT_URL };
  firstContext = await browser.newContext(options);
  secondContext = await browser.newContext(options);
  for (const [context, name, operator] of [
    [firstContext, `${engine} first`, "Første"],
    [secondContext, `${engine} second`, "Anden"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  first = await firstContext.newPage();
  second = await secondContext.newPage();
  first.on("pageerror", (error) => pageErrors.push(`${engine} first: ${error.message}`));
  second.on("pageerror", (error) => pageErrors.push(`${engine} second: ${error.message}`));
});

test.afterEach(async ({}, testInfo) => {
  const unexpected = takeRefusals();
  if (testInfo.status === testInfo.expectedStatus && unexpected.length === 0) {
    return;
  }
  for (const [name, page] of [
    ["first", first],
    ["second", second],
  ] as const) {
    const file = testInfo.outputPath(`${name}.png`);
    await page.screenshot({ path: file, fullPage: true });
    await testInfo.attach(`screen ${name}`, { path: file, contentType: "image/png" });
  }
  await testInfo.attach("compose logs", { body: composeLogs(), contentType: "text/plain" });
  failOnRefusals(unexpected);
});

test.afterAll(async () => {
  for (const line of timings) {
    console.log(`timing: ${line}`);
  }
  endPolicyWatch();
  await firstContext?.close();
  await secondContext?.close();
});

test("K1. the app starts under the hub's header: a device is enrolled, and lets a second one in with a code", async () => {
  const started = Date.now();
  const response = await first.goto("/#/journal");
  expect(response?.headers()["content-security-policy"]).toContain("script-src 'self'");
  await enrolAdmin(first, `E2E røgprøve ${engine} 1`);
  await expectSyncLive(first);
  const code = await mintInvitation(first, /0:(1[5-9]|20)/);
  await enrolWithCode(second, code, `E2E røgprøve ${engine} 2`);
  await expectSyncLive(second);
  timings.push(`K1 (${engine}): two devices in and live after ${Date.now() - started} ms`);
});

test("K2. a note written in one browser is seen in the other, and on the board", async () => {
  const note = `En note skrevet i ${engine}`;
  await openSharedIncident(first);
  const started = Date.now();
  await addNote(first, note);
  await expect(timelineRow(first, note)).toBeVisible();
  await pickIncident(second, SHORT_OPERATION);
  await expect(timelineRow(second, note)).toBeVisible();
  await expect(timelineRow(second, note)).toHaveAttribute("data-type", "note");
  timings.push(
    `K2 (${engine}): the note was on the second screen after ${Date.now() - started} ms`,
  );

  await second.goto("/#/board");
  await expectBoard(second, "live");
  await expect(second.locator("[data-board-incident]")).toHaveText(SHORT_OPERATION);
  await expect(second.locator("[data-board-latest] > li", { hasText: note })).toBeVisible();
  await expect(second.locator("[data-board-refused]")).toHaveCount(0);
});

test("K3. a style set from script takes effect", async () => {
  // The one place the app sets a style from script (the style guide's samples, Svelte's
  // `style:`): allowed by `style-src 'self'` in this engine too.
  await first.goto("/#/styleguide");
  await expect(first.locator(".swatch-colour").first()).toBeVisible();
  const background = await first
    .locator(".swatch-colour")
    .first()
    .evaluate((element) => getComputedStyle(element).backgroundColor);
  expect(background).not.toBe("rgba(0, 0, 0, 0)");
  expect(background).not.toBe("transparent");
  await first.goto("/#/journal");
  await expect(first.locator(".compose-card")).toBeVisible();
});

test("K4. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
