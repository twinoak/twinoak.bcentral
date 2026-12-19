// More than one open operation (P5-27, docs/open-questions.md 4.39). One operation is open at a
// time, but the rule is each device's own: two tablets that are apart each make one, and the
// merged journal holds two. Nothing is refused and nothing is merged; the screens say there are
// two, one rule says which is *the* open one (the one open the longest; contract/
// sync-protocol.md, "More than one open operation"), and closing one puts it right.
//
// Two browsers on one hub, under the header it serves with every refusal recorded (support.ts,
// `watchPolicy`). The second is taken off the network, each creates an operation of the same
// name, and the second comes back. Then a third browser is let in after one was closed: it reads
// it as closed (P5-23's first follow-up).
//
// The hub is `short` (docker-compose.e2e.yml): an association of its own, vouching codes that
// live 20 s. This spec runs before screens.spec.ts and smoke.spec.ts, which share one operation
// on the same hub, so it leaves none open: its last step closes the last one, closes that page at
// once (P5-29: the page pushes what it holds as it goes, with keepalive), and waits until another
// browser has heard it. Step O4 also has a board in a second tab of the first browser (P5-29).
import { expect, test, type BrowserContext, type Page, type Route } from "@playwright/test";
import {
  SHORT_URL,
  changeIncidentState,
  closeAtOnce,
  composeLogs,
  everyFrameUntil,
  contextOptions,
  createIncident,
  da,
  endPolicyWatch,
  enrolAdmin,
  enrolWithCode,
  expectBoard,
  expectSyncLive,
  dropScreenshotRefusals,
  failOnRefusals,
  mintInvitation,
  prepareContext,
  takeRefusals,
  watchPolicy,
} from "./support";

test.describe.configure({ mode: "serial" });

const NAME = "Strømsvigt på Nørregade";
const CODE_COUNTDOWN = /0:(1[5-9]|20)/;

interface HubIncident {
  id: string;
  name: string;
  createdAt: string;
}

let firstContext: BrowserContext;
let secondContext: BrowserContext;
let lateContext: BrowserContext;
let boardContext: BrowserContext;
let first: Page;
let second: Page;
let board: Page;
let late: Page;
// The board in a second tab of the first browser (P5-29: P5-27 saw it keep the line once).
let firstBoard: Page | undefined;
// The two operations by the rule, read off the hub in step O3: the one open the longest, and
// the other.
let longest: HubIncident;
let other: HubIncident;
const pageErrors: string[] = [];
const timings: string[] = [];

test.beforeAll(async ({ browser }, testInfo) => {
  const options = { ...contextOptions(testInfo), baseURL: SHORT_URL };
  firstContext = await browser.newContext(options);
  secondContext = await browser.newContext(options);
  lateContext = await browser.newContext(options);
  boardContext = await browser.newContext(options);
  for (const [context, name, operator] of [
    [boardContext, "board", "Tavle"],
    [firstContext, "first", "Første"],
    [secondContext, "second", "Anden"],
    [lateContext, "late", "Sent"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  first = await firstContext.newPage();
  second = await secondContext.newPage();
  late = await lateContext.newPage();
  board = await boardContext.newPage();
  for (const [name, page] of [
    ["first", first],
    ["second", second],
    ["late", late],
    ["board", board],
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
    ["first", first],
    ["second", second],
    ["board", board],
    ["late", late],
    ["first board tab", firstBoard],
  ] as const) {
    if (page === undefined || page.isClosed()) {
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
  await lateContext?.close();
  await boardContext?.close();
});

// The operations of this spec's name as the hub holds them, read with the page's session.
async function hubOperations(page: Page): Promise<HubIncident[]> {
  const all = await page.evaluate(async () => {
    const response = await fetch("/sync/incidents", { credentials: "include" });
    const body = (await response.json()) as {
      incidents?: { id: string; name: string; createdAt: string }[];
    };
    return (body.incidents ?? []).map(({ id, name, createdAt }) => ({ id, name, createdAt }));
  });
  return all.filter((incident) => incident.name === NAME);
}

// The time an operation has been open since as the page says it (lib/openOperations.ts,
// `formatOpenSince`, on the same day): formatted by the page's own engine, in the page's zone.
function sinceText(page: Page, timestamp: string): Promise<string> {
  return page.evaluate(
    (at) => new Date(at).toLocaleTimeString("da", { timeStyle: "medium" }),
    timestamp,
  );
}

// What keeps a browser apart from the hub: its sync rounds and its event stream.
const isSyncRequest = (url: URL): boolean =>
  url.pathname.startsWith("/sync/") || url.pathname === "/events";
const refuseRequest = (route: Route): Promise<void> => route.abort("internetdisconnected");

async function openSwitcher(page: Page): Promise<void> {
  await page.locator("[data-incident-state] button.chip").click();
  await expect(page.locator("[data-incident-state] .popover")).toBeVisible();
}

const openOptions = (page: Page) =>
  page.locator('#incident-select optgroup[data-incident-group="open"] option');
const closedOptions = (page: Page) =>
  page.locator('#incident-select optgroup[data-incident-group="closed"] option');

test("O1. two devices are let in on one hub, and no operation is open", async () => {
  await enrolAdmin(first, "E2E to indsatser 1");
  await expectSyncLive(first);
  const code = await mintInvitation(first, CODE_COUNTDOWN);
  await enrolWithCode(second, code, "E2E to indsatser 2");
  await expectSyncLive(second);
  expect(await hubOperations(first)).toEqual([]);
  await openSwitcher(first);
  await expect(first.locator("#incident-new")).toBeVisible();
  await expect(first.locator("[data-incident-state] .popover [data-one-open]")).toHaveCount(0);
  await first.keyboard.press("Escape");
});

test("O2. the second is apart from the hub; each creates an operation of the same name", async () => {
  // Kept from the hub by refusing its sync and event requests, then loading the page anew: the
  // browser's own "offline" leaves an event stream that is already open in place, and the first
  // one's operation came through it.
  await secondContext.route(isSyncRequest, refuseRequest);
  await second.reload();
  await expect(second.locator("[data-incident-state] button.chip")).toBeVisible();
  await createIncident(first, NAME, false);
  await expect.poll(async () => (await hubOperations(first)).length).toBe(1);
  const [mine] = await hubOperations(first);
  // The two are told apart by the time to the second: the second one is made in a later second
  // (an expectation polled on the clock, not a sleep of a guessed length).
  await expect
    .poll(() => Date.now() - Date.parse(mine!.createdAt), { intervals: [100] })
    .toBeGreaterThan(1_100);
  // The second browser has not heard of it, so its own rule lets it create one.
  await createIncident(second, NAME, false);
  await expect(second.locator("[data-several-open]")).toHaveCount(0);
  await expect(first.locator("[data-several-open]")).toHaveCount(0);
  expect(await hubOperations(first)).toHaveLength(1);
});

test("O3. after the sync both browsers say there are two, with both times, and list both under Open; the board shows the one open the longest", async () => {
  const started = Date.now();
  await secondContext.unroute(isSyncRequest, refuseRequest);
  await expectSyncLive(second, 60_000);
  // The hub took the second one as it is: nothing refused, nothing merged.
  await expect.poll(async () => (await hubOperations(first)).length, { timeout: 60_000 }).toBe(2);
  const both = await hubOperations(first);
  // The rule (sync-protocol.md): neither was closed, so each has been open since its createdAt;
  // the earlier instant, equal instants by the lower id.
  [longest, other] = [...both].sort(
    (a, b) =>
      Date.parse(a.createdAt) - Date.parse(b.createdAt) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
  ) as [HubIncident, HubIncident];
  expect(Date.parse(other.createdAt)).toBeGreaterThan(Date.parse(longest.createdAt));

  for (const page of [first, second]) {
    const longestSince = await sinceText(page, longest.createdAt);
    const otherSince = await sinceText(page, other.createdAt);
    expect(longestSince).not.toBe(otherSince);
    // The journal page: one line, both times, the one open the longest first.
    const line = page.locator("main [data-several-open]");
    await expect(line).toBeVisible({ timeout: 30_000 });
    await expect(line).toHaveAttribute("data-several-open", "2");
    await expect(line).toHaveClass(/msg-warn/);
    await expect(line).toContainText(longestSince);
    await expect(line).toContainText(otherSince);
    const text = (await line.textContent()) ?? "";
    expect(text.indexOf(longestSince)).toBeLessThan(text.indexOf(otherSince));
    expect(text.split(NAME)).toHaveLength(3);

    // The switcher: the same line; both under Open, the open one first, none under Closed.
    await openSwitcher(page);
    await expect(page.locator("[data-incident-state] .popover [data-several-open]")).toContainText(
      otherSince,
    );
    await expect(openOptions(page)).toHaveCount(2);
    await expect(openOptions(page).nth(0)).toHaveAttribute("value", longest.id);
    await expect(openOptions(page).nth(1)).toHaveAttribute("value", other.id);
    await expect(openOptions(page).nth(0)).toContainText(longestSince);
    await expect(openOptions(page).nth(1)).toContainText(otherSince);
    await expect(closedOptions(page)).toHaveCount(0);
    // Create stays refused, and the sentence names the open operation by the rule, with its time.
    await expect(page.locator("#incident-new")).toHaveCount(0);
    const sentence = page.locator("[data-incident-state] .popover [data-one-open]").last();
    await expect(sentence).toHaveAttribute("data-one-open", longest.id);
    await expect(sentence).toContainText(longestSince);
    await page.keyboard.press("Escape");
  }
  timings.push(
    `O3: both browsers said "two open" ${Date.now() - started} ms after the second came back`,
  );

  // Each browser is still in the operation it created: each can be selected, and closed.
  await expect(first.locator(".compose-card")).toBeVisible();
  await expect(second.locator(".compose-card")).toBeVisible();

  // The board is a browser of its own, as on the wall: the one open the longest, and the line.
  const boardCode = await mintInvitation(first, CODE_COUNTDOWN);
  await enrolWithCode(board, boardCode, "E2E to indsatser tavle");
  await board.goto("/#/board");
  await expectBoard(board, "live");
  await expect(board.locator("[data-board-incident]")).toHaveAttribute(
    "data-board-incident",
    longest.id,
  );
  await expect(board.locator("[data-board-incident]")).toHaveText(NAME);
  const boardLine = board.locator("[data-board] [data-several-open]");
  await expect(boardLine).toBeVisible();
  await expect(boardLine).toHaveAttribute("data-cut", "true");
  await expect(boardLine).toContainText(await sinceText(board, longest.createdAt));
  // One line, cut: the text does not wrap, and what does not fit ends in an ellipsis.
  const cut = await boardLine.locator(".several-open-text").evaluate((element) => {
    const style = getComputedStyle(element);
    return { wrap: style.whiteSpace, overflow: style.textOverflow };
  });
  expect(cut).toEqual({ wrap: "nowrap", overflow: "ellipsis" });
});

test("O4. one is closed in one browser: the line is gone in both, and the sentence under Create names the one still open", async () => {
  // A board in a second tab of the first browser (P5-29, P5-27's "seen once"): the two tabs share
  // one database, and the journal tab's stream may store the close before the board tab's
  // stream brings it — which the board tab's merge then calls known. It hears it from the other
  // tab (app/src/sync/otherTabs.ts).
  firstBoard = await firstContext.newPage();
  firstBoard.on("pageerror", (error) => pageErrors.push(`first board tab: ${error.message}`));
  await firstBoard.goto("/#/board");
  await expectBoard(firstBoard, "live");
  await expect(firstBoard.locator("[data-board] [data-several-open]")).toBeVisible();
  // The second browser is in the operation it made — the one that should not be open.
  await openSwitcher(second);
  await expect(second.locator("#incident-select")).toHaveValue(other.id);
  await second.keyboard.press("Escape");
  const started = Date.now();
  await changeIncidentState(second, "Oprettet to gange");
  await expect(second.locator("[data-several-open]")).toHaveCount(0);
  await expect(first.locator("[data-several-open]")).toHaveCount(0);
  await expect(board.locator("[data-several-open]")).toHaveCount(0);
  // Well inside the 20 s P5-27 saw it stay: the other tab's word comes within 100 ms of its store.
  await expect(firstBoard.locator("[data-several-open]")).toHaveCount(0, { timeout: 10_000 });
  timings.push(
    `O4: the line was gone in both browsers, and on the board in the first browser's second tab, ${Date.now() - started} ms after the close`,
  );
  await firstBoard.close();

  for (const page of [first, second]) {
    await openSwitcher(page);
    await expect(openOptions(page)).toHaveCount(1);
    await expect(openOptions(page)).toHaveAttribute("value", longest.id);
    // Alone again, an open operation is its name and nothing else.
    await expect(openOptions(page)).toHaveText(NAME);
    await expect(closedOptions(page)).toHaveCount(1);
    await expect(closedOptions(page)).toHaveAttribute("value", other.id);
    await expect(page.locator("#incident-new")).toHaveCount(0);
    const sentence = page.locator("[data-incident-state] .popover [data-one-open]").last();
    await expect(sentence).toHaveAttribute("data-one-open", longest.id);
    await expect(sentence).toHaveText(da["journal.incident.oneOpen"]!.replace("{name}", NAME));
    await page.keyboard.press("Escape");
  }
  // The closed one reads closed where it is shown; the open one keeps its compose card.
  await expect(second.locator("[data-incident-closed]")).toBeVisible();
  await expect(first.locator(".compose-card")).toBeVisible();
  await expect(board.locator("[data-board-incident]")).toHaveAttribute(
    "data-board-incident",
    longest.id,
  );
  // Nothing was merged and nothing went away: the hub still holds both.
  expect((await hubOperations(first)).map((incident) => incident.id).sort()).toEqual(
    [longest.id, other.id].sort(),
  );
});

test("O5. a browser let in after an operation was closed reads it as closed; with none open it is offered a new one", async () => {
  const code = await mintInvitation(first, CODE_COUNTDOWN);
  await enrolWithCode(late, code, "E2E to indsatser 3");
  await expectSyncLive(late);
  await openSwitcher(late);
  await expect(closedOptions(late)).toHaveCount(1);
  await expect(closedOptions(late)).toHaveAttribute("value", other.id);
  await expect(openOptions(late)).toHaveCount(1);
  await expect(openOptions(late)).toHaveAttribute("value", longest.id);
  await expect(late.locator("[data-incident-state] .popover [data-one-open]")).toHaveAttribute(
    "data-one-open",
    longest.id,
  );
  await expect(late.locator("[data-several-open]")).toHaveCount(0);
  await late.keyboard.press("Escape");

  // The last one is closed where it is in use, and that browser's page is closed at once — the
  // lid shut, well inside the 300 ms after which a visible page pushes (P5-29, 4.45). The page
  // sends the close as it goes; the late browser reads the operation as closed and is offered a
  // new one.
  await first.locator("[data-incident-state] button.chip").click();
  await first.locator("#incident-reason").fill("Strømmen er tilbage");
  await first.locator("#incident-reason").locator("..").locator("..").getByRole("button").click();
  // The reason field goes once the close is stored; the page is closed in the next frame.
  await everyFrameUntil(first, () => {
    const field = document.querySelector("#incident-reason");
    return field === null || field.getClientRects().length === 0;
  });
  const started = Date.now();
  const hidden = await closeAtOnce(first);
  await openSwitcher(late);
  await expect(late.locator("#incident-new")).toBeVisible();
  await expect(late.locator("[data-incident-state] .popover [data-one-open]")).toHaveCount(0);
  await expect(openOptions(late)).toHaveCount(0);
  await expect(closedOptions(late)).toHaveCount(2);
  await late.locator("#incident-select").selectOption(longest.id);
  await expect(late.locator("[data-incident-closed]")).toBeVisible();
  await expect(board.locator("[data-board-incident]")).toHaveText(da["board.noIncident"]!);
  timings.push(
    `O5: the close, from a page closed at once, was heard by another browser after ${Date.now() - started} ms; the page said: ${hidden.join(" | ") || "nothing"}`,
  );
  expect(hidden).toContainEqual(
    expect.stringMatching(/page hidden: pushing \d+ objects .* with keepalive/),
  );
});

test("O6. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
