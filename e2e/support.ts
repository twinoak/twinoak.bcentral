// What the end-to-end specs share (P4-07, P4-12, P4-16; split out in P4-17 for the second spec):
// the stack's names and seeded passwords, the fake companion's control port, docker compose, the
// screens' locators, and the steps every scenario starts with — enrolling the first device with the
// admin password, minting a code, enrolling with one. Every wait is a Playwright expectation
// polled on the DOM; there is no sleep.
import {
  expect,
  type BrowserContext,
  type Locator,
  type Page,
  type TestInfo,
} from "@playwright/test";
import { execFileSync, spawnSync } from "node:child_process";
import { generateKeyPairSync, randomBytes } from "node:crypto";
import { once } from "node:events";
import { readFileSync } from "node:fs";
import net from "node:net";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
export const repo = path.join(here, "..");
// The staff's words, so a renamed label breaks the test and not a hard-coded Danish string.
export const da = JSON.parse(
  readFileSync(path.join(repo, "app", "src", "i18n", "da.json"), "utf8"),
) as Record<string, string>;

export const COMPOSE = [
  "compose",
  "-f",
  path.join(here, "docker-compose.e2e.yml"),
  "-p",
  "bcentral-e2e",
];
export const CONTROL_PORT = Number(process.env["E2E_CONTROL_PORT"] ?? "5001");
// The stack's passwords, defined here once (P4-21): e2e/run.mjs hashes them with the hub image's
// own `hash-password` when the stack starts and writes the hashes to e2e/.env, which
// docker-compose.e2e.yml reads — no hash literal is in the tree. Diceware fixtures, also the
// passwords of hub/dev/docker-compose.yml, never real ones (tasks/CONVENTIONS.md, "Secrets").
// The first device is enrolled with the admin password; the setup-mode box's login takes the
// setup password, which is the staff password's twin as P4-18 seeded it.
export const STAFF_PASSWORD = "stab-kaffe-lygte-9-nord";
export const ADMIN_PASSWORD = "admin-regn-kort-4-vest";
export const SETUP_PASSWORD = STAFF_PASSWORD;
// The internet hub of docker-compose.e2e.yml (P4-12): its origin as the box pairs with it and
// as a browser at home opens it (*.localhost is 127.0.0.1 to a browser).
export const INTERNET_URL = "https://hub.bcentral.localhost:8443";
// The hub whose vouching codes live 20 s (U3 of uninvited.spec.ts, P5-07). HTTPS under the name
// `localhost` since P5-23: WebKit keeps a `Secure` cookie only from an https origin — on
// http://localhost, where Chromium and Firefox keep it, a session never starts there — and the
// harness's certificate names localhost too.
export const SHORT_URL = `https://localhost:${process.env["E2E_SHORT_PORT"] ?? "8082"}`;
// The box in setup mode of the same stack (P4-18, first-device.spec.ts): a freshly flashed box as
// a browser on the setup wifi finds it, plain HTTP.
export const SETUP_URL = `http://localhost:${process.env["E2E_SETUP_PORT"] ?? "8081"}`;

// --- the fake and the stack -----------------------------------------------------------------

// One command to the fake's control port: connect, one line, read until the fake closes; the
// output lines without the closing `ok`.
export async function fake(command: string): Promise<string[]> {
  const socket = net.createConnection({ host: "127.0.0.1", port: CONTROL_PORT });
  socket.setEncoding("utf8");
  await once(socket, "connect");
  socket.write(`${command}\n`);
  let text = "";
  for await (const chunk of socket) {
    text += chunk as string;
  }
  const lines = text.split("\n").filter((line) => line !== "");
  if (lines.at(-1) !== "ok") {
    throw new Error(`fake companion did not answer "${command}" with ok: ${JSON.stringify(text)}`);
  }
  return lines.slice(0, -1);
}

export function compose(...args: string[]): void {
  execFileSync("docker", [...COMPOSE, ...args], { stdio: "inherit", cwd: repo });
}

export function composeLogs(): string {
  return execFileSync("docker", [...COMPOSE, "logs", "--no-color", "--tail", "300"], {
    cwd: repo,
    encoding: "utf8",
  });
}

// `bcentral box add e2e` on the internet hub: the one-time pairing code, on stdout.
export function pairingCode(): string {
  const out = execFileSync(
    "docker",
    [...COMPOSE, "exec", "-T", "internet", "dotnet", "bcentral.dll", "box", "add", "e2e"],
    { cwd: repo, encoding: "utf8", stdio: ["ignore", "pipe", "inherit"] },
  );
  const code = out.trim().split("\n").at(-1)?.trim() ?? "";
  if (!/^[A-Z2-7]{16}$/.test(code)) {
    throw new Error(`box add did not print a pairing code: ${JSON.stringify(out)}`);
  }
  return code;
}

// The box agent is the test: status.json under the box's /data with the uplink flag, written
// whole and renamed into place as the agent does (contract BoxStatus; sync-protocol.md "One
// round between hubs": the round runs while `uplink.up` is true, never while it is false).
// `blocks` are more of the agent's blocks for the same file (P5-20: the `time` block, which the
// hub puts its GNSS reason into).
export function setUplink(up: boolean, blocks: Record<string, unknown> = {}): void {
  const status = JSON.stringify({
    mode: "operational",
    at: new Date().toISOString(),
    presence: { open: false, until: null },
    uplink: { kind: "ethernet", up, interface: "eth0", at: new Date().toISOString() },
    ...blocks,
  });
  compose(
    "exec",
    "-T",
    "hub",
    "sh",
    "-c",
    `printf '%s' '${status}' > /data/status.json.tmp && mv /data/status.json.tmp /data/status.json`,
  );
}

// The box agent of the setup-mode box is the test too (P4-18): the presence window — a press on
// the box's button, ten minutes — written into its status.json as the agent writes it. `blocks`
// are more of the agent's blocks for the same file (P5-35: `lastApply`, written in the same step
// as the apply's result, and the cert block with the TXT record); no single quote in them.
export function setPresence(open: boolean, blocks: Record<string, unknown> = {}): void {
  const until = open ? new Date(Date.now() + 10 * 60_000).toISOString() : null;
  const status = JSON.stringify({
    mode: "setup",
    at: new Date().toISOString(),
    presence: { open, until },
    ...blocks,
  });
  compose(
    "exec",
    "-T",
    "setup",
    "sh",
    "-c",
    `printf '%s' '${status}' > /data/status.json.tmp && mv /data/status.json.tmp /data/status.json`,
  );
}

// --- the box agent, played by the test (P5-23) ------------------------------------------------

// The hub and the agent talk through files under the hub's /data (hub/BCentral.Hub/Box/
// BoxFiles.cs): the hub writes a request flag and waits for the result file that names the
// request. The stack has no agent, so a spec that walks the setup wizard answers the flags
// itself. A file of the setup-mode box's /data, or null while it is not there.
export function readBoxFile(name: string): string | null {
  const result = spawnSync("docker", [...COMPOSE, "exec", "-T", "setup", "cat", `/data/${name}`], {
    cwd: repo,
    encoding: "utf8",
  });
  return result.status === 0 ? result.stdout : null;
}

// The agent's answer, written whole and renamed into place; the flag it answers is taken, as
// the agent takes it. `answer` must hold no single quote (it goes through one `sh -c`).
function writeBoxAnswer(name: string, answer: unknown, flag: string): void {
  const json = JSON.stringify(answer);
  if (json.includes("'")) {
    throw new Error(`an agent answer with a single quote cannot be written: ${json}`);
  }
  compose(
    "exec",
    "-T",
    "setup",
    "sh",
    "-c",
    `printf '%s' '${json}' > /data/${name}.tmp && mv /data/${name}.tmp /data/${name} && rm -f /data/${flag}`,
  );
}

// Waits for the hub's request `flag` on the setup-mode box and answers it as the agent would:
// `answer` gets the flag's text (a request id, or the request as JSON) and gives the result
// file's content. The request is returned, for the test to look at what the hub passed on.
export async function answerAgent(
  flag: string,
  result: string,
  answer: (request: string) => unknown,
  timeout = 30_000,
): Promise<string> {
  let request: string | null = null;
  await expect
    .poll(
      () => {
        request = readBoxFile(flag);
        return request;
      },
      { timeout, intervals: [200] },
    )
    .not.toBeNull();
  const text = (request as unknown as string).trim();
  writeBoxAnswer(result, answer(text), flag);
  return text;
}

// bech32 (BIP 173), which `age` writes its keys in.
function bech32(prefix: string, bytes: Uint8Array): string {
  const alphabet = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
  const values: number[] = [];
  let buffer = 0;
  let bits = 0;
  for (const byte of bytes) {
    buffer = (buffer << 8) | byte;
    bits += 8;
    while (bits >= 5) {
      bits -= 5;
      values.push((buffer >> bits) & 31);
    }
    buffer &= (1 << bits) - 1;
  }
  if (bits > 0) {
    values.push((buffer << (5 - bits)) & 31);
  }
  const generators = [0x3b6a57b2, 0x26508e6d, 0x1ea119fa, 0x3d4233dd, 0x2a1462b3];
  const codes = [...prefix].map((character) => character.charCodeAt(0));
  let checksum = 1;
  for (const value of [
    ...codes.map((code) => code >> 5),
    0,
    ...codes.map((code) => code & 31),
    ...values,
    0,
    0,
    0,
    0,
    0,
    0,
  ]) {
    const top = checksum >>> 25;
    checksum = ((checksum & 0x1ffffff) << 5) ^ value;
    for (let index = 0; index < 5; index++) {
      if (((top >>> index) & 1) === 1) {
        checksum ^= generators[index]!;
      }
    }
  }
  checksum ^= 1;
  for (let index = 0; index < 6; index++) {
    values.push((checksum >>> (5 * (5 - index))) & 31);
  }
  return `${prefix}1${values.map((value) => alphabet[value]).join("")}`;
}

// What a takeover needs of `age`, made when the test runs (no key is in the tree,
// tasks/CONVENTIONS.md "Secrets"): `recipient`, the public half of a one-time X25519 key as the
// agent offers it (`age1…`), and `identity`, a backup key as an admin card carries it
// (`AGE-SECRET-KEY-1…`) — 32 random bytes that open nothing.
export function takeoverKeys(): { recipient: string; identity: string } {
  const { publicKey } = generateKeyPairSync("x25519");
  const raw = publicKey.export({ type: "spki", format: "der" }).subarray(-32);
  return {
    recipient: bech32("age", raw),
    identity: bech32("age-secret-key-", randomBytes(32)).toUpperCase(),
  };
}

// `bcentral verify …` inside a hub container (P4-16): the CLI's exit code and its lines; `input`
// goes to its stdin (`verify -`).
export function hubVerify(
  service: "hub" | "internet",
  args: string[],
  input?: string,
): { status: number; output: string } {
  const result = spawnSync(
    "docker",
    [...COMPOSE, "exec", "-T", service, "dotnet", "bcentral.dll", "verify", ...args],
    { cwd: repo, encoding: "utf8", input: input ?? "" },
  );
  return { status: result.status ?? 1, output: `${result.stdout}${result.stderr}` };
}

// --- the browser contexts -------------------------------------------------------------------

// The options every context of a spec shares, from the project's `use`. No context sets the
// page's Content-Security-Policy aside (P5-23): the browser enforces the header the hub serves,
// as the staff's browsers do, and `watchPolicy` below records what it refuses.
export function contextOptions(
  testInfo: TestInfo,
): Parameters<BrowserContext["browser"]>[0] & Record<string, unknown> {
  const use = testInfo.project.use;
  return {
    baseURL: use.baseURL,
    viewport: use.viewport ?? undefined,
    locale: use.locale,
    timezoneId: use.timezoneId,
    ignoreHTTPSErrors: use.ignoreHTTPSErrors,
  };
}

// --- the page's Content-Security-Policy (P5-23) -----------------------------------------------

// One thing a browser refused a page: the `securitypolicyviolation` event's own fields, or what
// could be read out of the console's sentence about it (the engines word it differently; the
// sentence is kept whole in `text`).
export interface Refusal {
  context: string;
  via: "event" | "console";
  directive: string;
  blocked: string;
  source: string;
  line: number;
  column: number;
  page: string;
  text: string;
}

// A refusal a step says it expects: this context, this directive, this origin, and why.
interface Expected {
  context: string;
  directive: string;
  origin: string;
  why: string;
}

const refused: Refusal[] = [];
const expected: Expected[] = [];
const expectedSeen: Refusal[] = [];

const POLICY_WORDS = /Content[- ]Security[- ]Policy/i;
const DIRECTIVE =
  /\b((?:default|script|style|img|font|connect|manifest|worker|frame|media|object|child)-src(?:-elem|-attr)?|frame-ancestors|base-uri|form-action)\b/;

// A console sentence that names no directive says what was refused in words (Chromium, for a
// fetch: "Refused to connect because it violates the document's Content Security Policy").
function consoleDirective(text: string): string {
  if (/Refused to connect/i.test(text)) {
    return "connect-src";
  }
  if (/stylesheet|inline style/i.test(text)) {
    return "style-src";
  }
  if (/script/i.test(text)) {
    return "script-src";
  }
  return "unknown";
}

function isExpected(refusal: Refusal): boolean {
  return expected.some(
    (entry) =>
      entry.context === refusal.context &&
      refusal.directive.startsWith(entry.directive) &&
      (refusal.blocked.startsWith(entry.origin) || refusal.text.includes(entry.origin)),
  );
}

function record(refusal: Refusal): void {
  if (isExpected(refusal)) {
    expectedSeen.push(refusal);
  } else {
    refused.push(refusal);
  }
}

// Every refusal of a context's pages is recorded from here on: the browser's own
// `securitypolicyviolation` events, handed out of the page by an init script, and the console's
// messages about the policy. Called once per context, before its first page is opened.
export async function watchPolicy(context: BrowserContext, name: string): Promise<void> {
  await context.exposeBinding(
    "bcentralPolicyRefusal",
    (
      _source,
      report: {
        directive: string;
        blocked: string;
        source: string;
        line: number;
        column: number;
        page: string;
      },
    ) => {
      record({ context: name, via: "event", text: "", ...report });
    },
  );
  await context.addInitScript(() => {
    document.addEventListener("securitypolicyviolation", (event) => {
      const report = (
        globalThis as unknown as { bcentralPolicyRefusal: (report: unknown) => Promise<void> }
      ).bcentralPolicyRefusal;
      void report({
        directive: event.effectiveDirective,
        blocked: event.blockedURI,
        source: event.sourceFile,
        line: event.lineNumber,
        column: event.columnNumber,
        page: event.documentURI,
      });
    });
  });
  context.on("console", (message) => {
    const text = message.text();
    if (!POLICY_WORDS.test(text)) {
      return;
    }
    const location = message.location();
    record({
      context: name,
      via: "console",
      directive: DIRECTIVE.exec(text)?.[1] ?? consoleDirective(text),
      blocked: (/https?:\/\/[^\s'"“”‘’,)]+/.exec(text)?.[0] ?? "").replace(/\.$/, ""),
      source: location.url,
      line: location.lineNumber,
      column: location.columnNumber,
      page: message.page()?.url() ?? "",
      text,
    });
  });
}

// A step says that `context` will be refused `directive` for `origin` from here on, and why;
// the function it returns ends the expectation. Anything else a browser refuses fails the step.
export function expectRefusal(
  context: string,
  directive: string,
  origin: string,
  why: string,
): () => void {
  const entry = { context, directive, origin, why };
  expected.push(entry);
  return () => {
    const index = expected.indexOf(entry);
    if (index >= 0) {
      expected.splice(index, 1);
    }
  };
}

// The expected refusals recorded so far for a context (step 12c reads them: the refusal it is
// about must have happened).
export function expectedRefusals(context: string): readonly Refusal[] {
  return expectedSeen.filter((refusal) => refusal.context === context);
}

export function describeRefusal(refusal: Refusal): string {
  const where =
    refusal.source === ""
      ? "no source file"
      : `${refusal.source}:${refusal.line}:${refusal.column}`;
  const said = refusal.text === "" ? "" : ` — ${refusal.text}`;
  return `${refusal.context}: ${refusal.directive} refused ${refusal.blocked === "" ? "(nothing named)" : refusal.blocked} at ${where} on ${refusal.page} [${refusal.via}]${said}`;
}

// The refusals nobody expected since the last call; a spec's afterEach hands them to
// `failOnRefusals` once it has kept the screens.
export function takeRefusals(): Refusal[] {
  return refused.splice(0, refused.length);
}

// A step that has already failed (P5-37): Playwright's failure screenshot injects a <style> into
// every open page, which WebKit's policy refuses — a console line and an event a page — before the
// spec's afterEach runs, so they are in `unexpected`; a step whose only fault was its assertion
// then read as "N unexpected refusals" too (the WebKit smoke step K6 on GitHub, #63: two, for the
// one page still open). Its refusals are printed and not counted: the step is red already and
// keeps its own message. A step that passed fails on any refusal as before.
export function failOnRefusals(unexpected: readonly Refusal[], failedAlready = false): void {
  if (unexpected.length === 0) {
    return;
  }
  const lines = unexpected.map(describeRefusal);
  if (failedAlready) {
    for (const line of lines) {
      console.log(
        `policy (the step had already failed; its failure screenshots inject styles, not counted): ${line}`,
      );
    }
    return;
  }
  for (const line of lines) {
    console.log(`policy: ${line}`);
  }
  throw new Error(
    `the browser refused the page ${unexpected.length} thing(s) under its Content-Security-Policy that the step did not expect:\n${lines.join("\n")}`,
  );
}

// After a spec's afterEach has taken its own screenshots (P5-37): what they made the browser refuse
// (the same injected style) was recorded after the step's list was taken, and would otherwise be
// the next step's "unexpected" refusals. Printed and dropped.
export function dropScreenshotRefusals(): void {
  for (const refusal of refused.splice(0, refused.length)) {
    console.log(
      `policy (during the harness's screenshots, not counted): ${describeRefusal(refusal)}`,
    );
  }
}

// A spec ends: nothing expected is left over for the next spec in the same worker.
export function endPolicyWatch(): void {
  refused.splice(0, refused.length);
  expected.splice(0, expected.length);
  expectedSeen.splice(0, expectedSeen.length);
}

// What the staff's browser holds before the app starts: the operator's name and Danish; the
// device id comes from the hub at enrolment. Headless Chromium refuses persistent storage,
// which an installed app is granted, so the promise is given here.
export async function prepareContext(context: BrowserContext, operator: string): Promise<void> {
  await context.addInitScript((name: string) => {
    if (localStorage.getItem("bcentral.settings") === null) {
      localStorage.setItem("bcentral.settings", JSON.stringify({ operatorName: name }));
      localStorage.setItem("bcentral.language", "da");
    }
    // (An engine without the storage manager on this origin has nothing to promise.)
    if (navigator.storage !== undefined) {
      Object.defineProperty(navigator.storage, "persist", { value: async () => true });
    }
  }, operator);
}

// --- the screens --------------------------------------------------------------------------

export function timelineRow(page: Page, text: string): Locator {
  return page.locator(".timeline .rows > li", { hasText: text }).first();
}

export function slot(row: Locator, name: "sent" | "delivered"): Locator {
  return row.locator(`.slot[data-slot="${name}"]`).first();
}

export function chip(page: Page, id: "sync" | "radio"): Locator {
  return page.locator(`[data-chip="${id}"]`);
}

export function chipLabel(page: Page, id: "sync" | "radio"): Locator {
  return chip(page, id).locator(".chip-label");
}

export async function expectSyncLive(page: Page, timeout = 30_000): Promise<void> {
  await expect(chip(page, "sync")).toHaveAttribute("data-tint", "neutral", { timeout });
}

export async function expectRadio(
  page: Page,
  state: "connected" | "disconnected",
  timeout = 60_000,
): Promise<void> {
  await expect(chipLabel(page, "radio")).toHaveText(da[`radio.status.${state}`]!, { timeout });
  await expect(chip(page, "radio")).toHaveAttribute(
    "data-tint",
    state === "connected" ? "neutral" : "danger",
    { timeout },
  );
}

// The first device of a fresh hub is enrolled the way a person does it (the contract's
// first-device rule, P4-18): "Enrol this device" under the code boxes of the enrol card, the
// device name, the admin password, Enrol. The app makes the key, the hub answers with the device
// id, and the sync starts by itself (P5-01): the chip is there without a page load.
export async function enrolAdmin(page: Page, deviceName: string): Promise<void> {
  await page.goto("/#/journal");
  await expect(page.locator("[data-enrol-card]")).toBeVisible();
  await page.locator("[data-enrol-admin] button").click();
  await page.locator("#enrol-device-name").fill(deviceName);
  await page.locator("#enrol-admin-password").fill(ADMIN_PASSWORD);
  await page.locator("[data-enrol-admin-submit]").click();
  await expect(page.locator("[data-enrol-card]")).toBeHidden();
  await expect(chip(page, "sync")).toBeVisible();
}

// "Let someone in" on a logged-in device: the six-digit code from the operator chip's popover.
// `countdown` is what the popover must show first ("5:00" for the contract's five minutes).
export async function mintInvitation(
  page: Page,
  countdown: string | RegExp = "5:00",
): Promise<string> {
  await page.locator("[data-operator] button.chip").click();
  await page.getByRole("button", { name: da["invite.action"]! }).click();
  const code = await page.locator("[data-invitation-code]").getAttribute("data-invitation-code");
  await expect(page.locator("[data-invitation-countdown]")).toContainText(countdown);
  await page.keyboard.press("Escape");
  if (code === null || !/^[0-9]{6}$/.test(code)) {
    throw new Error(`no invitation code on the popover: ${String(code)}`);
  }
  return code;
}

// A fresh browser: the enrol card, the code typed digit by digit, the device name, Join.
export async function typeCode(page: Page, code: string, deviceName: string): Promise<void> {
  await page.goto("/#/journal");
  await expect(page.locator("[data-enrol-card]")).toBeVisible();
  await page.locator("[data-enrol-boxes] input").first().click();
  await page.keyboard.type(code, { delay: 30 });
  await page.locator("#enrol-device-name").fill(deviceName);
  await page.getByRole("button", { name: da["enrol.join"]!, exact: true }).click();
}

export async function enrolWithCode(page: Page, code: string, deviceName: string): Promise<void> {
  await typeCode(page, code, deviceName);
  await expect(page.locator("[data-enrol-card]")).toBeHidden();
}

// The device id the app holds (the hub minted it at enrolment).
export async function deviceIdOf(page: Page): Promise<string> {
  return page.evaluate(
    () =>
      (JSON.parse(localStorage.getItem("bcentral.settings") ?? "{}") as { deviceId: string })
        .deviceId,
  );
}

// The projector's view of the same journal (P4-13): the live chip's word is the freshness.
export async function expectBoard(
  board: Page,
  freshness: "live" | "offline" | "loggedOut",
  timeout = 30_000,
): Promise<void> {
  await expect(board.locator("[data-board]")).toHaveAttribute("data-freshness", freshness, {
    timeout,
  });
  if (freshness === "live") {
    await expect(board.locator("[data-board-band]")).toHaveCount(0);
  } else if (freshness === "offline") {
    await expect(board.locator(`[data-board-band="${freshness}"]`)).toBeVisible();
  }
}

// A radio action right after a local write needs no wait here (P5-01): the app flushes its
// pending push before it asks the hub, so the incident or contact created a moment ago is known.
export async function createIncident(page: Page, name: string, drill: boolean): Promise<void> {
  await page.locator("[data-incident-state] button.chip").click();
  await page.locator("#incident-new").fill(name);
  if (drill) {
    await page.getByLabel(da["journal.incident.drill"]!).check();
  }
  await page.getByRole("button", { name: da["journal.incident.create"]!, exact: true }).click();
  await expect(page.locator(".compose-card")).toBeVisible();
}

// The one operation of a hub several specs share (`short`: screens.spec.ts, and smoke.spec.ts in
// every engine): opened by the first to get there, picked by the rest, and left open — one is
// open at a time, so the engines cannot each have their own (P5-27), and closing it at the end of
// a spec would need the close to reach the hub before the spec's browsers go: the app pushes
// 300 ms after a write, and a close that has not left its browser is known to nobody else, so
// the next browser rightly reads the operation as open (P5-23's first follow-up, P5-27's
// report). Whether it exists is asked of the hub, not read off the page (the page's list trails
// the sync): a spec's first browser calls this, its other browsers pick the operation with
// `pickIncident`, which waits for the sync to bring it.
export const SHORT_OPERATION = "Skærme og røgprøve";

export async function openSharedIncident(page: Page): Promise<void> {
  await expectSyncLive(page);
  if ((await incidentNames(page)).includes(SHORT_OPERATION)) {
    await pickIncident(page, SHORT_OPERATION);
  } else {
    await createIncident(page, SHORT_OPERATION, false);
  }
}

// The incident is per browser: B picks the one A created once the sync has brought it in — the
// switcher re-reads its list on every synced change (P5-01), so the option appears by itself.
// An open incident shows the compose card; a closed one (P4-14) the closed notice instead; the
// journal shows neither until the incident's entries are loaded.
export async function pickIncident(
  page: Page,
  name: string,
  state: "open" | "closed" = "open",
): Promise<void> {
  await expectSyncLive(page);
  await page.locator("[data-incident-state] button.chip").click();
  await expect(page.locator("#incident-select option", { hasText: name })).toBeAttached();
  await page.locator("#incident-select").selectOption({ label: name });
  if (state === "open") {
    await expect(page.locator(".compose-card")).toBeVisible();
  } else {
    await expect(page.locator("[data-incident-closed]")).toBeVisible();
    await expect(page.locator(".compose-card")).toHaveCount(0);
  }
}

export async function addRadioContact(page: Page, label: string, publicKey: string): Promise<void> {
  await page.goto("/#/register");
  await page.getByRole("button", { name: da["register.add"]!, exact: true }).first().click();
  await page.locator("#register-label").fill(label);
  await page.locator("#register-public-key").fill(publicKey);
  await page.getByRole("button", { name: da["register.save"]!, exact: true }).click();
  await expect(page.locator("[data-register-form]")).toBeHidden();
}

export async function sendMeshCore(page: Page, recipient: string, text: string): Promise<void> {
  await page.getByRole("tab", { name: da["journal.compose.title"]! }).click();
  await page.locator("#send-recipient").selectOption({ label: recipient });
  await page.locator("#send-text").fill(text);
  await page.locator("#send-text").press("Control+Enter");
}

export async function addNote(page: Page, text: string): Promise<void> {
  await page.getByRole("tab", { name: da["journal.add.title"]! }).click();
  await page.locator("#manual-kind").selectOption("note");
  await page.locator("#manual-text").fill(text);
  await page.locator("#manual-text").press("Control+Enter");
}

// Waits for `done` in the page, checked every frame (P5-29): a step that must act inside the
// 300 ms after a write cannot wait on an expectation, whose polls are 100 ms and more apart.
export async function everyFrameUntil(page: Page, done: () => boolean): Promise<void> {
  await page.waitForFunction(done, undefined, { polling: "raf", timeout: 20_000 });
}

// Closes a page at once the way its user does — closed, not killed (P5-29): the page's own
// `visibilitychange` and `pagehide` run, as when a tab is closed or a lid shut. Returns the sync
// client's console lines about the push it made as it went ("sync: page hidden: …"), read once
// the page is gone.
export async function closeAtOnce(page: Page): Promise<string[]> {
  const lines: string[] = [];
  // On the context: a page that is closing may hand its last lines to the context only.
  page.context().on("console", (message) => {
    if (message.page() === page && message.text().includes("sync: page hidden")) {
      lines.push(message.text());
    }
  });
  // Without `runBeforeUnload` (the app has no beforeunload handler): with it, Playwright's
  // WebKit never finished the close (P5-29).
  await page.close();
  return lines;
}

// One operation is open at a time (P4-14): the real one is closed before a drill is created,
// and reopened once the drill is closed, so the later steps write into it again.
export async function changeIncidentState(page: Page, reason: string): Promise<void> {
  await page.locator("[data-incident-state] button.chip").click();
  await page.locator("#incident-reason").fill(reason);
  await page.locator("#incident-reason").locator("..").locator("..").getByRole("button").click();
  await expect(page.locator("#incident-reason")).toBeHidden();
}

// The pairing as the box's admin does it (P5-15): Settings → Box, the internet hub's address
// and the code. Before Pair the card says what the pairing will do to the box's association id
// (`advice`: the card's data-pair-advice the caller expects); then the peer row is there.
export async function pairInPortal(
  page: Page,
  url: string,
  code: string,
  advice: "willJoin" | null,
): Promise<void> {
  await page.goto("/#/box");
  await page.locator("#box-pair-url").fill(url);
  // The field holds what was typed and nothing else (P5-38: the page's prefill once landed in
  // front of it, and the step then failed 20 s later on the advice with nothing to go by).
  await expect(page.locator("#box-pair-url")).toHaveValue(url);
  if (advice !== null) {
    await expect(page.locator(`[data-pair-advice="${advice}"]`)).toBeVisible();
  }
  await page.locator("#box-pair-code").fill(code);
  await page.getByRole("button", { name: da["box.peers.pair"]!, exact: true }).click();
  await expect(page.locator("tr[data-peer]")).toHaveCount(1);
}

// The association a hub serves, from its identity document (public) on the page's own hub. Read
// by the page — a browser resolves *.localhost, node does not — so the page must be on the hub.
export async function associationOf(page: Page): Promise<string> {
  return page.evaluate(async () => {
    const response = await fetch("/.well-known/bcentral-hub.json");
    return ((await response.json()) as { associationId: string }).associationId;
  });
}

// GET /auth/me with the page's session.
export async function me(
  page: Page,
): Promise<{ authenticated: boolean; associationId?: string; deviceId?: string }> {
  return page.evaluate(async () => {
    const response = await fetch("/auth/me", { credentials: "include" });
    return (await response.json()) as {
      authenticated: boolean;
      associationId?: string;
      deviceId?: string;
    };
  });
}

// The incidents a hub holds, read with the page's session: what has crossed the peer link.
export async function incidentNames(page: Page): Promise<string[]> {
  return page.evaluate(async () => {
    const response = await fetch("/sync/incidents", { credentials: "include" });
    const body = (await response.json()) as { incidents?: { name: string }[] };
    return (body.incidents ?? []).map((incident) => incident.name);
  });
}

// The sync chip's popover on a box carries the peer line (P4-12): open, read, close.
export async function expectPeerLine(page: Page, text: string): Promise<void> {
  await chip(page, "sync").locator("button.chip").click();
  await expect(chip(page, "sync")).toContainText(text);
  await page.keyboard.press("Escape");
}
