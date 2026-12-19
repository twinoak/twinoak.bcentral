// The smoke spec (P5-23, docs/open-questions.md 4.36): the app started once in the engine the
// iPads use. The whole suite runs on Chromium; this one story — a device let in with a code, a
// note written, the note seen in a second browser, the board opened, a note written just before
// its page is left and one just before it is closed (P5-29) — runs in every project of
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
  closeAtOnce,
  composeLogs,
  everyFrameUntil,
  contextOptions,
  dropScreenshotRefusals,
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
// The step under way, for the page errors' lines.
let step = "beforeAll";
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
  // With the step it happened in and the top of its stack (P5-37): K6 failed once in WebKit on
  // GitHub (#63) and never in 20 runs here, so the next one has to say where it came from.
  const pageError = (name: string) => (error: Error) =>
    pageErrors.push(
      `${engine} ${name}, during ${step}: ${error.message}${error.stack ? ` | ${error.stack.split("\n").slice(0, 3).join(" | ")}` : ""}`,
    );
  first.on("pageerror", pageError("first"));
  second.on("pageerror", pageError("second"));
});

test.beforeEach(({}, testInfo) => {
  step = testInfo.title.slice(0, testInfo.title.indexOf("."));
});

test.afterEach(async ({}, testInfo) => {
  const unexpected = takeRefusals();
  const failedAlready = testInfo.status !== testInfo.expectedStatus;
  if (!failedAlready && unexpected.length === 0) {
    return;
  }
  for (const [name, page] of [
    ["first", first],
    ["second", second],
  ] as const) {
    if (page.isClosed()) {
      continue;
    }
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

// P5-29 (docs/open-questions.md 4.45): a note written and its page gone at once, inside the 300 ms
// after which a visible page pushes. The page sends what it holds as it goes (`pagehide`,
// `visibilitychange` to hidden), with keepalive; the board in the second browser shows it.

// Written, and the page stored the note: the form empties then. The next step acts in the next
// frame.
async function writeNote(note: string): Promise<void> {
  await addNote(first, note);
  await everyFrameUntil(
    first,
    () => document.querySelector<HTMLTextAreaElement>("#manual-text")?.value === "",
  );
}

const onBoard = (note: string) => second.locator("[data-board-latest] > li", { hasText: note });

// What the page said about the push it made as it went (`sync: page hidden: …`), over K4 and K5:
// each engine hands such lines over in one of the two ways of going and not in the other
// (Chromium drops the lines of a page that navigates away, Firefox those of a page that closes).
const saidHidden: string[] = [];
const HIDDEN_PUSH = /page hidden: pushing \d+ objects .* with keepalive/;

// Left for another page: the engine runs the page's `pagehide` as on any navigation. Every engine
// delivers the note.
test("K4. a note written just before its page is left reaches the other browser", async () => {
  const note = `Skrevet lige før siden blev forladt (${engine})`;
  const said: string[] = [];
  first.on("console", (message) => {
    if (message.text().includes("sync: page hidden")) {
      said.push(message.text());
    }
  });
  await writeNote(note);
  const started = Date.now();
  // A new load of the app, the query making it a navigation and not a hash change: about:blank
  // refuses the contexts' init script localStorage, and WebKit shows the JSON of /healthz with
  // inline styles the policy refuses.
  await first.goto("/?left#/journal");
  const left = await onBoard(note)
    .waitFor({ state: "visible", timeout: 20_000 })
    .then(
      () => true,
      () => false,
    );
  saidHidden.push(...said);
  timings.push(
    `K4 (${engine}): the page was left; ${left ? `the note on the board after ${Date.now() - started} ms` : "the note did not reach the board within 20 s"}; the page said: ${said.join(" | ") || "nothing"}`,
  );
  expect(left).toBe(true);
});

// Closed — not killed — the way Playwright closes a page. Per engine, whether the push left. In
// Chromium and Firefox the close runs the page's `pagehide` and the note arrives. Playwright's
// WebKit closes the page without running it: the page says nothing, not even that it had nothing
// ready, and the note did not arrive in any of P5-29's runs, while K4 shows the same WebKit page
// sending as it goes. Safari closing a tab or an iPad being locked is a different path, so for
// WebKit the outcome is recorded here, not asserted; a real iPad is a manual check (the P5-29
// report).
test("K5. a note written just before its page is closed: whether the push left, per engine", async () => {
  // K4 left the page for the journal again; no navigation here — one while that page is still
  // starting cuts its requests off, which WebKit reports as a page error.
  await expectSyncLive(first);
  await expect(first.locator(".compose-card")).toBeVisible();
  const note = `Skrevet lige før låget gik i (${engine})`;
  await writeNote(note);
  const started = Date.now();
  const said = await closeAtOnce(first);
  const left = await onBoard(note)
    .waitFor({ state: "visible", timeout: 10_000 })
    .then(
      () => true,
      () => false,
    );
  saidHidden.push(...said);
  timings.push(
    `K5 (${engine}): the page was closed; ${left ? `the note on the board after ${Date.now() - started} ms` : "the note did not reach the board within 10 s"}; the page said: ${said.join(" | ") || "nothing"}`,
  );
  if (engine !== "webkit") {
    expect(left).toBe(true);
  }
  // The note left by the push made as the page went, not by the 300 ms timer: the page said so.
  expect(saidHidden).toContainEqual(expect.stringMatching(HIDDEN_PUSH));
});

test("K6. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
