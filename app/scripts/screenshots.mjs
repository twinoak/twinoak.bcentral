// Every screen as a PNG for review (P2-05): builds the app, serves dist/ locally, fills a
// fresh browser profile with contract/examples/walkthrough.json plus a register of 25 radios
// and two contacts without one (P3-06: Grethe, reached by phone, who has called in),
// open orders, given-up messages, unanswered incoming messages, a 25-recipient send-to-all
// half drained and a drill incident — through the `?seed` hook of src/main.ts — and captures
// every route at 1280 × 720 and 1440 × 900 at the normal text size, the journal also with
// its compose card on each tab (P3-01), with a corrected row open on its history, with the
// correction form open (P3-02), with a given-up row open on its history and actions and
// with the send-to-all row open on its recipients (P3-04), with a row open on its point and
// with the Open point form open (P3-05; the seed holds one open and two closed points, so
// the Points card, the handover's first list and the print block show them), with the
// walkthrough's courier record open (P3-07: a message by hand has no status column, no
// history and no Mark, only its point and Correct; the seed also holds a reply by phone),
// with a pending recipient of the send-to-all open while it waits in the paused queue
// (P3-08: Give up and Correct, no Send, and the side card's "n waiting — no radio" line),
// with a sent message whose receipt is still out open on the Give up form (P4-00: the two-slot
// column — sent · delivered — and the "Undelivered messages" card that a delivered message
// leaves), filtered to the open point with the chip in the bar and the point's assigned radios
// (P4-14; the seed assigns Ole and Peter to it and tags a message of Ole's with it), the
// handover with a given-up row open, the register as its list, with the Add contact
// form open and filtered to the contacts without a radio (P3-06), the journal at the largest
// size and in high contrast, the two long pages whole, the three print pages as A4 PDFs too, and
// (P4-06) the enrol card a browser that is not yet a device sees, (P5-16) the sync popover's
// list of what the hub refused and the notice that the page must be reloaded to reach the
// internet hub, both against the mocked box hub, and (P4-13) the board at
// 1920 × 1080 at both of its sizes against the mocked box hub, so the stream is live, the radio
// connected and the clock the box's, and (P5-27) the switcher and the board at 1280 × 720 while
// the journal holds two open operations of one name. No hub serves the preview, so
// every other capture shows the app as an enrolled device with the box away: "Not connected to the
// box" in the bar, the MeshCore tab disabled with its reason, records working on the cache. The files
// go to docs/screens/ (P5-07; tasks/phase-2/reports/screens/ before) and are
// committed, so the reviewer can look at every screen without running the app. On the way
// every row of the seeded journal is measured at rest, hovered and focused (P3-04: a row's
// height never changes under the pointer); a difference fails the run like a page error.
//
// `npm run screenshots`. Not part of `npm run test`: it needs a browser and a build.
// playwright-core drives the first Chromium it finds: Playwright's own download when one is
// installed (`npx playwright install chromium`), else Edge, else Chrome — all Chromium, which
// is what the app targets. The clock is fixed at the walkthrough's evening, so every relative
// time on the screens ("open for 1 h 45 min", "25 min ago") is the same on every run. So is what
// else would differ (P5-07): the build's commit and time, the wizard's generated secrets and the
// PDFs' dates are fixed below. What is left between two runs of one browser is an occasional PNG
// off by a few bytes of rendering; CI uploads its own set and compares nothing.

import { execFileSync } from "node:child_process";
import { mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright-core";
import { build, preview } from "vite";

const appDir = fileURLToPath(new URL("..", import.meta.url));
const repoDir = join(appDir, "..");
const outDir = join(repoDir, "docs", "screens");
const da = JSON.parse(readFileSync(join(appDir, "src", "i18n", "da.json"), "utf8"));

const SIZES = [
  [1280, 720],
  [1440, 900],
];
// The projector (P4-13): the board alone is captured at this size.
const BOARD_SIZE = [1920, 1080];
const BOARD = "#/board";
const BOARD_XL = "#/board?size=xl";
// The moment every capture is taken at: the evening of the walkthrough.
const NOW = "2026-10-28T19:45:00Z";
const A4_MARGIN = { top: "15mm", right: "15mm", bottom: "15mm", left: "15mm" };

// --- the data ------------------------------------------------------------------------------

// The envelope the app is seeded with: the walkthrough as it is (its closing status change
// left out, so the incident is open), plus what every screen needs to show something.
function seedEnvelope() {
  const walkthrough = JSON.parse(
    readFileSync(join(repoDir, "contract", "examples", "walkthrough.json"), "utf8"),
  );
  const device = walkthrough.deviceId;
  const real = walkthrough.incidents[0];
  const hansId = walkthrough.register[0].id;

  // Ids in the ULID's alphabet, in order: the drill's (before the walkthrough's own
  // `…0T2W5x`), then the evening's (after them).
  let idCount = 0;
  const idAfter = () => "01JB8ZK3QX9V2M4N6P8R0T3" + String(++idCount).padStart(3, "0");
  const idBefore = () => "01JB8ZK3QX9V2M4N6P8R0T1" + String(++idCount).padStart(3, "0");
  let keyCount = 0;
  const dedupeKey = () => (++keyCount).toString(16).padStart(64, "0");
  const at = (time) => `2026-10-28T${time}Z`;
  const plusSeconds = (timestamp, seconds) =>
    new Date(Date.parse(timestamp) + seconds * 1000).toISOString().replace(".000Z", "Z");

  const streets = ["Nørregade", "Søndergade", "Østergade", "Kirkevej"];
  const names = [
    ["Peter", "Peter Holm"],
    ["Lise", "Lise Dahl"],
    ["Ole", "Ole Kjær"],
    ["Eva", "Eva Lund"],
    ["Bo", "Bo Madsen"],
    ["Mette", "Mette Friis"],
    ["Kurt", "Kurt Vang"],
    ["Anne", "Anne Skov"],
    ["Jens", "Jens Krog"],
    ["Rikke", "Rikke Bach"],
    ["Søren", "Søren Toft"],
    ["Ida", "Ida Lange"],
    ["Niels", "Niels Rask"],
    ["Maja", "Maja Bro"],
    ["Lars", "Lars Juhl"],
    ["Karen", "Karen Hoff"],
    ["Erik", "Erik Steen"],
    ["Pia", "Pia Nørgaard"],
    ["Henrik", "Henrik Dam"],
    ["Sofie", "Sofie Winther"],
    ["Jan", "Jan Bruun"],
  ];
  const register = [...walkthrough.register];
  names.forEach(([label, person], i) => {
    register.push({
      id: idAfter(),
      publicKey: (0x10 + i).toString(16).padStart(2, "0").repeat(32),
      label,
      person,
      street: streets[i % 4],
      ...(i % 5 === 0 ? { role: "vejkontakt" } : {}),
      origin: i % 6 === 0 ? "private" : "issued",
      createdAt: at("18:02:00"),
      createdOnDevice: device,
      updatedAt: at("18:02:00"),
    });
  });
  for (let n = 5; n <= 7; n++) {
    register.push({
      id: idAfter(),
      publicKey: (0x40 + n).toString(16).padStart(2, "0").repeat(32),
      label: `radio #${n}`,
      origin: "adhoc",
      notes: "i stabens stak",
      createdAt: at("18:04:00"),
      createdOnDevice: device,
      updatedAt: at("18:04:00"),
    });
  }
  // The radios above are the send-to-all's recipients; the two contacts without a radio
  // (P3-06) come after them and are never on the air.
  const radios = [...register];
  register.push(
    {
      id: idAfter(),
      label: "Grethe",
      person: "Grethe Nielsen",
      street: "Nørregade 12",
      phone: "12 34 56 78",
      createdAt: at("18:06:00"),
      createdOnDevice: device,
      updatedAt: at("18:06:00"),
    },
    {
      id: idAfter(),
      label: "Kommunens vagt",
      phone: "70 10 20 30",
      role: "vagthavende",
      notes: "ringer om pumpen",
      createdAt: at("18:06:00"),
      createdOnDevice: device,
      updatedAt: at("18:06:00"),
    },
  );
  const byLabel = (label) => register.find((entry) => entry.label === label).id;

  let deviceSeq = 0;
  const entries = [];
  const add = (fields) => {
    const entry = { deviceId: device, clockTrust: "manual", operator: "Thomas", ...fields };
    entry.deviceSeq = ++deviceSeq;
    entries.push(entry);
    return entry;
  };
  // A message_out with its status chain, five seconds apart; `given_up` carries a reason.
  // The text is as typed (text protocol v2), with the ØVELSE prefix in a drill.
  const out = (incidentId, makeId, label, timestamp, text, statuses, extra = {}) => {
    const counterpartyId = byLabel(label);
    const message = add({
      id: makeId(),
      incidentId,
      timestamp,
      type: "message_out",
      transport: "mesh",
      counterpartyId,
      text: `${extra.prefix ?? ""}${text}`,
      ...(extra.refersTo ? { refersTo: extra.refersTo } : {}),
      ...(extra.batchId ? { batchId: extra.batchId } : {}),
    });
    statuses.forEach((newStatus, i) => {
      add({
        id: makeId(),
        incidentId,
        timestamp: plusSeconds(timestamp, 5 * (i + 1)),
        type: "status_change",
        refersTo: message.id,
        newStatus,
        ...(newStatus === "given_up" ? { text: "ingen kvittering efter 3 forsøg" } : {}),
      });
    });
    return message;
  };
  const inbound = (incidentId, makeId, label, timestamp, text) =>
    add({
      id: makeId(),
      incidentId,
      timestamp,
      type: "message_in",
      transport: "mesh",
      counterpartyId: byLabel(label),
      text,
      dedupeKey: dedupeKey(),
    });

  // The drill, three days before: a few lines, every outgoing text with the on-air prefix.
  const drill = {
    id: idBefore(),
    name: "Stormflodsøvelse",
    createdAt: "2026-10-25T10:00:00Z",
    clockTrust: "manual",
    createdOnDevice: device,
    updatedAt: "2026-10-25T10:00:00Z",
    createdBy: "Thomas",
    drill: true,
  };
  const drillAt = (time) => `2026-10-25T${time}Z`;
  add({
    id: idBefore(),
    incidentId: drill.id,
    timestamp: drillAt("10:02:00"),
    type: "note",
    text: "Øvelsen startet, tre radioer udleveret ved klubhuset",
  });
  out(
    drill.id,
    idBefore,
    "Peter",
    drillAt("10:05:00"),
    "Meld status for Søndergade",
    ["sent", "delivered"],
    { prefix: "ØVELSE " },
  );
  inbound(drill.id, idBefore, "Peter", drillAt("10:07:00"), "Alt ok på Søndergade");
  out(
    drill.id,
    idBefore,
    "Lise",
    drillAt("10:08:00"),
    "Kør til Søndergade 2 og meld tilbage",
    ["sent"],
    { prefix: "ØVELSE " },
  );
  inbound(drill.id, idBefore, "Lise", drillAt("10:12:00"), "Er ved nr 2, alt roligt");
  // The drill was closed that morning (P5-27): one operation is open at a time, and a seed with
  // the drill still open would be a journal with two open operations — every screen would say
  // so, and the board would show the drill, open the longest.
  add({
    id: idBefore(),
    incidentId: drill.id,
    timestamp: drillAt("10:30:00"),
    type: "status_change",
    refersTo: drill.id,
    newStatus: "closed",
    text: "Øvelsen er slut",
  });

  // The walkthrough's own entries, re-numbered after the drill's; the incident's closing left
  // out (the closing of its point stays: the point is closed).
  for (const entry of walkthrough.entries) {
    if (entry.newStatus === "closed" && entry.refersTo === real.id) {
      continue;
    }
    add({ ...entry });
  }
  void hansId;

  // The evening: messages waiting on the radio, given-up messages, unanswered and answered
  // incoming messages, a note, a phone call.
  const id = idAfter;
  out(real.id, id, "Peter", at("19:12:00"), "Meld status for Søndergade", ["sent", "delivered"]);
  out(real.id, id, "Lise", at("19:14:00"), "Er der strøm i nr 12?", ["sent"]);
  out(real.id, id, "Ole", at("19:15:00"), "Kør til Nørregade 4 med pumpen", ["sent", "delivered"]);
  out(real.id, id, "Eva", at("19:16:00"), "Meld status", ["sent", "given_up"]);
  out(real.id, id, "Kurt", at("19:18:00"), "Hent nøglen hos Peter", ["sent", "given_up"]);
  const fromLise = inbound(
    real.id,
    id,
    "Lise",
    at("19:20:00"),
    "Vi mangler lys i nr 12, kan I sende lygter",
  );
  // A point opened from Lise's message (P3-05), closed with a reason at 19:38.
  const lightsPoint = add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:21:00"),
    type: "point",
    refersTo: fromLise.id,
    text: "Lygter til nr 12",
  });
  add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:38:00"),
    type: "status_change",
    refersTo: lightsPoint.id,
    newStatus: "closed",
    text: "Lygter sendt med Peter",
  });
  const fromAnne = inbound(
    real.id,
    id,
    "Anne",
    at("19:22:00"),
    "Kælderen i nr 8 har vand, hvad gør vi",
  );
  out(real.id, id, "Mette", at("19:25:00"), "Pumpe på vej til nr 4", ["sent", "delivered"]);
  out(
    real.id,
    id,
    "Anne",
    at("19:26:00"),
    "Hold jer fra kælderen, Peter kommer med pumpen",
    ["sent"],
    {
      refersTo: fromAnne.id,
    },
  );
  // Mette's answer: an ordinary incoming message (text protocol v2: nothing in it is read;
  // the order above is delivered and done).
  inbound(real.id, id, "Mette", at("19:29:00"), "Modtaget, pumpen er på vej");
  add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:30:00"),
    type: "note",
    text: "Vagtskifte planlagt 22:00, Mette tager over",
  });
  // Ole answers his delivered order later, as free text, before the phone call (which
  // stays the newest incoming row for the P3-05 capture).
  inbound(real.id, id, "Ole", at("19:39:00"), "Er fremme ved nr 4, pumpen kører");

  // Send to all, half drained: eight delivered, four sent, thirteen pending — the pending
  // ones come back as a restored batch in the queue after a reload.
  const batchId = id();
  radios.forEach((entry, i) => {
    const statuses = i < 8 ? ["sent", "delivered"] : i < 12 ? ["sent"] : [];
    out(
      real.id,
      id,
      entry.label,
      at("19:40:00"),
      "Meld status for jeres vej inden 21:00",
      statuses,
      { batchId },
    );
  });
  // A call from a contact without a radio (P3-06): recorded against her on New record, and
  // the staff's answer by phone: a plain record with no number and no status (P3-07),
  // linked to her call.
  const fromGrethe = add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:42:00"),
    type: "message_in",
    transport: "phone",
    counterpartyId: byLabel("Grethe"),
    text: "Ringede: der står vand i kælderen i nr 12, kan I komme",
  });
  add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:42:30"),
    type: "message_out",
    transport: "phone",
    counterpartyId: byLabel("Grethe"),
    refersTo: fromGrethe.id,
    text: "Ringede tilbage: Peter kommer med pumpen, når nr 4 er tømt",
  });
  const phoneCall = add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:43:00"),
    type: "message_in",
    transport: "phone",
    counterpartyId: byLabel("Kommunens vagt"),
    text: "Ringede: pumpen er fremme 20:30",
  });
  // The open point (P3-05): the phone call means something has to be done.
  const openPoint = add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:44:00"),
    type: "point",
    refersTo: phoneCall.id,
    text: "Tjek kælderen i nr 4, når pumpen er fremme 20:30",
  });
  // Assignments (P4-14): Hans is released from the walkthrough's closed point (its closing at
  // 19:40 left him on it), Ole and Peter are put on the open one, and Ole's next message is
  // tagged with it — the filter capture and the board's chips.
  const assignment = (pointId, label, timestamp, assigned) =>
    add({
      id: id(),
      incidentId: real.id,
      timestamp,
      type: "assignment",
      refersTo: pointId,
      counterpartyId: byLabel(label),
      assigned,
    });
  assignment("01JB8ZK3QX9V2M4N6P8R0T2W60", "Hans", at("19:40:30"), false);
  assignment(openPoint.id, "Ole", at("19:44:20"), true);
  assignment(openPoint.id, "Peter", at("19:44:25"), true);
  add({
    id: id(),
    incidentId: real.id,
    timestamp: at("19:44:40"),
    type: "message_in",
    transport: "mesh",
    counterpartyId: byLabel("Ole"),
    text: "Går ned i kælderen i nr 4 nu",
    dedupeKey: dedupeKey(),
    pointIds: [openPoint.id],
  });

  // A second open operation of the same name (P5-27): made at 19:20 on a tablet that was away
  // from the box, and merged in when it came back. Seeded after every other capture, so only
  // the two captures that are about it show two open operations.
  const secondOpen = {
    ...real,
    id: "01JB8ZK3QX9V2M4N6P8R0T4001",
    createdAt: at("19:20:00"),
    updatedAt: at("19:20:00"),
    createdOnDevice: "01JB8ZK3QX9V2M4N6P8R0T4000",
    createdBy: "Anne",
  };

  return {
    envelope: {
      format: "bcentral-journal",
      version: 1,
      deviceId: device,
      exportedAt: NOW,
      incidents: [drill, real],
      register,
      entries,
    },
    secondOpen: {
      format: "bcentral-journal",
      version: 1,
      deviceId: device,
      exportedAt: NOW,
      incidents: [secondOpen],
      register: [],
      entries: [],
    },
    realId: real.id,
    drillId: drill.id,
    // The open point's origin: the row the P3-05 capture opens (Ole's tagged message is the
    // newer incoming row since P4-14).
    phoneCallId: phoneCall.id,
  };
}

// --- the browser ---------------------------------------------------------------------------

async function launch() {
  let lastError;
  for (const options of [{}, { channel: "msedge" }, { channel: "chrome" }]) {
    try {
      return await chromium.launch({ headless: true, ...options });
    } catch (error) {
      lastError = error;
    }
  }
  throw lastError;
}

// The wizard's secrets (lib/generate.ts draws one Uint32 at a time from getRandomValues): a fixed
// sequence for that one shape, the browser's own randomness for everything else (keys, ULIDs).
function seedSecrets() {
  const real = crypto.getRandomValues.bind(crypto);
  let state = 20261028;
  crypto.getRandomValues = (array) => {
    if (!(array instanceof Uint32Array) || array.length !== 1) {
      return real(array);
    }
    // mulberry32
    state = (state + 0x6d2b79f5) | 0;
    let mixed = Math.imul(state ^ (state >>> 15), 1 | state);
    mixed = (mixed + Math.imul(mixed ^ (mixed >>> 7), 61 | mixed)) ^ mixed;
    array[0] = (mixed ^ (mixed >>> 14)) >>> 0;
    return array;
  };
}

// A PDF with its creation and modification dates set to NOW: the same number of bytes, so the
// file's cross-reference table still holds.
function writePdf(file, bytes) {
  const stamp = NOW.replace(/\D/g, "").slice(0, 14);
  const text = bytes
    .toString("latin1")
    .replace(/(\/(?:CreationDate|ModDate) \(D:)\d{14}/g, (_match, head) => head + stamp);
  writeFileSync(file, Buffer.from(text, "latin1"));
}

function pdfPageCount(bytes) {
  const match = /\/Type\s*\/Pages\b[^>]*?\/Count\s+(\d+)/.exec(bytes.toString("latin1"));
  return match === null ? null : Number(match[1]);
}

const pageErrors = [];
const written = [];

async function run() {
  // The build, as `npm run build` does it (the icons first), then dist/ served at "/" the way
  // the hub and `npm run preview` serve it.
  execFileSync(process.execPath, [join(appDir, "scripts", "make-icon.mjs")], { stdio: "inherit" });
  await build({
    root: appDir,
    configFile: join(appDir, "vite.config.ts"),
    logLevel: "warn",
    // Settings → About shows both.
    define: {
      __APP_COMMIT__: JSON.stringify("0000000"),
      __APP_BUILT_AT__: JSON.stringify(NOW),
    },
  });
  const server = await preview({
    root: appDir,
    configFile: join(appDir, "vite.config.ts"),
    logLevel: "warn",
    preview: { port: 4173, strictPort: false, open: false },
  });
  const base = server.resolvedUrls.local[0];
  console.log(`serving ${base}`);

  // Every capture goes, so a renamed one leaves nothing behind; the folder's README stays.
  mkdirSync(outDir, { recursive: true });
  for (const name of readdirSync(outDir)) {
    if (/\.(png|pdf)$/.test(name)) {
      rmSync(join(outDir, name));
    }
  }

  const { envelope, secondOpen, realId, drillId, phoneCallId } = seedEnvelope();
  const browser = await launch();
  console.log(`browser ${browser.version()}`);

  try {
    for (const [width, height] of SIZES) {
      await captureSize(
        browser,
        base,
        { envelope, secondOpen, realId, drillId, phoneCallId },
        width,
        height,
      );
      await captureBox(browser, base, width, height, { envelope, realId, drillId });
    }
    await captureBoard(browser, base, { envelope, secondOpen, realId });
  } finally {
    await browser.close();
    await server.close();
  }

  for (const error of pageErrors) {
    console.error(`page error: ${error}`);
  }
  console.log(`${written.length} files in ${outDir}`);
  if (pageErrors.length > 0) {
    process.exit(1);
  }
}

// A row's rendered height at rest, under the pointer and with the focus on its line, for
// every row of the journal's list; any difference is reported like a page error (P3-04).
async function measureRows(page, size) {
  const rows = page.locator(".rows-box .rows > li");
  const count = await rows.count();
  const heightOf = (row) => row.evaluate((element) => element.getBoundingClientRect().height);
  let differing = 0;
  for (let i = 0; i < count; i++) {
    const row = rows.nth(i);
    await row.scrollIntoViewIfNeeded();
    const rest = await heightOf(row);
    await row.hover();
    const hovered = await heightOf(row);
    await row.locator(".row-line").focus();
    const focused = await heightOf(row);
    if (rest !== hovered || rest !== focused) {
      differing += 1;
      pageErrors.push(
        `${size}: row ${i} is ${rest} px at rest, ${hovered} px hovered, ${focused} px focused`,
      );
    }
  }
  // Back to the calm list: no pointer on a row, no focus, the top.
  await page.mouse.move(0, 0);
  await page.evaluate(() => document.activeElement?.blur());
  await page.locator(".rows-box").evaluate((box) => box.scrollTo(0, 0));
  console.log(`${size}: ${count} rows measured at rest, hovered and focused; ${differing} differ`);
}

async function captureSize(browser, base, data, width, height) {
  const size = `${width}x${height}`;
  const context = await browser.newContext({
    viewport: { width, height },
    deviceScaleFactor: 1,
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    reducedMotion: "reduce",
  });
  // What the staff's browser holds before the app starts: the operator, the device id (the
  // envelope's, so the store's counters follow its entries) with the origin the hub enrolled
  // it on (P4-06: without one the app is not a device and shows the enrol card), Danish, the
  // incident. Headless Chromium refuses persistent storage, which an installed app on a laptop
  // is granted, so the promise is given here; the storage chip is then hidden, as on the
  // staff's laptop. The first page of a size is the fresh browser: the enrol card.
  await context.addInitScript(
    ({ deviceId, incidentId }) => {
      if (
        localStorage.getItem("bcentral.enrol-shot") === "done" &&
        localStorage.getItem("bcentral.settings") === null
      ) {
        localStorage.setItem(
          "bcentral.settings",
          JSON.stringify({
            operatorName: "Thomas",
            deviceId,
            enrolledOn: location.origin,
            deviceName: "Thomas' laptop",
          }),
        );
        localStorage.setItem("bcentral.language", "da");
        localStorage.setItem("bcentral.currentIncidentId", incidentId);
      }
      Object.defineProperty(navigator.storage, "persist", { value: async () => true });
    },
    { deviceId: data.envelope.deviceId, incidentId: data.realId },
  );
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  page.on("pageerror", (error) => pageErrors.push(`${size}: ${error.message}`));
  await page.clock.setFixedTime(new Date(NOW));

  const shot = async (name, options = {}) => {
    await page.evaluate(() => document.fonts.ready);
    const file = join(outDir, `${name}-${size}.png`);
    await page.screenshot({ path: file, animations: "disabled", caret: "hide", ...options });
    written.push(file);
    console.log(file);
  };
  const pdf = async (name) => {
    const file = join(outDir, `${name}-A4.pdf`);
    const bytes = await page.pdf({ format: "A4", margin: A4_MARGIN });
    writePdf(file, bytes);
    written.push(file);
    console.log(`${file} (${pdfPageCount(bytes) ?? "?"} pages)`);
  };
  const go = async (hash, ready) => {
    await page.goto(`${base}?seed${hash}`);
    await page.locator(ready).first().waitFor();
  };
  // The clock is session state, so it is confirmed again after every reload — through the
  // chip's popover, as the operator does it.
  const confirmClock = async () => {
    await page.locator('[data-chip="clock"] button.chip').click();
    await page.locator('[data-chip="clock"] .popover input[type="checkbox"]').check();
    await page.keyboard.press("Escape");
    await page.locator('[data-chip="clock"] .popover').waitFor({ state: "hidden" });
    // The chip got the focus back; a capture is of the screen, not of the keyboard's place.
    await page.evaluate(() => document.activeElement?.blur());
  };
  // The paper as a picture, at A4's width (210 mm at 96 dpi, the 15 mm margins inside),
  // since not every reviewer can open the PDF beside the report.
  const paper = async (name) => {
    await page.setViewportSize({ width: 794, height: 1123 });
    await page.emulateMedia({ media: "print" });
    await page.evaluate(() => document.fonts.ready);
    const file = join(outDir, `${name}-A4.png`);
    await page.screenshot({
      path: file,
      fullPage: true,
      animations: "disabled",
      caret: "hide",
      style: "main { padding: 15mm !important; }",
    });
    written.push(file);
    console.log(file);
    await page.emulateMedia({ media: "screen" });
    await page.setViewportSize({ width, height });
  };
  // Another incident, or other settings (the text size, the contrast), then a fresh start.
  const reloadWith = async (change, ready) => {
    await page.evaluate(({ incidentId, patch }) => {
      if (incidentId !== undefined) {
        localStorage.setItem("bcentral.currentIncidentId", incidentId);
      }
      if (patch !== undefined) {
        const stored = JSON.parse(localStorage.getItem("bcentral.settings") ?? "{}");
        localStorage.setItem("bcentral.settings", JSON.stringify({ ...stored, ...patch }));
      }
    }, change);
    await page.reload();
    await page.locator(ready).first().waitFor();
    await confirmClock();
  };

  // A fresh browser (P4-06): not a device yet, the enrol card with its six boxes, the setup
  // card under it, the bar saying the box is not connected. Then the settings of an enrolled
  // device are put in place and the app starts over.
  await page.goto(`${base}?seed#/journal`);
  await page.locator("[data-enrol-card] .code-box").first().waitFor();
  await page.locator('[data-chip="sync"]').waitFor();
  await shot("enrol");
  await page.evaluate(() => {
    localStorage.setItem("bcentral.language", "da");
    localStorage.setItem("bcentral.enrol-shot", "done");
  });

  // Seed, then start over on the seeded store.
  await go("#/journal", "main");
  await page.waitForFunction(() => window.__bcentral !== undefined);
  await page.evaluate((envelope) => window.__bcentral.seed(envelope), data.envelope);
  await page.reload();
  await page.locator(".rows-box .rows > li").first().waitFor();
  await confirmClock();

  // The compose card's two tabs (P3-01): New record as it opens, then as an outgoing message
  // (the To and Via controls), then MeshCore.
  await shot("journal");
  await page.locator("#manual-kind").selectOption("message_out");
  await shot("journal-record-out");
  await page.locator("#manual-kind").selectOption("note");
  await page.getByRole("tab", { name: da["journal.compose.title"] }).click();
  await page.locator("#panel-meshcore").waitFor();
  await shot("journal-meshcore");

  // Click to open (P3-04), correct by editing (P3-02): the walkthrough's corrected note
  // opened on its history (the original and the correction) with its "corrected" chip, then
  // the form in place of the newest note's text, prefilled, from the open row's Correct.
  const line = (row) => row.locator(".row-line");
  const correctedNote = page.locator(
    '.rows-box .rows > li[data-entry-id="01JB8ZK3QX9V2M4N6P8R0T2W58"]',
  );
  await correctedNote.scrollIntoViewIfNeeded();
  await line(correctedNote).click();
  await correctedNote.locator(".row-detail").waitFor();
  await shot("journal-corrected");
  // Esc closes the open row (the focus is on its line).
  await page.keyboard.press("Escape");
  await correctedNote.locator(".row-area").waitFor({ state: "hidden" });
  await page.locator(".rows-box").evaluate((box) => box.scrollTo(0, 0));
  const newestNote = page.locator('.rows-box .rows > li[data-type="note"]').first();
  await line(newestNote).click();
  await newestNote.getByRole("button", { name: da["journal.action.correct"] }).click();
  await page.locator("#correction-text").waitFor();
  await shot("journal-correct");
  // Esc cancels the form, a second Esc closes the row.
  await page.keyboard.press("Escape");
  await page.locator("#correction-text").waitFor({ state: "hidden" });
  await page.keyboard.press("Escape");
  await newestNote.locator(".row-area").waitFor({ state: "hidden" });

  // A given-up radio message open: its history with the times and Correct (Retry needs the
  // box's radio, which the preview has no hub for, P4-06).
  const givenUp = page
    .locator('.rows-box .rows > li[data-type="message_out"]:has(.slot[data-shape="cross"])')
    .first();
  await givenUp.scrollIntoViewIfNeeded();
  await line(givenUp).click();
  await givenUp.getByRole("button", { name: da["journal.action.correct"] }).waitFor();
  await shot("journal-open");
  // The send-to-all row open: one row per recipient under it (opening it closed the other).
  const batch = page.locator('.rows-box .rows > li[data-type="batch"]').first();
  await batch.scrollIntoViewIfNeeded();
  await line(batch).click();
  await page.locator('.rows-box .rows > li[data-nested="true"]').first().waitFor();
  await givenUp.locator(".row-area").waitFor({ state: "hidden" });
  await shot("journal-batch");
  // A recipient still pending (P3-08): the open row offers Give up and Correct, no Send (the
  // box is away, P4-06: nothing to send from). Opening it keeps the batch open.
  const queuedRecipient = page
    .locator('.rows-box .rows > li[data-nested="true"]:has(.slot:first-child[data-shape="hollow"])')
    .first();
  await queuedRecipient.scrollIntoViewIfNeeded();
  await line(queuedRecipient).click();
  await queuedRecipient.getByRole("button", { name: da["journal.action.status"] }).waitFor();
  await shot("journal-queued");
  await page.keyboard.press("Escape");
  await queuedRecipient.locator(".row-area").waitFor({ state: "hidden" });
  await page.keyboard.press("Escape");
  await page.locator('.rows-box .rows > li[data-nested="true"]').first().waitFor({
    state: "hidden",
  });

  // A sent message whose receipt is still out (P4-00): Lise's order open on the Give up form
  // — the reason field, Opgiv and Annullér — with the clock in its delivered slot; the side
  // card "Ikke leverede beskeder" lists it, and not the delivered ones.
  await page.locator(".rows-box").evaluate((box) => box.scrollTo(0, 0));
  const waitingRow = page
    .locator(
      '.rows-box .rows > li[data-type="message_out"]:not([data-nested]):has(.slot[data-slot="delivered"][data-shape="clock"])',
    )
    .first();
  await waitingRow.scrollIntoViewIfNeeded();
  await line(waitingRow).click();
  await waitingRow.getByRole("button", { name: da["journal.action.status"] }).click();
  await waitingRow.locator(".row-form input").waitFor();
  await shot("journal-give-up");
  await page.keyboard.press("Escape");
  await waitingRow.locator(".row-form").waitFor({ state: "hidden" });
  await page.keyboard.press("Escape");
  await waitingRow.locator(".row-area").waitFor({ state: "hidden" });

  // A message by hand (P3-07): the walkthrough's courier record open — no status column, no
  // history, no Mark; its point line (closed) and Reopen point · Correct.
  const courierRecord = page.locator(
    '.rows-box .rows > li[data-entry-id="01JB8ZK3QX9V2M4N6P8R0T2W59"]',
  );
  await courierRecord.scrollIntoViewIfNeeded();
  await line(courierRecord).click();
  await courierRecord.locator('[data-point-action="reopenPoint"]').waitFor();
  await shot("journal-by-hand");
  await page.keyboard.press("Escape");
  await courierRecord.locator(".row-area").waitFor({ state: "hidden" });

  // Points (P3-05): the phone call (the open point's origin; Ole's tagged message is the newer
  // incoming row since P4-14) open on its point line and "Luk punkt"; then the newest note
  // open on the Open point form, the title prefilled.
  await page.locator(".rows-box").evaluate((box) => box.scrollTo(0, 0));
  const phoneCall = page.locator(`.rows-box .rows > li[data-entry-id="${data.phoneCallId}"]`);
  await phoneCall.scrollIntoViewIfNeeded();
  await line(phoneCall).click();
  await phoneCall.locator('[data-point-action="closePoint"]').waitFor();
  await shot("journal-point");
  await page.keyboard.press("Escape");
  await phoneCall.locator(".row-area").waitFor({ state: "hidden" });
  await line(newestNote).click();
  await newestNote.getByRole("button", { name: da["journal.point.open"] }).click();
  await page.locator("#point-title").waitFor();
  await shot("journal-point-form");
  await page.keyboard.press("Escape");
  await page.locator("#point-title").waitFor({ state: "hidden" });
  await page.keyboard.press("Escape");
  await newestNote.locator(".row-area").waitFor({ state: "hidden" });

  // The point view as a filter (P4-14): "Vis kun" on the open point in the Points card — the
  // chip in the bar, the rows cut to the point's origin and Ole's tagged message, Ole and Peter
  // as its chips; then ✕ on the chip for All again.
  await page.locator("[data-points] [data-point-filter]").first().click();
  await page.locator(".shell [data-point-filter]").waitFor();
  await page.locator("[data-points] [data-assigned]").first().waitFor();
  await page.locator('.rows-box .rows > li[data-type="message_in"]').first().waitFor();
  await shot("journal-filter");
  await page.locator(".shell [data-point-filter] .chip-remove").click();
  await page.locator(".shell [data-point-filter]").waitFor({ state: "hidden" });
  await page.locator('.rows-box .rows > li[data-type="batch"]').first().waitFor();

  // Every row is one line at rest and stays one line hovered and focused (P3-04). Last on
  // this page: the focus walks the rows, and the cursor it leaves goes with the navigation.
  await measureRows(page, size);

  await go("#/handover", "[data-handover-head]");
  await shot("handover");
  // A given-up row open on the handover: its history, then send by courier and close.
  const handoverGivenUp = page.locator('[data-list="givenUp"] .rows > li').first();
  await line(handoverGivenUp).click();
  await handoverGivenUp.locator(".row-detail").waitFor();
  await shot("handover-open");
  await page.keyboard.press("Escape");
  await handoverGivenUp.locator(".row-area").waitFor({ state: "hidden" });

  // The queue is the box's (P4-06): with no hub in the preview it is empty and says so; the
  // compose card is open on load — a street ticked — with its one-line reason under the text.
  await go("#/queue", ".queue-card");
  await page.locator('.picker th.pick[scope="rowgroup"] input').first().check();
  await page.locator("[data-send-disabled]").waitFor();
  await shot("queue-compose");
  await shot("queue");

  // The register as a contact list (P3-06): the table with the radio column — Grethe and
  // the municipal duty officer with a dash — then the Add contact form with its Radio section,
  // then the list filtered to the contacts without a radio.
  await go("#/register", ".register-box tbody tr");
  await page.locator('.register-box tbody tr[data-radio="false"]').first().waitFor();
  await shot("register-list");
  await page.getByRole("button", { name: da["register.add"], exact: true }).click();
  await page.locator("[data-register-form]").waitFor();
  await shot("register");
  await page.getByRole("button", { name: da["register.cancel"], exact: true }).click();
  await page.locator("[data-register-form]").waitFor({ state: "hidden" });
  await page.locator("[data-register-filter]").selectOption("noRadio");
  await page
    .locator('.register-box tbody tr[data-radio="true"]')
    .first()
    .waitFor({ state: "hidden" });
  await page.locator('.register-box tbody tr[data-radio="false"]').first().waitFor();
  await shot("register-no-radio");

  await go("#/radio", ".card.state");
  await shot("radio");

  await go("#/settings", "main .card");
  await shot("settings");
  if (width === 1280) {
    await shot("settings-full", { fullPage: true });
  }

  await go("#/styleguide", "main .card");
  await shot("styleguide");
  if (width === 1280) {
    await shot("styleguide-full", { fullPage: true });
  }

  // The print pages: the screen with its toolbar, and the paper as A4.
  await go("#/print", ".doc .table tbody tr");
  await shot("print-journal");
  if (width === 1280) {
    await pdf("print-journal");
    await paper("print-journal");
  }
  await go("#/register/print", ".doc .table tbody tr");
  await shot("print-register");
  if (width === 1280) {
    await pdf("print-register");
    await paper("print-register");
  }
  await go("#/handover", "[data-handover-head]");
  await page.emulateMedia({ media: "print" });
  await shot("print-handover", { fullPage: true });
  await page.emulateMedia({ media: "screen" });
  if (width === 1280) {
    await pdf("print-handover");
    await paper("print-handover");
  }

  // The journal in a drill, at the largest size, in high contrast.
  await go("#/journal", ".rows-box");
  await reloadWith({ incidentId: data.drillId }, ".rows-box .rows > li");
  await shot("journal-drill");
  await reloadWith(
    { incidentId: data.realId, patch: { fontSize: "largest" } },
    ".rows-box .rows > li",
  );
  await shot("journal-largest");
  await reloadWith({ patch: { fontSize: "normal", highContrast: true } }, ".rows-box .rows > li");
  await shot("journal-contrast");

  // More than one open operation (P5-27): a second one of the same name, made on a tablet that
  // was apart, is in the journal. The journal page says so in one line, and the switcher lists
  // both under "Åben" — the one open the longest first, each with its time — with the same
  // line and, under it, the sentence naming the open operation where Create was.
  await reloadWith({ patch: { highContrast: false } }, ".rows-box .rows > li");
  await page.evaluate((envelope) => window.__bcentral.seed(envelope), data.secondOpen);
  await page.reload();
  await page.locator(".rows-box .rows > li").first().waitFor();
  await confirmClock();
  await page.locator("main [data-several-open]").waitFor();
  await page.locator("[data-incident-state] button.chip").click();
  await page.locator("[data-incident-state] .popover [data-several-open]").waitFor();
  await page.locator('#incident-select [data-incident-group="open"] option').nth(1).waitFor({
    state: "attached",
  });
  await page.locator("[data-incident-state] .popover [data-one-open]").waitFor();
  await shot("switcher-two-open");

  await context.close();
}

// --- the box portal (P4-10) ------------------------------------------------------------------
//
// No hub serves the preview, so the box's hub is mocked on the preview's own origin with
// Playwright's request routing: first a box in setup mode — the wizard's five steps as the
// operator walks them (the setup password, the association, the generated passphrase, the
// uplink picked from the agent's scan, the passwords), the apply and the done screen with the
// certificate issued, and the two cards (P5-12) — then an operational box as an admin device:
// Settings → Box and the box status page with the agent's full golden status.json
// (box/agent/golden, every block populated), the uplink chip in the bar. P5-20 added the first
// screen with a backup stick in the port and the takeover step it opens, and on Settings → Box
// the display and power cards, the updates card (P5-11), the backups card with a stick in use and
// with one refused in a blue port, and the box after a takeover with the old box seen again.
// P5-31 added the stick read while the box is asked and after no answer (P5-28), the radio page
// with messages the hub holds (P5-30), and the end of the refused list: an operation's row, every
// row naming the hub that refused it.

const API_PREFIXES = [
  "/auth",
  "/sync",
  "/events",
  "/radio",
  "/peers",
  "/box",
  "/admin",
  "/healthz",
  "/version",
  "/.well-known",
];
const SETUP_PASSWORD = "bcentral-setup";
const BOX_HUB_ID = "01JEJ00000000000000000B0X1";
const NET_HUB_ID = "01JEJ00000000000000000N3T1";
const ADMIN_DEVICE_ID = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";

// A copy on the stick (P5-12), as the agent lists it.
function backupCopy(id, at, reason, entries) {
  return {
    id,
    at,
    reason,
    boxName: "gvf",
    sizeBytes: 2_400_000 + entries * 1_000,
    entries,
    incidents: 2,
    register: 27,
    hubVersion: "0.5.0",
    schemaVersion: 7,
  };
}

const BACKUP_COPIES = [
  backupCopy("20261028T183000Z-activity", "2026-10-28T18:30:00Z", "activity", 212),
  backupCopy("20261027T030000Z-weekly", "2026-10-27T03:00:00Z", "weekly", 148),
  backupCopy("20261020T100000Z-before-update", "2026-10-20T10:00:00Z", "before-update", 97),
];

// The stick in the port: in use by box gvf, or refused in a blue port (P5-19).
function backupStick(state) {
  return state === "refused"
    ? {
        state: "refused",
        reason: "superspeed",
        label: null,
        filesystem: null,
        sizeBytes: null,
        freeBytes: null,
        boxName: null,
        adoptedAt: null,
      }
    : {
        state,
        reason: null,
        label: "BACKUP",
        filesystem: "exfat",
        sizeBytes: 32_000_000_000,
        freeBytes: 31_000_000_000,
        boxName: "gvf",
        adoptedAt: "2026-10-20T10:00:00Z",
      };
}

// An age recipient's shape (the public half of a key: no secret).
const RECIPIENT = "age1" + "q".repeat(58);

// GET /box/updates (P5-11): a newer release, the one running, an older one.
const BOX_UPDATES = {
  running: { version: "0.5.0", slot: "a" },
  repository: "twinoak/twinoak.bcentral",
  checkedAt: "2026-10-28T19:30:00Z",
  checkError: null,
  dataSchemaVersion: 7,
  operationOpen: true,
  releases: [
    {
      tag: "v0.6.0",
      version: "0.6.0",
      name: "0.6.0",
      publishedAt: "2026-10-27T12:00:00Z",
      prerelease: false,
      notes: "Backups to a USB stick, the panel display.",
      sizeBytes: 812_000_000,
      schemaVersion: 7,
      state: "newer",
      reasonCode: null,
      reason: null,
    },
    {
      tag: "v0.5.0",
      version: "0.5.0",
      name: "0.5.0",
      publishedAt: "2026-10-15T12:00:00Z",
      prerelease: false,
      notes: null,
      sizeBytes: 798_000_000,
      schemaVersion: 7,
      state: "installed",
      reasonCode: null,
      reason: null,
    },
    {
      tag: "v0.4.2",
      version: "0.4.2",
      name: "0.4.2",
      publishedAt: "2026-10-01T12:00:00Z",
      prerelease: false,
      notes: null,
      sizeBytes: 790_000_000,
      schemaVersion: 6,
      state: "older",
      reasonCode: null,
      reason: null,
    },
  ],
  last: {
    tag: "v0.5.0",
    version: "0.5.0",
    fromVersion: "0.4.2",
    slot: "a",
    result: "installed",
    message: null,
    reasonCode: null,
    at: "2026-10-20T10:05:00Z",
  },
};

// The agent's golden status (box/agent/golden/status-full.json) is written at the agent tests'
// own clock, a year before the captures'. Every time in it is moved by the same amount, so its
// `at` is the capture clock's (P5-25): the copies, the certificate and the samples keep their
// ages, and no capture shows a backup or certificate chip the golden's year would raise.
const ISO_TIME = /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z$/;

function onCaptureClock(value, shiftMs) {
  if (typeof value === "string" && ISO_TIME.test(value)) {
    return new Date(Date.parse(value) + shiftMs).toISOString().replace(".000Z", "Z");
  }
  if (Array.isArray(value)) {
    return value.map((item) => onCaptureClock(item, shiftMs));
  }
  if (value !== null && typeof value === "object") {
    return Object.fromEntries(
      Object.entries(value).map(([key, item]) => [key, onCaptureClock(item, shiftMs)]),
    );
  }
  return value;
}

function goldenStatus() {
  const golden = JSON.parse(
    readFileSync(join(repoDir, "box", "agent", "golden", "status-full.json"), "utf8"),
  );
  return onCaptureClock(golden, Date.parse(NOW) - Date.parse(golden.at));
}

// One mocked box hub per page: `state.mode` decides what /auth/me says; the routes are the
// contract's, with the little the screens read.
async function mockBoxHub(page, origin, state) {
  // The internet hub the box announces is nobody's to call from a capture: the app asks its
  // browser about every hub of its list (P5-16, lib/hubReload.svelte.ts), and that request
  // ends here.
  await page.route(
    (url) => url.origin === "https://hub.bcentral.dk",
    (route) => route.abort(),
  );
  // Every answer carries the hub's Date header at the fixed clock: the board reads the box's
  // time off it (P4-13).
  const json = (route, body, status = 200) =>
    route.fulfill({
      status,
      contentType: "application/json",
      headers: { Date: new Date(NOW).toUTCString() },
      body: JSON.stringify(body),
    });
  const error = (route, status, code) => json(route, { code, message: code }, status);
  const self = { url: origin, role: "box", name: "gvf", hubId: BOX_HUB_ID };
  const net = { url: "https://hub.bcentral.dk", role: "internet", name: "hub", hubId: NET_HUB_ID };
  const me = () => ({
    authenticated: state.mode === "setup" ? state.setupLoggedIn : true,
    ...(state.mode === "operational"
      ? { role: "admin", deviceId: ADMIN_DEVICE_ID, deviceName: "Thomas' iPad" }
      : {}),
    associationId: "01JEJ00000000000000000GVF1",
    hubId: BOX_HUB_ID,
    hubRole: "box",
    mode: state.mode,
    appVersion: "0.5.0",
    hasRadio: true,
    clockTrust: "unknown",
    hubs: state.mode === "operational" ? [self, net] : [self],
  });
  return page.route(
    (url) => url.origin === origin && API_PREFIXES.some((p) => url.pathname.startsWith(p)),
    async (route, request) => {
      const path = new URL(request.url()).pathname;
      const method = request.method();
      if (path === "/auth/me") {
        return json(route, me());
      }
      if (path === "/healthz") {
        return json(route, { ok: true });
      }
      if (path === "/version") {
        return json(route, {
          hubVersion: "0.5.0",
          appVersion: "0.5.0",
          imageVersion: "0.5.0",
          contractVersion: "1.0.0",
        });
      }
      if (path === "/.well-known/bcentral-hub.json") {
        return json(route, {
          hubId: BOX_HUB_ID,
          name: "gvf",
          hubRole: "box",
          publicKey: { kty: "EC", crv: "P-256", x: "x".repeat(43), y: "y".repeat(43) },
          domain: "bcentral.dk",
          appVersion: "0.5.0",
          hubVersion: "0.5.0",
        });
      }
      if (path === "/auth/login" && method === "POST") {
        const body = request.postDataJSON();
        if (body.setupPassword !== undefined) {
          if (!state.buttonPressed) {
            return error(route, 403, "presence_required");
          }
          if (body.setupPassword !== SETUP_PASSWORD) {
            return error(route, 401, "bad_password");
          }
          state.setupLoggedIn = true;
          return json(route, me());
        }
        return json(route, me());
      }
      if (path === "/auth/challenge") {
        return json(route, { nonce: "n".repeat(43), expiresAt: "2026-10-28T19:46:00Z" });
      }
      if (path === "/auth/enroll" && method === "POST") {
        state.enrolled = true;
        return json(
          route,
          { deviceId: ADMIN_DEVICE_ID, role: "admin", associationId: "01JEJ00000000000000000GVF1" },
          201,
        );
      }
      if (path === "/box/presence") {
        // Public in setup mode (P4-18): the wizard's welcome step watches the button.
        return state.mode === "setup"
          ? json(route, state.status().presence)
          : error(route, 404, "not_found");
      }
      if (path === "/box/status") {
        return json(route, state.status());
      }
      if (path === "/box/backups/takeover" && method === "GET") {
        // Setup mode, the button pressed, no session (P5-12): the stick's copies. With
        // `holdOffer` the agent does not answer (P5-28): the request waits until the capture
        // has the hub give up on it with 504 agent_timeout.
        if (state.holdOffer === true) {
          state.answerHeldOffer = () => error(route, 504, "agent_timeout");
          return;
        }
        return state.mode === "setup" && state.offer !== undefined
          ? json(route, state.offer)
          : error(route, 404, "not_found");
      }
      if (path === "/box/backups" && method === "GET") {
        return state.backups === undefined
          ? error(route, 404, "not_found")
          : json(route, state.backups());
      }
      if (path === "/box/updates" && method === "GET") {
        return state.updates === undefined
          ? error(route, 404, "not_found")
          : json(route, state.updates);
      }
      if (path === "/box/config" && method === "GET") {
        return state.config === null ? error(route, 404, "not_found") : json(route, state.config);
      }
      if (path === "/box/config" && method === "PUT") {
        const config = request.postDataJSON();
        delete config.staffPassword;
        delete config.adminPassword;
        delete config.certificate.token;
        state.config = config;
        return json(route, config);
      }
      if (path === "/box/apply" && method === "POST") {
        const answer = {
          at: NOW,
          items: [
            "association",
            "wifi",
            "uplink",
            "passwords",
            "certificate",
            "timezone",
            "ssh",
            "mode",
          ].map((item) => ({ item, result: "applied", reason: null })),
          needsReboot: false,
        };
        // With `holdApply` the agent is still at it (P5-35: the capture of the text said before
        // the wifi goes); the capture answers it.
        const finish = () => {
          state.applied = true;
          state.lastApply = answer;
          return json(route, answer);
        };
        if (state.holdApply === true) {
          state.answerHeldApply = finish;
          return;
        }
        return finish();
      }
      if (path === "/admin/devices") {
        return json(route, [
          {
            deviceId: ADMIN_DEVICE_ID,
            associationId: "01JEJ00000000000000000GVF1",
            name: "Thomas' iPad",
            role: "admin",
            publicKey: { kty: "EC", crv: "P-256", x: "x".repeat(43), y: "y".repeat(43) },
            enrolledAt: "2026-10-28T18:00:00Z",
            enrolledBy: { kind: "admin" },
            enrolledOnHub: BOX_HUB_ID,
            revoked: false,
            updatedAt: "2026-10-28T18:00:00Z",
            lastSeenAt: NOW,
            sessions: 2,
          },
          {
            deviceId: "01JB8ZK3QX9V2M4N6P8R0T2W4Z",
            associationId: "01JEJ00000000000000000GVF1",
            name: "Annes laptop",
            role: "staff",
            publicKey: { kty: "EC", crv: "P-256", x: "a".repeat(43), y: "b".repeat(43) },
            enrolledAt: "2026-10-28T18:30:00Z",
            enrolledBy: { kind: "invitation", deviceId: ADMIN_DEVICE_ID },
            enrolledOnHub: BOX_HUB_ID,
            revoked: false,
            updatedAt: "2026-10-28T18:30:00Z",
            lastSeenAt: "2026-10-28T19:40:00Z",
            sessions: 1,
          },
        ]);
      }
      if (path === "/peers") {
        return json(route, state.status().peers);
      }
      if (path === "/sync/summary") {
        return json(route, {
          hubId: BOX_HUB_ID,
          devices: [],
          incidentsUpdatedAt: null,
          registerUpdatedAt: null,
          devicesUpdatedAt: null,
          eventSeq: 0,
        });
      }
      if (path === "/sync/register") {
        return json(route, { register: [], next: null });
      }
      if (path === "/sync/incidents") {
        return json(route, { incidents: [], next: null });
      }
      if (path === "/sync/entries" && method === "POST") {
        // `state.refuse` picks what this hub refuses of a push (P5-16: the sync popover's list).
        const rejected = state.refuse === undefined ? [] : state.refuse(request.postDataJSON());
        return json(route, { accepted: 0, known: 0, rejected, stamped: [] });
      }
      if (path === "/radio/state") {
        return json(route, {
          connected: true,
          state: "connected",
          reason: null,
          lastHeardAt: "2026-10-28T19:43:00Z",
          blindAfterSeconds: 900,
          selfInfo: null,
          clockDriftSeconds: null,
          companionClock: null,
          contacts: { known: 27, registered: 27, max: 100 },
          queue: {
            phase: "idle",
            waiting: [],
            sending: null,
            active: null,
            nextTransmissionAt: null,
            gapSeconds: 8,
            batches: [],
            errors: {},
          },
          // What the radio heard and the store has not taken yet (P5-30).
          heldMessages: state.heldMessages ?? 0,
          at: "2026-10-28T19:44:00Z",
        });
      }
      if (path === "/radio/contacts") {
        // The radio page's contact list (P5-31, for "radio-held"): none read out here.
        return json(route, []);
      }
      if (path === "/events") {
        // The stream stays open and silent: the client is live, nothing arrives.
        state.pendingStreams.push(route);
        return;
      }
      return error(route, 404, "not_found");
    },
  );
}

async function captureBox(browser, base, width, height, data) {
  const size = `${width}x${height}`;
  const origin = new URL(base).origin;
  const golden = goldenStatus();
  const peer = {
    id: "01JB8ZK3QX9V2M4N6P8R0T2PEER",
    url: "https://hub.bcentral.dk",
    hubId: NET_HUB_ID,
    name: "hub",
    role: "internet",
    publicKey: { kty: "EC", crv: "P-256", x: "x".repeat(43), y: "y".repeat(43) },
    pairedAt: "2026-10-28T18:10:00Z",
    lastAttempt: { at: "2026-10-28T19:44:00Z", ok: true, pulled: 3, pushed: 11, error: null },
    lastSuccessAt: "2026-10-28T19:44:00Z",
    syncing: false,
    updatedAt: "2026-10-28T19:44:00Z",
  };

  // --- setup mode: the wizard --------------------------------------------------------------
  const setup = {
    mode: "setup",
    buttonPressed: true,
    setupLoggedIn: false,
    enrolled: false,
    applied: false,
    config: null,
    pendingStreams: [],
    status() {
      return {
        mode: this.applied && this.certIssued ? "operational" : "setup",
        at: NOW,
        presence: { open: true, until: "2026-10-28T19:55:00Z" },
        uplink: {
          kind: this.applied ? "wifi" : "none",
          up: this.applied,
          ssid: this.applied ? "Hjemmenet" : null,
          scan: [
            { ssid: "Hjemmenet", signal: -58 },
            { ssid: "Naboens net", signal: -74 },
            { ssid: "TDC-9F3A", signal: -81 },
          ],
        },
        ...(this.applied && this.certIssued
          ? {
              cert: { name: "gvf.box.bcentral.dk", daysLeft: 89, notAfter: "2027-01-26T10:00:00Z" },
            }
          : {}),
        // The manual provider (P5-25): the record the box waits for, until the certificate —
        // once the box has named it (P5-35: the step waits for it first).
        ...(this.applied && !this.certIssued && this.manual && this.recordNamed
          ? {
              cert: {
                name: "gvf.box.bcentral.dk",
                daysLeft: null,
                provider: "manual",
                pendingChallenge: {
                  name: "_acme-challenge.gvf.box.bcentral.dk",
                  type: "TXT",
                  value: "acme-challenge-value-not-real-0001",
                  since: "2026-10-28T19:44:00Z",
                },
              },
            }
          : {}),
        // The apply the box has made (P5-35): a wizard loaded again opens at its last step.
        ...(this.lastApply === undefined ? {} : { lastApply: this.lastApply }),
        peers: [],
      };
    },
    certIssued: false,
    // The wizard's last step is captured with the manual provider (P5-25), first while the box
    // has not named the TXT record, then with it (P5-35).
    manual: false,
    recordNamed: false,
    // A backup stick in the port (P5-20): another box's, with its three copies.
    offer: { recipient: RECIPIENT, stick: backupStick("foreign"), copies: BACKUP_COPIES },
  };
  const context = await browser.newContext({
    viewport: { width, height },
    deviceScaleFactor: 1,
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    reducedMotion: "reduce",
  });
  await context.addInitScript(seedSecrets);
  await context.addInitScript(() => {
    localStorage.setItem("bcentral.language", "da");
    Object.defineProperty(navigator.storage, "persist", { value: async () => true });
  });
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  page.on("pageerror", (error) => pageErrors.push(`${size}: ${error.message}`));
  await page.clock.setFixedTime(new Date(NOW));
  await mockBoxHub(page, origin, setup);
  const shot = async (name, options = {}) => {
    await page.evaluate(() => document.fonts.ready);
    const file = join(outDir, `${name}-${size}.png`);
    await page.screenshot({ path: file, animations: "disabled", caret: "hide", ...options });
    written.push(file);
    console.log(file);
  };
  const pdf = async (name) => {
    const file = join(outDir, `${name}-A6.pdf`);
    const bytes = await page.pdf({
      width: "105mm",
      height: "148mm",
      margin: { top: "0", right: "0", bottom: "0", left: "0" },
    });
    writePdf(file, bytes);
    written.push(file);
    console.log(`${file} (${pdfPageCount(bytes) ?? "?"} pages)`);
  };

  // 1. Welcome: the button was pressed (the public presence poll, P4-18), the setup password,
  // then logged in.
  await page.goto(`${base}#/portal`);
  await page.locator('[data-wizard-step="welcome"]').waitFor();
  await page.locator('[data-presence="open"]').waitFor();
  await page.locator("#setup-password").fill(SETUP_PASSWORD);
  await shot("wizard-welcome");
  await page.getByRole("button", { name: da["box.wizard.welcome.login"] }).click();
  await page.locator('[data-presence="open"]').waitFor();
  // The first screen with a stick (P5-20): what it holds, before the takeover step is opened.
  await page.locator('[data-wizard-stick="copies"]').waitFor();
  await page.locator("[data-wizard-takeover]").waitFor();
  await shot("wizard-welcome-stick");
  // The stick read again with no agent answering (P5-28): first while the box is asked, 12 s
  // into the hub's 30 s, then the hub's 504 agent_timeout at 30 s. The clock goes back and the
  // stick is read once more, so the steps below see its copies as before.
  setup.holdOffer = true;
  await page.locator("[data-wizard-stick-read]").click();
  await page.locator('[data-wizard-stick="reading"]').waitFor();
  await page.clock.setFixedTime(new Date(Date.parse(NOW) + 12_000));
  await page.locator('[data-wizard-stick="reading"]', { hasText: /\b12\b/ }).waitFor();
  await page.evaluate(() => document.activeElement?.blur());
  await shot("wizard-stick-reading");
  await page.clock.setFixedTime(new Date(Date.parse(NOW) + 30_000));
  setup.holdOffer = false;
  await setup.answerHeldOffer();
  await page.locator('[data-wizard-stick="noAnswer"]').waitFor();
  await shot("wizard-stick-no-answer");
  await page.clock.setFixedTime(new Date(NOW));
  await page.locator("[data-wizard-stick-read]").click();
  await page.locator('[data-wizard-stick="copies"]').waitFor();
  // The takeover step (P5-12): the copies, the newest picked, the backup key's field; then back.
  await page.locator("[data-wizard-takeover]").click();
  await page.locator('[data-takeover="choosing"] [data-takeover-copy]').first().waitFor();
  await shot("wizard-takeover");
  await page.locator("[data-takeover-back]").click();
  await page.locator('[data-wizard-step="welcome"]').waitFor();
  await page.locator("[data-wizard-new]").click();

  // 2. Association.
  await page.locator('[data-wizard-step="association"]').waitFor();
  await page.locator("#association-name").fill("Grundejerforeningen Vestre Fælled");
  await page.locator("#box-name").fill("gvf");
  await page.locator("[data-box-name-provisional]").waitFor();
  await shot("wizard-association");
  await page.locator("[data-wizard-next]").click();

  // 3. Staff wifi: the default SSID and the generated passphrase.
  await page.locator('[data-wizard-step="wifi"]').waitFor();
  await shot("wizard-wifi");
  await page.locator("[data-wizard-next]").click();

  // 4. Uplink: wifi, picked from the agent's scan.
  await page.locator('[data-wizard-step="uplink"]').waitFor();
  await page.locator('input[name="uplink-kind"][value="wifi"]').check();
  await page.locator("[data-wifi-scan]").waitFor();
  await page.locator("[data-wifi-scan] button", { hasText: "Hjemmenet" }).click();
  await page.locator("#uplink-passphrase").fill("sommerhus2026");
  await shot("wizard-uplink");
  await page.locator("[data-wizard-next]").click();

  // 5. Passwords, the pairing code left empty, the deSEC token.
  await page.locator('[data-wizard-step="passwords"]').waitFor();
  await page.locator("#cert-token").fill("test-desec-token-not-real-0001");
  await shot("wizard-passwords");
  if (width === 1280) {
    await shot("wizard-passwords-full", { fullPage: true });
  }

  // The two cards from the passwords step, then back.
  await page.getByRole("button", { name: da["box.wizard.printCards"] }).first().click();
  await page.locator('[data-printed-card="admin"]').waitFor();
  await shot("cards");
  if (width === 1280) {
    await page.emulateMedia({ media: "print" });
    await pdf("cards");
    await page.emulateMedia({ media: "screen" });
  }
  await page.goBack();
  await page.locator('[data-wizard-step="passwords"]').waitFor();

  // Apply with the manual provider (P5-25): while the agent applies, the text said before the
  // wifi goes (P5-35); then the last step in its three states — waiting for the box to name the
  // TXT record, the record with its two copy buttons (and the same step after a reload, opened
  // there because the box has applied a configuration), and the box in operation with the link
  // to its own name (P5-35). The wizard enrols nobody (P4-18).
  await page.locator('input[name="cert-provider"][value="manual"]').check();
  setup.manual = true;
  setup.holdApply = true;
  await page.locator("[data-wizard-next]").click();
  await page.locator('[data-apply-phase="applying"]').waitFor();
  await page.locator("[data-wizard-rejoin]").waitFor();
  await page.evaluate(() => document.activeElement?.blur());
  await shot("wizard-apply");
  setup.holdApply = false;
  await setup.answerHeldApply();
  await page.locator('[data-wizard-done="setup"]').waitFor();
  await page.locator("[data-first-device]").waitFor();
  await page.locator('[data-done-cert="manual"]').waitFor();
  await page.locator('[data-done-record="waiting"]').waitFor();
  await page.locator('[data-done-record="waiting"]').evaluate((line) => line.scrollIntoView());
  await shot("wizard-done-waiting");
  setup.recordNamed = true;
  await page.locator("[data-done-record] [data-record-value]").waitFor();
  await page.locator("[data-done-record]").evaluate((record) => record.scrollIntoView());
  await shot("wizard-done-record");
  await page.reload();
  await page.locator("[data-wizard-resumed]").waitFor();
  await page.locator("[data-done-record] [data-record-value]").waitFor();
  await shot("wizard-done-resumed");
  setup.certIssued = true;
  await page.locator('[data-wizard-done="operational"]').waitFor();
  await page.locator('[data-done-mode="operational"]').waitFor();
  await shot("wizard-done");
  await context.close();

  // --- operational mode: Settings → Box and the box status page ---------------------------
  const operational = {
    mode: "operational",
    setupLoggedIn: true,
    buttonPressed: false,
    pendingStreams: [],
    config: {
      association: { name: "Grundejerforeningen Vestre Fælled", boxName: "gvf" },
      wifi: { ssid: "BCentral-GVF", passphrase: "korrekt-hest-batteri-7" },
      uplink: { kind: "wifi", wifi: { ssid: "Hjemmenet", passphrase: "sommerhus2026" } },
      certificate: { provider: "desec" },
      timezone: "Europe/Copenhagen",
      ssh: { enabled: false },
      // The panel and the UPS (P5-13, P5-20): the 5-inch display turned half a turn, a Geekworm.
      display: { model: "waveshare-5in", showWifiQr: true, rotation: 180 },
      power: { lossGpio: 6 },
    },
    // The variant of the box (P5-20): "" as the golden says, "refused" a stick in a blue port,
    // "takeover" a box that took over from a copy and has seen the old box on the wifi since.
    variant: "",
    status() {
      const status = {
        ...golden,
        mode: "operational",
        radio: { ...golden.radio, state: "connected" },
        // The hub's word on the radio's receiver (P5-17): switched off, as the firmware ships.
        time: { ...golden.time, gnssFixReason: "receiver_off" },
        peers: [peer],
      };
      if (this.variant === "refused") {
        status.backup = {
          ...golden.backup,
          stick: {
            present: false,
            known: true,
            label: null,
            freeBytes: null,
            refused: "superspeed",
          },
        };
      }
      if (this.variant === "takeover") {
        status.backup = {
          ...golden.backup,
          takeover: {
            state: "done",
            copy: "20261028T183000Z-activity",
            message: null,
            oldBoxSeenAt: "2026-10-28T19:40:00Z",
            oldBoxBssid: "00:c0:ca:98:76:54",
            oldBoxWatched: true,
            previousBoxName: "gvf",
          },
        };
        status.takeover = {
          at: "2026-10-28T19:05:00Z",
          backupAt: "2026-10-28T18:30:00Z",
          previousHubId: "01JEJ00000000000000000B0X0",
          announced: true,
          oldBoxSeenAt: "2026-10-28T19:40:00Z",
          oldBoxBssid: "00:c0:ca:98:76:54",
          oldBoxWatched: true,
          // From the copy's manifest (P5-25): Settings → Box names the box.
          previousBoxName: "gvf",
        };
      }
      return status;
    },
    backups() {
      const refused = this.variant === "refused";
      return {
        recipient: RECIPIENT,
        known: true,
        stick: backupStick(refused ? "refused" : "adopted"),
        copies: refused ? [] : BACKUP_COPIES,
        last: {
          at: "2026-10-28T18:30:00Z",
          result: "ok",
          reason: "activity",
          copy: "20261028T183000Z-activity",
          sizeBytes: 2_612_000,
          message: null,
        },
        newestGoodAt: "2026-10-28T18:30:00Z",
        nextCheckAt: "2026-10-28T20:30:00Z",
        running: false,
        keep: { hours: 48, days: 30, weeks: 52, beforeUpdateDays: 90 },
      };
    },
    updates: BOX_UPDATES,
    // What this hub refuses of a push (P5-16, the "sync-rejected" capture): the two notes typed
    // for the capture — one for its key, one for its operation — the first contact, and (P5-31)
    // the drill, so an operation's row with its "Try again" is in the list too.
    refuse(body) {
      const reasons = { "Nr 7": "key_rotated", Vagtskifte: "unknown_incident" };
      return [
        ...body.entries.flatMap((entry) => {
          const start = Object.keys(reasons).find((text) => (entry.text ?? "").startsWith(text));
          return start === undefined || entry.type !== "note"
            ? []
            : [{ id: entry.id, kind: "entry", reason: reasons[start] }];
        }),
        ...body.register.slice(0, 1).map((entry) => ({
          id: entry.id,
          kind: "register",
          reason: "invalid_schema",
          pointer: "/label",
        })),
        ...(body.incidents ?? [])
          .filter((incident) => incident.id === data.drillId)
          .map((incident) => ({
            id: incident.id,
            kind: "incident",
            reason: "invalid_schema",
            pointer: "/name",
          })),
      ];
    },
  };
  const context2 = await browser.newContext({
    viewport: { width, height },
    deviceScaleFactor: 1,
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    reducedMotion: "reduce",
  });
  await context2.addInitScript((deviceId) => {
    localStorage.setItem(
      "bcentral.settings",
      JSON.stringify({
        operatorName: "Thomas",
        deviceId,
        enrolledOn: location.origin,
        deviceName: "Thomas' iPad",
      }),
    );
    localStorage.setItem("bcentral.language", "da");
    Object.defineProperty(navigator.storage, "persist", { value: async () => true });
  }, ADMIN_DEVICE_ID);
  {
    const page = await context2.newPage();
    page.setDefaultTimeout(20_000);
    page.on("pageerror", (error) => pageErrors.push(`${size}: ${error.message}`));
    await page.clock.setFixedTime(new Date(NOW));
    await mockBoxHub(page, origin, operational);
    const shot = async (name, options = {}) => {
      await page.evaluate(() => document.fonts.ready);
      const file = join(outDir, `${name}-${size}.png`);
      await page.screenshot({ path: file, animations: "disabled", caret: "hide", ...options });
      written.push(file);
      console.log(file);
    };

    await page.goto(`${base}#/box`);
    await page.locator('[data-box-card="association"]').waitFor();
    await page.locator("[data-box-devices] tbody tr").first().waitFor();
    await page.locator('[data-chip="uplink"]').waitFor();
    await shot("box-settings");
    if (width === 1280) {
      await shot("box-settings-full", { fullPage: true });
    }
    // One card at the top of the screen: scrolled to, then the viewport captured.
    const cardShot = async (name, selector, ready = selector) => {
      await page.locator(ready).first().waitFor();
      await page
        .locator(selector)
        .first()
        .evaluate((card) => card.scrollIntoView({ block: "start" }));
      await page.evaluate(() => document.activeElement?.blur());
      await shot(name);
    };
    await cardShot("box-display", '[data-box-card="display"]', "[data-display-rotation]");
    await cardShot("box-power", '[data-box-card="power"]', '[data-ups="signal"]');
    await cardShot("box-updates", "[data-box-updates]", "[data-release]");
    await cardShot("box-backups", "[data-box-backups]", "[data-backup-copy]");
    // The Hubs table inside its card (P5-25), as the devices table is.
    await cardShot("box-peers", "[data-box-peers]", "[data-peers-table] tbody tr");
    // A stick in a blue port (P5-19): the card's sentence, the bar's warning.
    operational.variant = "refused";
    await page.reload();
    await page.locator('[data-box-card="association"]').waitFor();
    await cardShot("box-backups-refused", "[data-box-backups]", '[data-backup-stick="refused"]');
    // A box that took over from a copy (P5-12, P5-19): from which box, when, from which copy,
    // and the old box seen on the wifi.
    operational.variant = "takeover";
    await page.reload();
    await page.locator("[data-box-takeover-old-box]").waitFor();
    await page.evaluate(() => window.scrollTo(0, 0));
    await shot("box-takeover");
    operational.variant = "";

    await page.goto(`${base}#/box/status`);
    await page.locator('[data-status-block="network"][data-fitted="true"]').waitFor();
    await page.locator('[data-status-block="power"] .sparkline').waitFor();
    await shot("box-status");
    if (width === 1280) {
      await shot("box-status-full", { fullPage: true });
    }
    // Settings with the Box card (an operational box, an admin).
    await page.goto(`${base}#/settings`);
    await page.locator("[data-settings-box]").waitFor();
    await shot("settings-box");
    // The radio page while the hub holds two messages the radio heard and the store has not
    // taken yet (P5-30): the warning line above the radio's state.
    operational.heldMessages = 2;
    await page.goto(`${base}#/radio`);
    await page.locator("[data-radio-held]").waitFor();
    await page.evaluate(() => document.activeElement?.blur());
    await shot("radio-held");
    operational.heldMessages = 0;

    // What the hub refused (P5-16): the seeded journal on this device, two notes typed here and
    // refused — the key replaced over seven days ago, an operation the hub does not know — and
    // a contact the hub could not read. The sync popover's count opens the list, newest first.
    await page.goto(`${base}?seed#/journal`);
    await page.waitForFunction(() => window.__bcentral !== undefined);
    await page.evaluate((envelope) => window.__bcentral.seed(envelope), data.envelope);
    await page.evaluate((incidentId) => {
      localStorage.setItem("bcentral.currentIncidentId", incidentId);
    }, data.realId);
    await page.reload();
    await page.locator(".rows-box .rows > li").first().waitFor();
    for (const text of [
      "Nr 7 melder: kælderen er tør, pumpen er slukket og hentes i morgen formiddag",
      "Vagtskifte kl. 22: Anne tager over ved bordet",
    ]) {
      await page.locator("#manual-kind").selectOption("note");
      await page.locator("#manual-text").fill(text);
      await page.locator("#manual-text").press("Control+Enter");
      await page.locator(".rows-box .rows > li", { hasText: text }).first().waitFor();
    }
    await page.locator('[data-chip="sync"] button.chip').click();
    await page.locator("[data-rejected-open]").click();
    await page.locator("[data-rejected-list] li").nth(3).waitFor();
    // Each row names the hub that refused it (P5-28), and the operation's row has its own
    // "Try again" (4.40).
    await page.locator('[data-rejected-list] [data-rejected-hub="gvf"]').first().waitFor();
    await page.locator(`[data-rejected-retry="${data.drillId}"]`).waitFor();
    await page.locator(".toast").waitFor({ state: "hidden" });
    await shot("sync-rejected");
    // The end of the list (P5-31): the operation's row and the contact's, each with the hub's
    // name and its own "Try again".
    await page
      .locator(`[data-rejected-retry="${data.drillId}"]`)
      .evaluate((button) => button.scrollIntoView({ block: "end" }));
    await page.evaluate(() => document.activeElement?.blur());
    await shot("sync-rejected-end");
    await page.keyboard.press("Escape");

    // The page was loaded before the box named its internet hub (P5-16): the browser's own
    // report of a refused connection — here handed to the page as the browser words it, since
    // the preview serves no Content-Security-Policy — and the notice with its Reload button.
    await page.evaluate(() => {
      document.dispatchEvent(
        new SecurityPolicyViolationEvent("securitypolicyviolation", {
          documentURI: location.href,
          blockedURI: "https://hub.bcentral.dk/.well-known/bcentral-hub.json",
          violatedDirective: "connect-src",
          effectiveDirective: "connect-src",
          originalPolicy: "connect-src 'self'",
          disposition: "enforce",
          statusCode: 200,
        }),
      );
    });
    await page.locator("[data-reload-notice]").waitFor();
    await page.locator('[data-chip="sync"] .popover').waitFor({ state: "hidden" });
    await page.evaluate(() => document.activeElement?.blur());
    await shot("reload-notice");
    await context2.close();
  }
}

// --- the board (P4-13) ---------------------------------------------------------------------------
//
// The projector view at 1920 × 1080, at both sizes (`?size=l`, the default, and `?size=xl`),
// against the mocked box hub in operational mode — so the stream is live, the radio connected,
// the uplink chip there and the clock the box's off the stream's heartbeat (P5-01) — and the seeded
// journal of captureSize: its open point and the two closed ones (closed over ten minutes
// before the fixed clock, so gone from the board), the undelivered messages with the half-drained
// send-to-all as one row, the latest twelve lines, the quiet radios.

async function captureBoard(browser, base, data) {
  const [width, height] = BOARD_SIZE;
  const size = `${width}x${height}`;
  const origin = new URL(base).origin;
  const golden = goldenStatus();
  const operational = {
    mode: "operational",
    setupLoggedIn: true,
    buttonPressed: false,
    pendingStreams: [],
    config: null,
    status() {
      return {
        ...golden,
        mode: "operational",
        radio: { ...golden.radio, state: "connected" },
        peers: [],
      };
    },
  };
  const context = await browser.newContext({
    viewport: { width, height },
    deviceScaleFactor: 1,
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    reducedMotion: "reduce",
  });
  // The projector's browser: an enrolled device (the seed's, so the store's counters follow its
  // entries), Danish, the incident chosen once on this browser.
  await context.addInitScript(
    ({ deviceId, incidentId }) => {
      localStorage.setItem(
        "bcentral.settings",
        JSON.stringify({
          operatorName: "Thomas",
          deviceId,
          enrolledOn: location.origin,
          deviceName: "Projektoren",
        }),
      );
      localStorage.setItem("bcentral.language", "da");
      localStorage.setItem("bcentral.currentIncidentId", incidentId);
      Object.defineProperty(navigator.storage, "persist", { value: async () => true });
      // The mocked stream stays open and silent (a fulfilled one would end): the heartbeat the
      // board's clock is read from is dispatched here.
      window.EventSource = class extends EventSource {
        constructor(url, options) {
          super(url, options);
          const data = JSON.stringify({ at: new Date().toISOString() });
          setTimeout(() => this.dispatchEvent(new MessageEvent("heartbeat", { data })), 0);
        }
      };
    },
    { deviceId: data.envelope.deviceId, incidentId: data.realId },
  );
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  page.on("pageerror", (error) => pageErrors.push(`${size}: ${error.message}`));
  await page.clock.setFixedTime(new Date(NOW));
  await mockBoxHub(page, origin, operational);
  const shot = async (name, at = size) => {
    await page.evaluate(() => document.fonts.ready);
    const file = join(outDir, `${name}-${at}.png`);
    await page.screenshot({ path: file, animations: "disabled", caret: "hide" });
    written.push(file);
    console.log(file);
  };

  // Seed on the journal route, then the board: live, the radio connected, the box's clock.
  await page.goto(`${base}?seed#/journal`);
  await page.waitForFunction(() => window.__bcentral !== undefined);
  await page.evaluate((envelope) => window.__bcentral.seed(envelope), data.envelope);
  await page.goto(`${base}?seed${BOARD}`);
  await page.locator("[data-board]").waitFor();
  await page.locator('[data-board][data-freshness="live"]').waitFor();
  await page.locator('[data-chip="radio"][data-tint="neutral"]').waitFor();
  await page.locator('[data-chip="uplink"]').waitFor();
  await page.locator('[data-board-clock="hub"]').waitFor();
  await page.locator("[data-board-latest] > li").first().waitFor();
  await page.locator("[data-board-undelivered] > li").first().waitFor();
  // The open point's assigned contacts as chips (P4-14).
  await page.locator("[data-board-assigned]").first().waitFor();
  await shot("board");
  // The extra-large size for a big room: the hash's query is re-read on the change.
  await page.goto(`${base}?seed${BOARD_XL}`);
  await page.locator('[data-board][data-size="xl"]').waitFor();
  await shot("board-xl");

  // More than one open operation (P5-27), on a 1280 × 720 projector: the board shows the one
  // open the longest and names them all in one line, cut to the width.
  await page.evaluate((envelope) => window.__bcentral.seed(envelope), data.secondOpen);
  await page.setViewportSize({ width: 1280, height: 720 });
  // A change of the hash alone keeps the page, and the seed hook is no sync: load it afresh.
  await page.goto(`${base}?seed${BOARD}`);
  await page.reload();
  await page.locator('[data-board][data-size="l"]').waitFor();
  await page.locator('[data-board][data-freshness="live"]').waitFor();
  await page.locator('[data-board-clock="hub"]').waitFor();
  await page.locator(`[data-board-incident="${data.realId}"]`).waitFor();
  await page.locator("[data-board] [data-several-open]").waitFor();
  await page.locator("[data-board-latest] > li").first().waitFor();
  await shot("board-two-open", "1280x720");
  await context.close();
}

await run();
