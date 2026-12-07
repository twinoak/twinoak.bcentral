// The phase-4 walkthrough as a script (P4-07): a hub container, the fake companion, two browser
// contexts — A and B, two laptops at the table — and assertions on what each screen shows. The
// steps are one story in order (serial: a failed step skips the rest), each a test of its own
// so a break reads by name in the report. Every wait is a Playwright expectation polled on the
// DOM: the hub's SSE events land in the store and the rows re-render, and the test asserts the
// rendered state with an explicit timeout; there is no sleep. The fake is driven over its
// control port (hub/BCentral.Hub.FakeCompanion, `--control-port`); the hub container is stopped
// and started with docker compose. Steps 10–12 (P4-12) add the internet hub of the stack and a
// third context, C, a laptop at home: the box pairs with the internet hub, the test plays the
// box agent by writing the uplink flag into the box's status.json, and a note typed at the
// table reaches C within 90 s of the uplink coming up — and one typed at home reaches the table.
//
// The stack is e2e/docker-compose.e2e.yml, brought up by e2e/run.mjs (`npm run e2e`); this file
// can also be run against a stack that is already up with `npm run e2e:test`. The helpers every
// spec shares are in e2e/support.ts (P4-17 added uninvited.spec.ts beside this one).
import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import {
  INTERNET_URL,
  addNote,
  addRadioContact,
  changeIncidentState,
  chip,
  chipLabel,
  compose,
  composeLogs,
  contextOptions,
  createIncident,
  da,
  deviceIdOf,
  enrolAdmin,
  enrolWithCode,
  expectPeerLine,
  expectRadio,
  expectSyncLive,
  fake,
  hubVerify,
  incidentNames,
  mintInvitation,
  pair,
  pairingCode,
  pickIncident,
  prepareContext,
  sendMeshCore,
  setUplink,
  slot,
  timelineRow,
} from "./support";

// The fake companion's three contacts: 0x10 + n repeated 32 times (FakeCompanion Program.cs).
const RADIOS = [
  ["Hans", "10".repeat(32)],
  ["Peter", "11".repeat(32)],
  ["Anne", "12".repeat(32)],
] as const;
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

// --- the walkthrough ----------------------------------------------------------------------

test.describe.configure({ mode: "serial" });

let contextA: BrowserContext;
let contextB: BrowserContext;
// C: a laptop at home, a client of the internet hub (P4-12).
let contextC: BrowserContext;
let a: Page;
let b: Page;
let c: Page;
const pageErrors: string[] = [];
// Timings worth reading in the report: how long each promised event took.
const timings: string[] = [];

test.beforeAll(async ({ browser }, testInfo) => {
  const options = contextOptions(testInfo);
  contextA = await browser.newContext(options);
  contextB = await browser.newContext(options);
  contextC = await browser.newContext({ ...options, baseURL: INTERNET_URL });
  for (const [context, operator] of [
    [contextA, "Anne"],
    [contextB, "Bo"],
    [contextC, "Carl"],
  ] as const) {
    await prepareContext(context, operator);
  }
  a = await contextA.newPage();
  b = await contextB.newPage();
  c = await contextC.newPage();
  a.on("pageerror", (error) => pageErrors.push(`A: ${error.message}`));
  b.on("pageerror", (error) => pageErrors.push(`B: ${error.message}`));
  c.on("pageerror", (error) => pageErrors.push(`C: ${error.message}`));
});

test.afterEach(async ({}, testInfo) => {
  if (testInfo.status === testInfo.expectedStatus) {
    return;
  }
  for (const [name, page] of [
    ["A", a],
    ["B", b],
    ["C", c],
  ] as const) {
    const file = testInfo.outputPath(`${name}.png`);
    await page.screenshot({ path: file, fullPage: true });
    await testInfo.attach(`screen ${name}`, { path: file, contentType: "image/png" });
  }
  await testInfo.attach("compose logs", { body: composeLogs(), contentType: "text/plain" });
});

test.afterAll(async () => {
  for (const line of timings) {
    console.log(`timing: ${line}`);
  }
  await contextA?.close();
  await contextB?.close();
  await contextC?.close();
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

test("6. the hub container stopped: both say not connected, B adds a note; started: A sees it", async () => {
  compose("stop", "hub");
  const stopped = Date.now();
  for (const page of [a, b]) {
    await expect(chip(page, "sync")).toHaveAttribute("data-tint", "danger", { timeout: 90_000 });
    await expect(chipLabel(page, "sync")).toHaveText(da["sync.offline"]!);
  }
  const noticed = Date.now() - stopped;
  // The journal stays, and the MeshCore tab says why it cannot send.
  await expect(timelineRow(a, ORDER)).toBeVisible();
  await expect(a.locator("[data-send-disabled]")).toBeAttached();
  await addNote(b, NOTE_OFFLINE);
  await expect(timelineRow(b, NOTE_OFFLINE)).toBeVisible();
  await expect(timelineRow(a, NOTE_OFFLINE)).toHaveCount(0);
  compose("start", "hub");
  const started = Date.now();
  await expect(timelineRow(a, NOTE_OFFLINE)).toBeVisible({ timeout: 120_000 });
  const arrived = Date.now() - started;
  await expectSyncLive(a, 60_000);
  await expectSyncLive(b, 60_000);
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
  const noticed = Date.now() - dropped;
  const up = await fake("up");
  expect(up[0]).toMatch(/^up: listening on/);
  const returned = Date.now();
  // The hub's reconnect backoff is 2, 5, 10, 30 s (P1-07's rule), so the chip can take a
  // while; it comes back without anyone touching the browser.
  await expectRadio(a, "connected", 90_000);
  await expectRadio(b, "connected", 90_000);
  timings.push(
    `step 7: disconnected on both ${noticed} ms after the drop; connected again ${Date.now() - returned} ms after the return`,
  );
});

// The rules of P5-03: a given-up radio message that went by courier instead is no longer
// undelivered anywhere, and closing a point releases the contact on it.
test("7b. a message given up while the radio is away goes by courier: off both lists; closing its point releases Peter", async () => {
  await fake("down");
  await expectRadio(a, "disconnected", 30_000);
  await sendMeshCore(a, "Peter", BY_COURIER);
  const card = a.locator("[data-undelivered]");
  await expect(card).toContainText(BY_COURIER);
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
  // The courier copy opened a point: Peter is assigned to it, and its close releases him.
  const point = a.locator('[data-points] li[data-state="open"]', { hasText: BY_COURIER });
  await point.locator("[data-assign]").click();
  await point.locator("[data-assign-form] select").selectOption({ label: "Peter" });
  await point.locator("[data-assign-form] button[type=submit]").click();
  await expect(point.locator("[data-assigned]")).toHaveCount(1);
  await point.getByRole("button", { name: da["journal.points.close"]!, exact: true }).click();
  await point.getByLabel(da["journal.manual.reason"]!).fill("Buddet er tilbage");
  await point.getByRole("button", { name: da["journal.points.close"]!, exact: true }).click();
  await expect(point).toHaveCount(0);
  await a.getByRole("button", { name: da["journal.points.showClosed"]!, exact: true }).click();
  const closed = a.locator("[data-closed-points] > li", { hasText: BY_COURIER });
  await expect(closed).toBeVisible();
  await expect(closed.locator("[data-assigned]")).toHaveCount(0);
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

test("10. the box pairs with the internet hub; while the uplink is down nothing crosses", async () => {
  // The code from the internet hub's CLI, redeemed by the box's admin device (A).
  const code = pairingCode();
  await a.goto("/#/journal");
  await expectSyncLive(a);
  const peer = await pair(a, INTERNET_URL, code);
  expect(peer.url).toBe(INTERNET_URL);
  // The agent says the uplink is down: no round runs.
  setUplink(false);
  // C, at home, is the first device of the internet hub; it holds no incident of the table's.
  await enrolAdmin(c, "E2E C (hjemme)");
  await expectSyncLive(c);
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
  // The box checks its own journal for the portal (GET /box/verify-journal): every entry of A, B
  // and the box's radio facts carries a signature that verifies.
  await a.goto("/#/journal");
  await expectSyncLive(a);
  const report = (await a.evaluate(async () => {
    const response = await fetch("/box/verify-journal", { credentials: "include" });
    return (await response.json()) as unknown;
  })) as {
    ok: boolean;
    entries: number;
    verified: number;
    failures: unknown[];
    devices: { deviceId: string; role: string; entries: number; verified: number }[];
  };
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
      const db = await new Promise<IDBDatabase>((resolve, reject) => {
        open.onsuccess = () => resolve(open.result);
        open.onerror = () => reject(open.error);
      });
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
  });
  // Nothing of it reached any screen.
  await expect(timelineRow(a, "i A's navn")).toHaveCount(0);
});

test("13. no page error on any screen", async () => {
  expect(pageErrors).toEqual([]);
});
