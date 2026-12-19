// The phase-4 walkthrough as a script (P4-07): a hub container, the fake companion, two browser
// contexts — A and B, two laptops at the table — and assertions on what each screen shows. The
// steps are one story in order (serial: a failed step skips the rest), each a test of its own
// so a break reads by name in the report. Every wait is a Playwright expectation polled on the
// DOM: the hub's SSE events land in the store and the rows re-render, and the test asserts the
// rendered state with an explicit timeout; there is no sleep. The fake is driven over its
// control port (hub/BCentral.Hub.FakeCompanion, `--control-port`); the hub container is stopped
// and started with docker compose. Step 1a (P5-15) pairs the box — still without a journal, and
// started under another association id than the internet hub's — in the portal; steps 10–12
// (P4-12) add a third context, C, a laptop at home: the test plays the
// box agent by writing the uplink flag into the box's status.json, and a note typed at the
// table reaches C within 90 s of the uplink coming up — and one typed at home reaches the table.
// D (P5-07) is the projector: a fourth context on #/board that nobody touches after it was let in,
// asserted along the story (its chips, the assignments, the band while the box is away). It is
// let in before the pairing (P5-23), so step 1a sees the board load itself again for the internet
// hub. Step 12c is the two-hub failover: the box stops, B moves to the internet hub, and what B
// writes there is on the box once it is back — and on the wall, once the staff password is typed
// there, straight from the internet hub.
//
// Every context runs under the hubs' Content-Security-Policy and records what its browser
// refuses (P5-23, support.ts): the pages loaded before the pairing are refused the other hub
// until they are loaded again — declared where it happens, by directive and origin — and any
// other refusal fails the step it happened in.
//
// The stack is e2e/docker-compose.e2e.yml, brought up by e2e/run.mjs (`npm run e2e`); this file
// can also be run against a stack that is already up with `npm run e2e:test`. The helpers every
// spec shares are in e2e/support.ts (P4-17 added uninvited.spec.ts beside this one).
import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import {
  INTERNET_URL,
  STAFF_PASSWORD,
  addNote,
  addRadioContact,
  associationOf,
  changeIncidentState,
  chip,
  chipLabel,
  compose,
  composeLogs,
  contextOptions,
  createIncident,
  da,
  describeRefusal,
  deviceIdOf,
  endPolicyWatch,
  enrolAdmin,
  enrolWithCode,
  expectBoard,
  expectPeerLine,
  expectRadio,
  expectRefusal,
  expectSyncLive,
  expectedRefusals,
  dropScreenshotRefusals,
  failOnRefusals,
  fake,
  hubVerify,
  incidentNames,
  me,
  mintInvitation,
  pairInPortal,
  pairingCode,
  pickIncident,
  prepareContext,
  sendMeshCore,
  setUplink,
  slot,
  takeRefusals,
  timelineRow,
  watchPolicy,
} from "./support";

// The fake companion's three contacts: 0x10 + n repeated 32 times (FakeCompanion Program.cs).
const RADIOS = [
  ["Hans", "10".repeat(32)],
  ["Peter", "11".repeat(32)],
  ["Anne", "12".repeat(32)],
] as const;
// The ids docker-compose.e2e.yml starts the two hubs with (P5-15): two associations.
const BOX_ASSOCIATION = "01JEJ00000000000000000E2E1";
const INTERNET_ASSOCIATION = "01JEJ00000000000000000E2E4";
const INCIDENT = "Gennemgang fase 4";
const DRILL = "Stormflodsøvelse";
const ORDER = "Meld status for Søndergade";
const INCOMING = "Nr 4 tørt nu";
const NOTE_B = "Bo noterer: pumpen er på vej";
const NOTE_OFFLINE = "Bo noterer offline: boksen er væk";
const TO_ALL = "Meld status for jeres vej inden 21:00";
const DRILL_ORDER = "Meld status";
const BY_COURIER = "Sluk hovedhanen i nr 12";
const NOTE_TO_INTERNET = "Anne noterer: skal også nå internet-hubben";
const NOTE_FROM_INTERNET = "Carl noterer hjemmefra: set på internet-hubben";
const NOTE_FAILOVER = "Bo noterer via internet-hubben: boksen er slukket";

// --- the walkthrough ----------------------------------------------------------------------

test.describe.configure({ mode: "serial" });

let contextA: BrowserContext;
let contextB: BrowserContext;
// C: a laptop at home, a client of the internet hub (P4-12).
let contextC: BrowserContext;
// D: the projector in the staff room, on #/board (P5-07).
let contextD: BrowserContext;
let a: Page;
let b: Page;
let c: Page;
let d: Page;
const pageErrors: string[] = [];
const consoleErrorsB: string[] = [];
// Timings worth reading in the report: how long each promised event took.
const timings: string[] = [];
// Ends B's expected refusal (declared at the pairing in step 1a, ended at B's reload in 12c).
let endRefusedB: () => void = () => undefined;

// The page asks for the internet hub's identity document, as the failover's first request
// would: "answered 200", or "refused: TypeError" when the browser stopped the request.
function reach(page: Page): Promise<string> {
  return page.evaluate(async (url) => {
    try {
      const response = await fetch(`${url}/.well-known/bcentral-hub.json`);
      return `answered ${response.status}`;
    } catch (error) {
      return `refused: ${error instanceof Error ? error.name : String(error)}`;
    }
  }, INTERNET_URL);
}

test.beforeAll(async ({ browser }, testInfo) => {
  const options = contextOptions(testInfo);
  // Every browser enforces the page's Content-Security-Policy, as a real one does (P5-16,
  // P5-23), and what it refuses is recorded (support.ts, `watchPolicy`): a refusal no step said
  // it expects fails the step it happened in. A, B and the projector are loaded before the
  // pairing, so their pages may not talk to the internet hub until they are loaded again —
  // steps 1a and 12c say so, by directive and origin.
  contextA = await browser.newContext(options);
  contextB = await browser.newContext(options);
  contextC = await browser.newContext({ ...options, baseURL: INTERNET_URL });
  contextD = await browser.newContext({ ...options, viewport: { width: 1920, height: 1080 } });
  for (const [context, name, operator] of [
    [contextA, "A", "Anne"],
    [contextB, "B", "Bo"],
    [contextC, "C", "Carl"],
    [contextD, "D", "Tavlen"],
  ] as const) {
    await watchPolicy(context, name);
    await prepareContext(context, operator);
  }
  a = await contextA.newPage();
  b = await contextB.newPage();
  c = await contextC.newPage();
  d = await contextD.newPage();
  a.on("pageerror", (error) => pageErrors.push(`A: ${error.message}`));
  b.on("pageerror", (error) => pageErrors.push(`B: ${error.message}`));
  c.on("pageerror", (error) => pageErrors.push(`C: ${error.message}`));
  d.on("pageerror", (error) => pageErrors.push(`D: ${error.message}`));
  // What B's browser says went wrong (P5-16): a failed step reads better with the browser's
  // own words beside the screens.
  b.on("console", (message) => {
    if (message.type() === "error") {
      consoleErrorsB.push(message.text());
    }
  });
});

test.afterEach(async ({}, testInfo) => {
  const unexpected = takeRefusals();
  const failedAlready = testInfo.status !== testInfo.expectedStatus;
  if (!failedAlready && unexpected.length === 0) {
    return;
  }
  for (const [name, page] of [
    ["A", a],
    ["B", b],
    ["C", c],
    ["D", d],
  ] as const) {
    const file = testInfo.outputPath(`${name}.png`);
    await page.screenshot({ path: file, fullPage: true });
    await testInfo.attach(`screen ${name}`, { path: file, contentType: "image/png" });
  }
  await testInfo.attach("B's console errors", {
    body: consoleErrorsB.join("\n"),
    contentType: "text/plain",
  });
  for (const line of consoleErrorsB) {
    console.log(`B console: ${line}`);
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
  await contextA?.close();
  await contextB?.close();
  await contextC?.close();
  await contextD?.close();
});

test("1. two contexts log in: A as the first device, B with A's invitation code", async () => {
  await enrolAdmin(a, "E2E A (admin)");
  await expectSyncLive(a);
  await expectRadio(a, "connected");
  const code = await mintInvitation(a);
  await enrolWithCode(b, code, "E2E B");
  await expectSyncLive(b);
  await expectRadio(b, "connected");
});

// The projector is switched on with the rest of the table, before anyone pairs the box (P5-23):
// its page is loaded with a policy that names no other hub, which is what step 1a's reload is
// about. Nothing is on the wall yet but the chips.
test("1'. the projector's browser is let in with a code, before the pairing, and shows the board, live", async () => {
  await enrolWithCode(d, await mintInvitation(a), "E2E tavlen");
  await d.goto("/#/board");
  await expectBoard(d, "live");
  await expect(d.locator("[data-board-incident]")).toHaveText(da["board.noIncident"]!);
  await expectRadio(d, "connected");
  await expect(d.locator("[data-board-refused]")).toHaveCount(0);
});

// The association id travels with the pairing (P5-15): the two hubs of the stack start as two
// associations, and the box — paired before it is taken into use, as the portal says — takes the
// internet hub's id. A and B were let in under the box's first id and stay in. From here the
// table knows two hubs; the uplink flag says down until step 11, so nothing crosses yet.
//
// The pages at the table were loaded before the pairing, and a page keeps the policy it was
// loaded with (P5-16): each browser refuses its page the internet hub — the one refusal this
// walkthrough expects, `connect-src` for the internet hub's origin — until the page is loaded
// again. The wall loads itself again, once; A presses Reload on the notice; B leaves the notice
// standing until step 12c.
test("1a. the box, still without a journal, is paired in the portal and takes the internet hub's association id; A and B stay logged in; the board reloads itself once", async () => {
  // C's browser opens the internet hub (nobody is let in there yet): its identity is public.
  await c.goto("/#/journal");
  await expect(c.locator("[data-enrol-card]")).toBeVisible();
  expect(await associationOf(a)).toBe(BOX_ASSOCIATION);
  expect(await associationOf(c)).toBe(INTERNET_ASSOCIATION);
  expect((await me(b)).associationId).toBe(BOX_ASSOCIATION);
  const deviceA = await deviceIdOf(a);
  const deviceB = await deviceIdOf(b);
  const why = "the page was loaded before the pairing: its policy does not name the internet hub";
  const refusedA = expectRefusal("A", "connect-src", INTERNET_URL, why);
  endRefusedB = expectRefusal("B", "connect-src", INTERNET_URL, why);
  const refusedD = expectRefusal("D", "connect-src", INTERNET_URL, why);
  const boardLoaded = d.waitForEvent("load", { timeout: 60_000 });
  // The code from the internet hub's CLI, typed by the box's admin (A) under Settings → Box;
  // the card says before Pair that the box will join the internet hub's association.
  const code = pairingCode();
  const paired = Date.now();
  await pairInPortal(a, INTERNET_URL, code, "willJoin");
  // The agent says the uplink is down: no round runs.
  setUplink(false);
  // Both hubs now name the same id, the internet hub's own.
  expect(await associationOf(a)).toBe(INTERNET_ASSOCIATION);
  expect(await associationOf(c)).toBe(INTERNET_ASSOCIATION);
  await expect(a.locator('[data-pair-advice="willJoin"]')).toHaveCount(0);

  // The wall (P5-16, P5-23): the box's `peer` event gave it the new hub, its browser refused
  // the page that hub, and the board fetched the document afresh and loaded itself again —
  // once, with nobody near it. The page it is now may reach the internet hub, and says nothing.
  await boardLoaded;
  await expectBoard(d, "live", 60_000);
  await expect
    .poll(() => expectedRefusals("D").length, { timeout: 30_000 })
    .toBeGreaterThanOrEqual(1);
  const refusalD = expectedRefusals("D")[0]!;
  expect(refusalD.directive).toBe("connect-src");
  expect(refusalD.blocked).toContain(new URL(INTERNET_URL).host);
  expect(await d.evaluate(() => localStorage.getItem("bcentral.reloadedFor"))).toContain(
    INTERNET_URL,
  );
  refusedD();
  expect(await reach(d)).toBe("answered 200");
  await expect(d.locator("[data-board-refused]")).toHaveCount(0);
  timings.push(
    `step 1a: the board was refused the internet hub (${describeRefusal(refusalD)}) and had loaded itself again ${Date.now() - paired} ms after Pair was pressed`,
  );

  // A, the admin who paired, is told to load the page again and does.
  await a.goto("/#/journal");
  await expect(a.locator("[data-reload-notice]")).toContainText(da["sync.reloadForHub"]!);
  await a.locator("[data-reload-notice] button").click();
  await expect(a.locator("[data-reload-notice]")).toHaveCount(0, { timeout: 30_000 });
  await expectSyncLive(a, 60_000);
  refusedA();
  expect(await reach(a)).toBe("answered 200");

  // Nobody was logged out: the same devices, the same sessions, under the id the box took.
  for (const [page, deviceId] of [
    [a, deviceA],
    [b, deviceB],
  ] as const) {
    await expectSyncLive(page, 60_000);
    await expect(page.locator("[data-enrol-card]")).toHaveCount(0);
    expect(await me(page)).toMatchObject({
      authenticated: true,
      associationId: INTERNET_ASSOCIATION,
      deviceId,
    });
  }
  // A live client learns the new hub at once (P5-16): B pressed nothing — the box's `peer` event
  // had it read /auth/me again — and its hub list has the internet hub. B's page was loaded
  // before the pairing, so it says that it must be loaded again to be able to switch; nothing
  // reloads by itself under someone's hands.
  await expect
    .poll(() => b.evaluate(() => localStorage.getItem("bcentral.hubs")), { timeout: 30_000 })
    .toContain(INTERNET_URL);
  await expect(b.locator("[data-reload-notice]")).toContainText(da["sync.reloadForHub"]!);
});

test("1b. A opens the incident and binds the fake's three radios; B sees both", async () => {
  await createIncident(a, INCIDENT, false);
  for (const [label, publicKey] of RADIOS) {
    await addRadioContact(a, label, publicKey);
  }
  await a.goto("/#/journal");
  await expect(a.locator(".compose-card")).toBeVisible();
  await pickIncident(b, INCIDENT);
  // The register reached B: the MeshCore tab lists the three radios.
  await b.getByRole("tab", { name: da["journal.compose.title"]! }).click();
  for (const [label] of RADIOS) {
    await expect(b.locator("#send-recipient option", { hasText: label })).toBeAttached();
  }
});

test("1c. the board, untouched since it loaded itself again, shows the incident, live", async () => {
  // Each wait is timed (P5-28: the step took 21–23 s, and the report names which wait it was).
  const waits: string[] = [];
  let mark = Date.now();
  const lap = (what: string) => {
    waits.push(`${what} ${Date.now() - mark} ms`);
    mark = Date.now();
  };
  await expectBoard(d, "live");
  lap("live");
  await expect(d.locator("[data-board-incident]")).toHaveText(INCIDENT);
  lap("incident");
  await expectRadio(d, "connected");
  lap("radio");
  // The clock is the box's from the stream's first heartbeat: one when the stream opens, then
  // every 15 s whatever else it carries (P5-29; before, the first came 15 s after the last
  // event, and this wait was 15.1 s in P5-28's run).
  await expect(d.locator('[data-board-clock="hub"]')).toBeVisible({ timeout: 30_000 });
  lap("clock");
  // Three radios nobody has heard from yet.
  await expect(d.locator("[data-board-quiet] [data-register-id]")).toHaveCount(RADIOS.length);
  lap("quiet radios");
  timings.push(`step 1c: ${waits.join(", ")}`);
});

test("2. A sends to Hans: both see sent, then delivered", async () => {
  const started = Date.now();
  await sendMeshCore(a, "Hans", ORDER);
  await expect(slot(timelineRow(a, ORDER), "sent")).toHaveAttribute("data-shape", "filled");
  const sentA = Date.now() - started;
  await expect(slot(timelineRow(b, ORDER), "sent")).toHaveAttribute("data-shape", "filled");
  const sentB = Date.now() - started;
  await expect(slot(timelineRow(a, ORDER), "delivered")).toHaveAttribute("data-shape", "filled");
  const deliveredA = Date.now() - started;
  await expect(slot(timelineRow(b, ORDER), "delivered")).toHaveAttribute("data-shape", "filled");
  const deliveredB = Date.now() - started;
  timings.push(
    `step 2: sent on A after ${sentA} ms, on B ${sentB} ms; delivered on A ${deliveredA} ms, on B ${deliveredB} ms`,
  );
  const boardRow = d.locator("[data-board-latest] > li", { hasText: ORDER });
  await expect(slot(boardRow, "delivered")).toHaveAttribute("data-shape", "filled");
  // The fake received the text as typed (no drill prefix, text-protocol.md v2).
  const sends = await fake("sends");
  expect(sends).toHaveLength(1);
  // The fake names the recipient by the 6-byte key prefix the wire carries.
  expect(sends[0]).toMatch(new RegExp(`^to 101010101010… attempt 0 at \\d+: ${ORDER}$`));
});

test("3. the fake injects an incoming text: both show the incoming row within 2 s", async () => {
  const answer = await fake(`msg ${INCOMING}`);
  expect(answer).toEqual([`queued from Hans: ${INCOMING}`]);
  const deadline = Date.now() + 2_000;
  const rowA = timelineRow(a, INCOMING);
  await expect(rowA).toBeVisible({ timeout: Math.max(1, deadline - Date.now()) });
  const seenA = 2_000 - (deadline - Date.now());
  const rowB = timelineRow(b, INCOMING);
  await expect(rowB).toBeVisible({ timeout: Math.max(1, deadline - Date.now()) });
  const seenB = 2_000 - (deadline - Date.now());
  await expect(rowA).toHaveAttribute("data-type", "message_in");
  await expect(rowB).toHaveAttribute("data-type", "message_in");
  await expect(d.locator("[data-board-latest] > li", { hasText: INCOMING })).toBeVisible();
  timings.push(`step 3: incoming row on A after ${seenA} ms, on B ${seenB} ms`);
});

test("4. B types a note: A sees it", async () => {
  const started = Date.now();
  await addNote(b, NOTE_B);
  await expect(timelineRow(b, NOTE_B)).toBeVisible();
  await expect(timelineRow(a, NOTE_B)).toBeVisible();
  await expect(timelineRow(a, NOTE_B)).toHaveAttribute("data-type", "note");
  timings.push(`step 4: B's note on A after ${Date.now() - started} ms`);
});

test("5. A sends to all three: both see one batch row draining to 3/3", async () => {
  await a.goto("/#/queue");
  await expect(a.locator(".queue-card")).toBeVisible();
  await a.getByRole("button", { name: da["queue.compose.all"]!, exact: true }).click();
  await a.locator("#batch-text").fill(TO_ALL);
  const started = Date.now();
  await a.locator("#batch-text").press("Control+Enter");
  await a.goto("/#/journal");
  const batchA = a.locator('.timeline .rows > li[data-type="batch"]');
  const batchB = b.locator('.timeline .rows > li[data-type="batch"]');
  await expect(batchA).toHaveCount(1);
  await expect(batchB).toHaveCount(1);
  await expect(batchA).toContainText(TO_ALL);
  await expect(batchB).toContainText(TO_ALL);
  // Draining: the first reading of the delivered count is below the total (the fake acks a
  // second after each SENT, the hub waits its gap between transmissions) …
  const firstReading = await slot(batchA, "delivered").textContent();
  expect(firstReading).not.toBe("3/3");
  // … and then every recipient is reached, on both screens.
  await expect(slot(batchA, "sent")).toHaveText("3/3");
  await expect(slot(batchA, "delivered")).toHaveText("3/3");
  await expect(slot(batchB, "sent")).toHaveText("3/3");
  await expect(slot(batchB, "delivered")).toHaveText("3/3");
  timings.push(
    `step 5: batch of 3 drained on both after ${Date.now() - started} ms (first delivered reading ${firstReading})`,
  );
  const sends = await fake("sends");
  expect(sends).toHaveLength(4);
  expect(
    sends
      .slice(1)
      .map((line) => line.slice(0, 17))
      .sort(),
  ).toEqual(["to 101010101010… ", "to 111111111111… ", "to 121212121212… "]);
});

// The table knows the internet hub since the pairing (step 1a), so "no hub" is both of them
// away: the box stopped, and the internet out of reach (step 12c is the box alone).
test("6. both hub containers stopped: both say not connected, B adds a note; started: A sees it", async () => {
  compose("stop", "hub", "internet");
  const stopped = Date.now();
  for (const page of [a, b]) {
    await expect(chip(page, "sync")).toHaveAttribute("data-tint", "danger", { timeout: 90_000 });
    await expect(chipLabel(page, "sync")).toHaveText(da["sync.offline"]!);
  }
  const noticed = Date.now() - stopped;
  // The wall says so across its width, and keeps the journal as it was.
  await expectBoard(d, "offline", 90_000);
  await expect(d.locator("[data-board-band]")).toContainText(da["board.offlineBand"]!);
  await expect(d.locator("[data-board-latest] > li", { hasText: ORDER })).toBeVisible();
  // The journal stays, and the MeshCore tab says why it cannot send.
  await expect(timelineRow(a, ORDER)).toBeVisible();
  await expect(a.locator("[data-send-disabled]")).toBeAttached();
  await addNote(b, NOTE_OFFLINE);
  await expect(timelineRow(b, NOTE_OFFLINE)).toBeVisible();
  await expect(timelineRow(a, NOTE_OFFLINE)).toHaveCount(0);
  compose("start", "internet", "hub");
  const started = Date.now();
  await expect(timelineRow(a, NOTE_OFFLINE)).toBeVisible({ timeout: 120_000 });
  const arrived = Date.now() - started;
  await expectSyncLive(a, 60_000);
  await expectSyncLive(b, 60_000);
  await expectBoard(d, "live", 60_000);
  await expect(d.locator("[data-board-latest] > li", { hasText: NOTE_OFFLINE })).toBeVisible();
  timings.push(
    `step 6: both chips said not connected ${noticed} ms after the stop; B's offline note reached A ${arrived} ms after the start`,
  );
});

test("7. the fake drops the companion link: both chips disconnected; it returns: connected", async () => {
  await expectRadio(a, "connected");
  await expectRadio(b, "connected");
  const down = await fake("down");
  expect(down[0]).toMatch(/^down: port 5000 closed/);
  const dropped = Date.now();
  await expectRadio(a, "disconnected", 30_000);
  await expectRadio(b, "disconnected", 30_000);
  await expectRadio(d, "disconnected", 30_000);
  const noticed = Date.now() - dropped;
  const up = await fake("up");
  expect(up[0]).toMatch(/^up: listening on/);
  const returned = Date.now();
  // The hub's reconnect backoff is 2, 5, 10, 30 s (P1-07's rule), so the chip can take a
  // while; it comes back without anyone touching the browser.
  await expectRadio(a, "connected", 90_000);
  await expectRadio(b, "connected", 90_000);
  await expectRadio(d, "connected", 90_000);
  timings.push(
    `step 7: disconnected on both ${noticed} ms after the drop; connected again ${Date.now() - returned} ms after the return`,
  );
});

// The GNSS fix and the reason behind it (P5-06, P5-17), read off the box hub's own API: the fake
// firmware reports a fix, then a receiver that is searching. The hub reads the firmware's
// protocol version when it connects, so each change of the fake is followed by a dropped link;
// a fix is `true` only at the second reading that sees it (the firmware's settle time), which
// is the hub's next minute.
test("7a. the companion's GNSS: a fix reads true with the reason fix; a searching receiver reads false, searching — on the hub's API and on the status page's GNSS row", async () => {
  test.setTimeout(300_000);
  type Clock = { gnssFix: boolean | null; gnssFixReason: string } | null;
  const companionClock = () =>
    a.evaluate(async () => {
      const response = await fetch("/radio/state", { credentials: "include" });
      const state = (await response.json()) as { companionClock: unknown };
      return state.companionClock;
    }) as Promise<Clock>;
  const relink = async (gnss: string) => {
    const said = await fake(`gnss ${gnss}`);
    expect(said[0]).toMatch(/^gnss: /);
    await fake("drop");
    // The link is back when the hub has read the clock on it: a new sampledAt.
    await expectRadio(a, "connected", 90_000);
  };

  // Before: this fake says nothing about a fix (protocol 7), and the hub says so.
  await expect.poll(companionClock, { timeout: 30_000 }).toMatchObject({
    gnssFix: null,
    gnssFixReason: "not_reported",
  });

  // The status page's GNSS row (P5-20) is the hub's reason put into the agent's `time` block:
  // the test plays the agent and writes one (the uplink stays down, as step 1a left it).
  setUplink(false, {
    time: { source: "rtc", stratum: 10, gnssFix: null, at: new Date().toISOString() },
  });
  const gnssRow = a.locator('[data-status-row="timeGnssFixReason"]');
  const expectGnssRow = async (reason: string) => {
    // A fresh load reads GET /box/status, with the hub's reading of the moment.
    await a.goto("/#/box/status");
    await a.reload();
    await expect(gnssRow).toHaveText(da[`box.gnss.reason.${reason}`]!, { timeout: 30_000 });
  };

  await relink("fix");
  const asked = Date.now();
  // Reported, not yet settled: the reason is there at the first reading.
  await expect
    .poll(async () => (await companionClock())?.gnssFixReason, { timeout: 60_000 })
    .toBe("fix");
  await expectGnssRow("fix");
  await expect.poll(companionClock, { timeout: 150_000, intervals: [2_000] }).toMatchObject({
    gnssFix: true,
    gnssFixReason: "fix",
  });
  const settled = Date.now() - asked;

  await relink("searching");
  await expect.poll(companionClock, { timeout: 90_000 }).toMatchObject({
    gnssFix: false,
    gnssFixReason: "searching",
  });
  await expectGnssRow("searching");
  await a.goto("/#/journal");

  // Back to the firmware the rest of the walkthrough runs against.
  await relink("unknown");
  await expect.poll(companionClock, { timeout: 90_000 }).toMatchObject({
    gnssFix: null,
    gnssFixReason: "not_reported",
  });
  await expectRadio(b, "connected", 90_000);
  await expectRadio(d, "connected", 90_000);
  timings.push(`step 7a: gnssFix was true ${settled} ms after the fake began to report a fix`);
});

// The rules of P5-03: a given-up radio message that went by courier instead is no longer
// undelivered anywhere, and closing a point releases the contact on it.
test("7b. a message given up while the radio is away goes by courier: off both lists; closing its point releases Peter", async () => {
  await fake("down");
  await expectRadio(a, "disconnected", 30_000);
  await sendMeshCore(a, "Peter", BY_COURIER);
  const card = a.locator("[data-undelivered]");
  await expect(card).toContainText(BY_COURIER);
  const boardUndelivered = d.locator('[data-board-col="undelivered"]');
  await expect(boardUndelivered).toContainText(BY_COURIER);
  // Give up by hand, with the reason, on the message's row.
  const row = timelineRow(a, BY_COURIER);
  await row.locator(".row-line").click();
  await row.getByRole("button", { name: da["send.manual.given_up"]!, exact: true }).click();
  await row.getByLabel(da["journal.manual.reason"]!).fill("Radioen er væk");
  await row.getByRole("button", { name: da["send.manual.given_up"]!, exact: true }).click();
  // Given up (before it was sent, so the cross is in Sent) is still undelivered: the card keeps
  // it, and the handover lists it.
  await expect(slot(row, "sent")).toHaveAttribute("data-shape", "cross");
  await expect(card).toContainText(BY_COURIER);
  await a.goto("/#/handover");
  const givenUp = a.locator('[data-list="givenUp"]');
  await givenUp.locator(".rows > li", { hasText: BY_COURIER }).locator(".row-line").click();
  await givenUp.getByRole("button", { name: da["handover.givenUp.courier"]!, exact: true }).click();
  await expect(a.locator("#manual-text")).toHaveValue(BY_COURIER);
  await a.locator("#manual-text").press("Control+Enter");
  await expect(givenUp).not.toContainText(BY_COURIER);
  await a.goto("/#/journal");
  await expect(timelineRow(a, BY_COURIER)).toBeVisible();
  for (const page of [a, b]) {
    await expect(page.locator("[data-undelivered]")).toBeVisible();
    await expect(page.locator("[data-undelivered]")).not.toContainText(BY_COURIER);
  }
  await expect(boardUndelivered).not.toContainText(BY_COURIER);
  // The courier copy opened a point: Peter is assigned to it, and its close releases him.
  const point = a.locator('[data-points] li[data-state="open"]', { hasText: BY_COURIER });
  await point.locator("[data-assign]").click();
  await point.locator("[data-assign-form] select").selectOption({ label: "Peter" });
  await point.locator("[data-assign-form] button[type=submit]").click();
  await expect(point.locator("[data-assigned]")).toHaveCount(1);
  // The wall shows who is on the point …
  const boardPoint = d.locator("[data-board-points] > li", { hasText: BY_COURIER });
  await expect(boardPoint.locator("[data-board-assigned] [data-assigned]")).toHaveCount(1);
  await expect(boardPoint.locator("[data-board-assigned]")).toContainText("Peter");
  await point.getByRole("button", { name: da["journal.points.close"]!, exact: true }).click();
  await point.getByLabel(da["journal.manual.reason"]!).fill("Buddet er tilbage");
  await point.getByRole("button", { name: da["journal.points.close"]!, exact: true }).click();
  await expect(point).toHaveCount(0);
  await a.getByRole("button", { name: da["journal.points.showClosed"]!, exact: true }).click();
  const closed = a.locator("[data-closed-points] > li", { hasText: BY_COURIER });
  await expect(closed).toBeVisible();
  await expect(closed.locator("[data-assigned]")).toHaveCount(0);
  // … and the closed point struck through, with nobody on it.
  await expect(boardPoint).toHaveAttribute("data-closed", "true");
  await expect(boardPoint.locator("[data-assigned]")).toHaveCount(0);
  await fake("up");
  await expectRadio(a, "connected", 90_000);
  await expectRadio(b, "connected", 90_000);
});

test("8. a drill incident: the fake receives the text with the ØVELSE prefix", async () => {
  await changeIncidentState(a, "Pause for a drill");
  await expect(a.locator('[data-incident-state="closed"]')).toBeVisible();
  await createIncident(a, DRILL, true);
  await expect(a.locator(".chip-drill")).toBeVisible();
  await sendMeshCore(a, "Hans", DRILL_ORDER);
  await expect(slot(timelineRow(a, DRILL_ORDER), "delivered")).toHaveAttribute(
    "data-shape",
    "filled",
  );
  const sends = await fake("sends");
  expect(sends).toHaveLength(5);
  expect(sends[4]).toMatch(new RegExp(`: ØVELSE ${DRILL_ORDER}$`));
  // The real incident's texts went out as typed.
  expect(sends[0]).toMatch(new RegExp(`: ${ORDER}$`));
  // The drill is closed and the operation reopened: one open at a time. The operation is picked
  // as the closed one it is (no compose card until it is reopened).
  await changeIncidentState(a, "Drill over");
  await pickIncident(a, INCIDENT, "closed");
  await changeIncidentState(a, "Back to the operation");
  await expect(a.locator('[data-incident-state="open"]')).toBeVisible();
  await expect(a.locator(".compose-card")).toBeVisible();
});

test("10. the box is paired with the internet hub (step 1a); while the uplink is down nothing crosses", async () => {
  await a.goto("/#/journal");
  await expectSyncLive(a);
  // The agent has said the uplink is down since the pairing: no round has run.
  setUplink(false);
  // C, at home, is the first device of the internet hub; it holds no incident of the table's.
  // Its page has been open since before the pairing (step 1a), so its policy does not name the
  // box, which the internet hub now lists: C is told to load the page again, and does.
  const refusedC = expectRefusal(
    "C",
    "connect-src",
    new URL(a.url()).origin,
    "the page was loaded before the pairing: its policy does not name the box",
  );
  await enrolAdmin(c, "E2E C (hjemme)");
  await expectSyncLive(c);
  await expect(c.locator("[data-reload-notice]")).toContainText(da["sync.reloadForHub"]!);
  await c.locator("[data-reload-notice] button").click();
  await expect(c.locator("[data-reload-notice]")).toHaveCount(0, { timeout: 30_000 });
  await expectSyncLive(c);
  refusedC();
  expect(await incidentNames(c)).toEqual([]);
  // A types the note the internet hub must get once the uplink is up; B, at the table, sees it.
  await pickIncident(a, INCIDENT);
  await addNote(a, NOTE_TO_INTERNET);
  await expect(timelineRow(a, NOTE_TO_INTERNET)).toBeVisible();
  await expect(timelineRow(b, NOTE_TO_INTERNET)).toBeVisible();
  // Five seconds later the internet hub still has nothing of the table's, and the box's sync
  // chip says why: waiting for the uplink.
  await c.waitForTimeout(5_000);
  expect(await incidentNames(c)).toEqual([]);
  await expectPeerLine(a, da["sync.peer.waiting"]!);
  await expect(d.locator('[data-chip="uplink"]')).toHaveAttribute("data-tint", "warn");
});

test("11. the uplink comes up: within 90 s the note typed on the box is on the internet hub's client", async () => {
  const started = Date.now();
  setUplink(true);
  await expect
    .poll(() => incidentNames(c), { timeout: 90_000, intervals: [1_000] })
    .toContain(INCIDENT);
  const crossed = Date.now() - started;
  await pickIncident(c, INCIDENT);
  await expect(timelineRow(c, NOTE_TO_INTERNET)).toBeVisible({
    timeout: Math.max(1_000, 90_000 - (Date.now() - started)),
  });
  const shown = Date.now() - started;
  expect(shown).toBeLessThan(90_000);
  await expect(timelineRow(c, NOTE_TO_INTERNET)).toHaveAttribute("data-type", "note");
  // The register came in the same round, before the entries: C knows the three radios.
  const labels = await c.evaluate(async () => {
    const response = await fetch("/sync/register", { credentials: "include" });
    const body = (await response.json()) as { register?: { label: string }[] };
    return (body.register ?? []).map((entry) => entry.label);
  });
  for (const [label] of RADIOS) {
    expect(labels).toContain(label);
  }
  // The box's sync chip now says when the internet hub was last synced.
  await expectPeerLine(a, da["sync.peer.synced"]!.split("{")[0]!);
  await expect(d.locator('[data-chip="uplink"]')).toHaveAttribute("data-tint", "neutral");
  timings.push(
    `step 11: the table's incident was on the internet hub ${crossed} ms after the uplink came up; the note on C's screen after ${shown} ms`,
  );
});

test("12. a note typed at home is on both screens at the table within 90 s", async () => {
  const started = Date.now();
  await addNote(c, NOTE_FROM_INTERNET);
  await expect(timelineRow(c, NOTE_FROM_INTERNET)).toBeVisible();
  // The box's next round (every 60 s while the uplink is up) pulls it; the stream fans it out.
  await expect(timelineRow(a, NOTE_FROM_INTERNET)).toBeVisible({ timeout: 90_000 });
  await expect(timelineRow(b, NOTE_FROM_INTERNET)).toBeVisible({ timeout: 90_000 });
  await expect(timelineRow(a, NOTE_FROM_INTERNET)).toHaveAttribute("data-type", "note");
  timings.push(`step 12: C's note on A and B after ${Date.now() - started} ms`);
});

// Signed entries (P4-16): what the two browsers and the box wrote verifies on both hubs and in
// A's export; the CLI catches one changed byte; an entry claiming another device's id is refused.
test("12b. every entry verifies on both hubs and in the export; a tampered export fails; a claimed device id is bad_signature", async () => {
  // The box checks its own journal for the portal (POST /box/verify-journal runs the check,
  // P5-10): every entry of A, B and the box's radio facts carries a signature that verifies.
  await a.goto("/#/journal");
  await expectSyncLive(a);
  const report = (await a.evaluate(async () => {
    const response = await fetch("/box/verify-journal", {
      method: "POST",
      credentials: "include",
      headers: { "X-BCentral-Request": "1" },
    });
    return (await response.json()) as unknown;
  })) as {
    at: string;
    ok: boolean;
    entries: number;
    verified: number;
    signedByRevoked: number;
    failures: unknown[];
    devices: { deviceId: string; role: string; entries: number; verified: number }[];
  };
  // The box kept the report: GET answers the same one, with its time, and runs nothing.
  const kept = (await a.evaluate(async () => {
    const response = await fetch("/box/verify-journal", { credentials: "include" });
    return (await response.json()) as unknown;
  })) as { at: string; entries: number };
  expect(kept.at).toBe(report.at);
  expect(kept.entries).toBe(report.entries);
  expect(report.signedByRevoked).toBe(0);
  expect(report.failures).toEqual([]);
  expect(report.ok).toBe(true);
  expect(report.entries).toBeGreaterThanOrEqual(10);
  expect(report.verified).toBe(report.entries);
  // The box's own radio facts (message_out, sent, delivered, message_in) are among them.
  expect(
    report.devices.some((d) => d.role === "hub" && d.entries >= 4 && d.verified === d.entries),
  ).toBe(true);
  // The box status page says the same with its button.
  await a.goto("/#/box/status");
  await a.locator("[data-verify-journal]").click();
  await expect(a.locator('[data-verify-result="ok"]')).toBeVisible();
  // Both hubs' stores, through the CLI: the internet hub holds the table's entries by peer sync.
  const boxStore = hubVerify("hub", ["--store"]);
  expect(boxStore.output).toMatch(/^ok {6}\d+ entries/m);
  expect(boxStore.status).toBe(0);
  const internetStore = hubVerify("internet", ["--store"]);
  expect(internetStore.output).toMatch(/^ok {6}\d+ entries/m);
  expect(internetStore.status).toBe(0);
  expect(internetStore.output).toMatch(
    new RegExp(`${report.entries} entries, ${report.entries} verified|ok {6}(\\d+) entries`),
  );

  // A's export: the file carries the devices' keys, so the CLI verifies it on its own.
  await a.goto("/#/journal");
  await expectSyncLive(a);
  await a.locator("[data-incident-state] button.chip").click();
  const downloading = a.waitForEvent("download");
  await a.getByRole("button", { name: da["journal.export"]!, exact: true }).click();
  const download = await downloading;
  const exportPath = await download.path();
  const exportText = readFileSync(exportPath, "utf8");
  const exported = JSON.parse(exportText) as {
    entries: { text?: string; signature?: string }[];
    devices?: { deviceId: string; role: string }[];
  };
  expect(exported.entries.length).toBeGreaterThanOrEqual(10);
  expect(exported.entries.every((entry) => entry.signature !== undefined)).toBe(true);
  expect(exported.devices?.length ?? 0).toBeGreaterThanOrEqual(3);
  expect(exported.devices?.some((d) => d.role === "hub")).toBe(true);
  const verified = hubVerify("hub", ["-"], exportText);
  expect(verified.output).toMatch(/^ok {6}\d+ entries, every signature verifies/m);
  expect(verified.status).toBe(0);
  // One byte of B's note changed: that entry fails and the exit code says so.
  const tampered = exportText.replace(NOTE_B, NOTE_B.slice(0, -1) + "k");
  expect(tampered).not.toBe(exportText);
  const failed = hubVerify("hub", ["-"], tampered);
  expect(failed.status).toBe(1);
  expect(failed.output).toMatch(/^FAIL {4}\S+ {2}device \S+ deviceSeq \d+: bad_signature/m);
  expect(failed.output).toMatch(/^FAILED {2}\d+ entries: 1 bad signature\(s\)/m);
  expect(failed.output).not.toContain(NOTE_B.slice(0, -1) + "k");

  // B pushes an entry that claims A's device id, signed with B's own key: bad_signature.
  const aId = await deviceIdOf(a);
  const claim = await b.evaluate(
    async ({ aId, incidentName }) => {
      const settings = JSON.parse(localStorage.getItem("bcentral.settings") ?? "{}") as {
        deviceId: string;
      };
      const incidents = (await (
        await fetch("/sync/incidents", { credentials: "include" })
      ).json()) as {
        incidents: { id: string; name: string }[];
      };
      const incidentId = incidents.incidents.find((i) => i.name === incidentName)!.id;
      const open = indexedDB.open("bcentral", 3);
      // IndexedDB has callbacks only, and a page.evaluate body can import no wrapper for them.
      // eslint-disable-next-line no-restricted-syntax
      const db = await new Promise<IDBDatabase>((resolve, reject) => {
        open.onsuccess = () => resolve(open.result);
        open.onerror = () => reject(open.error);
      });
      // eslint-disable-next-line no-restricted-syntax
      const stored = await new Promise<{ privateKey: CryptoKey }>((resolve, reject) => {
        const request = db.transaction("meta").objectStore("meta").get("deviceKey");
        request.onsuccess = () => resolve(request.result as { privateKey: CryptoKey });
        request.onerror = () => reject(request.error);
      });
      const entry: Record<string, unknown> = {
        id: "01JEJ0000000000000000CA1MX",
        incidentId,
        deviceId: aId,
        deviceSeq: 999,
        timestamp: new Date().toISOString(),
        clockTrust: "manual",
        operator: "Bo",
        type: "note",
        text: "i A's navn",
      };
      // RFC 8785 of the entry: the members sorted, JSON.stringify's primitives.
      const canonical = JSON.stringify(
        Object.fromEntries(Object.entries(entry).sort(([x], [y]) => (x < y ? -1 : 1))),
      );
      const signature = await crypto.subtle.sign(
        { name: "ECDSA", hash: "SHA-256" },
        stored.privateKey,
        new TextEncoder().encode(canonical),
      );
      entry["signature"] = btoa(String.fromCharCode(...new Uint8Array(signature)))
        .replace(/\+/g, "-")
        .replace(/\//g, "_")
        .replace(/=+$/, "");
      const response = await fetch("/sync/entries", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-BCentral-Request": "1" },
        credentials: "include",
        body: JSON.stringify({
          format: "bcentral-journal",
          version: 1,
          deviceId: settings.deviceId,
          exportedAt: new Date().toISOString(),
          incidents: [],
          register: [],
          entries: [entry],
        }),
      });
      return { status: response.status, body: (await response.json()) as unknown };
    },
    { aId, incidentName: INCIDENT },
  );
  expect(claim.status).toBe(200);
  expect(claim.body).toEqual({
    accepted: 0,
    known: 0,
    rejected: [{ id: "01JEJ0000000000000000CA1MX", kind: "entry", reason: "bad_signature" }],
    stamped: [],
  });
  // Nothing of it reached any screen.
  await expect(timelineRow(a, "i A's navn")).toHaveCount(0);
});

// The two-hub failover (contract/sync-protocol.md "Client failover"; P5-07): the hub list came
// with the pairing, the device rows and the password hashes with the peer rounds, so B's key and
// the staff password are all the internet hub needs.
test("12c. the box stops: B goes on via the internet hub; the box is back with B's note, and so is everyone", async () => {
  // B has known the internet hub since the pairing (step 1a), and its page is still the one
  // loaded before it: the page's own Content-Security-Policy does not name that hub (P5-16,
  // docs/open-questions.md 4.5). The notice has said so all along, and so does the sync popover.
  await expect(b.locator("[data-reload-notice]")).toBeVisible();
  await chip(b, "sync").locator("button.chip").click();
  await expect(chip(b, "sync")).toContainText(da["sync.reloadForHub"]!);
  await b.keyboard.press("Escape");
  // Before the reload the browser refuses the page the internet hub: the request the failover
  // would make never leaves, and the browser reports which directive stopped it. This is the
  // refusal the walkthrough expects of B (declared at the pairing, step 1a): `connect-src`, the
  // internet hub's origin, and nothing else.
  const seenBefore = expectedRefusals("B").filter((refusal) => refusal.via === "event").length;
  const before = await reach(b);
  expect(before).toBe("refused: TypeError");
  await expect
    .poll(() => expectedRefusals("B").filter((refusal) => refusal.via === "event").length)
    .toBeGreaterThan(seenBefore);
  const refusal = expectedRefusals("B")
    .filter((entry) => entry.via === "event")
    .at(-1)!;
  expect(refusal.directive).toBe("connect-src");
  expect(refusal.blocked).toContain(new URL(INTERNET_URL).host);
  timings.push(
    `step 12c: before the reload B's own CSP refuses the internet hub (${refusal.directive} ${refusal.blocked}; fetch ${before})`,
  );
  // The Reload button of the notice: the document comes from the box afresh, with the header
  // that names the internet hub; the notice is gone and the same request is answered. From
  // here B expects no refusal either: one would fail the step.
  await b.locator("[data-reload-notice] button").click();
  await expect(b.locator("[data-reload-notice]")).toHaveCount(0, { timeout: 30_000 });
  await expectSyncLive(b);
  await expect(b.locator(".compose-card")).toBeVisible();
  endRefusedB();
  const after = await reach(b);
  expect(after).toBe("answered 200");
  timings.push(`step 12c: after the reload the internet hub answers B's page (${after})`);
  compose("stop", "hub");
  const stopped = Date.now();
  // The internet hub has never met B's browser: the staff password, once.
  await expect(b.locator("[data-login-card]")).toBeVisible({ timeout: 90_000 });
  await expect(b.locator("[data-login-card]")).toContainText(INTERNET_URL);
  await b.locator("#login-password").fill(STAFF_PASSWORD);
  await b.locator("#login-password").press("Enter");
  await expect(b.locator("[data-login-card]")).toBeHidden();
  await expectSyncLive(b);
  await expect(chip(b, "sync")).toContainText(da["sync.via.internet"]!);
  const moved = Date.now() - stopped;
  // The radio is on the box, and the MeshCore tab cannot send from here.
  await expect(chipLabel(b, "radio")).toHaveText(da["radio.status.elsewhere"]!);
  await addNote(b, NOTE_FAILOVER);
  await expect(timelineRow(b, NOTE_FAILOVER)).toBeVisible();
  // C, at home on the internet hub, has it at once. A is asked for the password too and nobody
  // types it; so is the wall, which says it is not logged in.
  await expect(timelineRow(c, NOTE_FAILOVER)).toBeVisible();
  await expect(a.locator("[data-login-card]")).toBeVisible();
  await expect(timelineRow(a, NOTE_FAILOVER)).toHaveCount(0);
  await expectBoard(d, "loggedOut", 90_000);
  // The wall's page may reach the internet hub since it loaded itself again in step 1a (P5-23):
  // it got as far as being asked for the staff password, and with it the board shows the
  // internet hub's journal — B's note, which the box has never seen.
  await expect(d.locator("[data-login-card]")).toBeVisible();
  await d.locator("#login-password").fill(STAFF_PASSWORD);
  await d.locator("#login-password").press("Enter");
  await expect(d.locator("[data-login-card]")).toHaveCount(0);
  await expectBoard(d, "live", 60_000);
  await expect(d.locator("[data-board-latest] > li", { hasText: NOTE_FAILOVER })).toBeVisible();
  const boardViaInternet = Date.now() - stopped;

  compose("start", "hub");
  const started = Date.now();
  // Everyone returns to the box by the 30 s probe, A and the wall with no password typed there …
  for (const page of [a, b]) {
    await expect(chip(page, "sync")).toContainText(da["sync.via.box"]!, { timeout: 90_000 });
    await expectSyncLive(page);
    await expect(page.locator("[data-login-card]")).toHaveCount(0);
  }
  await expectBoard(d, "live", 90_000);
  const returned = Date.now() - started;
  // … and B's note is in the box's journal: on A, which only ever read the box, and still on
  // the wall.
  await a.goto("/#/journal");
  await expect(timelineRow(a, NOTE_FAILOVER)).toBeVisible({ timeout: 90_000 });
  await expect(d.locator("[data-board-latest] > li", { hasText: NOTE_FAILOVER })).toBeVisible({
    timeout: 90_000,
  });
  timings.push(
    `step 12c: after the reload B fails over: live via the internet hub ${moved} ms after the box stopped; the board showed the internet hub's journal after ${boardViaInternet} ms; all back on the box ${returned} ms after its start, B's note on A after ${Date.now() - started} ms`,
  );
});

test("13. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
