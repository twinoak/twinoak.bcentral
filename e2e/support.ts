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
// docker-compose.e2e.yml reads — no hash literal is in the tree. Diceware fixtures, the dev
// passwords of hub/dev/docker-compose.yml, never real ones (tasks/CONVENTIONS.md, "Secrets").
// The first device is enrolled with the admin password; the setup-mode box's login takes the
// setup password, which is the staff password's twin as P4-18 seeded it.
export const STAFF_PASSWORD = "stab-kaffe-lygte-9-nord";
export const ADMIN_PASSWORD = "admin-regn-kort-4-vest";
export const SETUP_PASSWORD = STAFF_PASSWORD;
// The internet hub of docker-compose.e2e.yml (P4-12): its origin as the box pairs with it and
// as a browser at home opens it (playwright.config.ts resolves the name to 127.0.0.1).
export const INTERNET_URL = "https://internet:8443";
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
export function setUplink(up: boolean): void {
  const status = JSON.stringify({
    mode: "operational",
    at: new Date().toISOString(),
    presence: { open: false, until: null },
    uplink: { kind: "ethernet", up, interface: "eth0", at: new Date().toISOString() },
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
// the box's button, ten minutes — written into its status.json as the agent writes it.
export function setPresence(open: boolean): void {
  const until = open ? new Date(Date.now() + 10 * 60_000).toISOString() : null;
  const status = JSON.stringify({
    mode: "setup",
    at: new Date().toISOString(),
    presence: { open, until },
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

// The options every context of a spec shares, from the project's `use`.
export function contextOptions(
  testInfo: TestInfo,
): Parameters<BrowserContext["browser"]>[0] & Record<string, unknown> {
  const use = testInfo.project.use;
  return {
    baseURL: use.baseURL,
    viewport: use.viewport ?? undefined,
    locale: use.locale,
    timezoneId: use.timezoneId,
    bypassCSP: use.bypassCSP,
  };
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
    Object.defineProperty(navigator.storage, "persist", { value: async () => true });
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

// The first device of a fresh hub is enrolled with the admin password straight at the API, from
// inside the browser context with the key the app would make (the enrol card takes a code; the
// admin bootstrap is the portal's, P4-10): the pair goes into the store's `meta` under
// `deviceKey`, the hub answers with the device id, the settings carry it with the origin it was
// enrolled on, and the app starts over as an enrolled device.
export async function enrolAdmin(page: Page, deviceName: string): Promise<void> {
  await page.goto("/#/journal");
  await expect(page.locator("[data-enrol-card]")).toBeVisible();
  const outcome = await page.evaluate(
    async ({ adminPassword, name }) => {
      const open = indexedDB.open("bcentral", 2);
      const db = await new Promise<IDBDatabase>((resolve, reject) => {
        open.onsuccess = () => resolve(open.result);
        open.onerror = () => reject(open.error);
      });
      const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, false, [
        "sign",
        "verify",
      ]);
      await new Promise<void>((resolve, reject) => {
        const tx = db.transaction("meta", "readwrite");
        tx.objectStore("meta").put(
          { privateKey: pair.privateKey, publicKey: pair.publicKey },
          "deviceKey",
        );
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
      });
      const jwk = await crypto.subtle.exportKey("jwk", pair.publicKey);
      const response = await fetch("/auth/enroll", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-BCentral-Request": "1" },
        credentials: "include",
        body: JSON.stringify({
          adminPassword,
          deviceName: name,
          publicKey: { kty: "EC", crv: "P-256", x: jwk.x, y: jwk.y },
        }),
      });
      const body = (await response.json()) as { deviceId?: string };
      if (response.status !== 201) {
        return { error: `${response.status} ${JSON.stringify(body)}` };
      }
      const settings = JSON.parse(localStorage.getItem("bcentral.settings") ?? "{}") as Record<
        string,
        unknown
      >;
      localStorage.setItem(
        "bcentral.settings",
        JSON.stringify({
          ...settings,
          deviceId: body.deviceId,
          enrolledOn: location.origin,
          deviceName: name,
        }),
      );
      return { deviceId: body.deviceId };
    },
    { adminPassword: ADMIN_PASSWORD, name: deviceName },
  );
  if ("error" in outcome) {
    throw new Error(`admin enrol failed: ${outcome.error}`);
  }
  await page.reload();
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

// What A writes locally reaches the hub on the next push (coalesced 300 ms after the write); a
// radio action that names it is refused until then. The test waits on the hub's own state,
// read with the page's session, before it asks the radio for anything.
export async function expectHubHolds(
  page: Page,
  shape: "incidents" | "register",
  name: string,
): Promise<void> {
  await expect
    .poll(
      () =>
        page.evaluate(async (kind) => {
          const response = await fetch(`/sync/${kind}`, { credentials: "include" });
          const body = (await response.json()) as Record<
            string,
            { name?: string; label?: string }[]
          >;
          return (body[kind] ?? []).map((item) => item.name ?? item.label ?? "");
        }, shape),
      { timeout: 10_000 },
    )
    .toContain(name);
}

export async function createIncident(page: Page, name: string, drill: boolean): Promise<void> {
  await page.locator("[data-incident-state] button.chip").click();
  await page.locator("#incident-new").fill(name);
  if (drill) {
    await page.getByLabel(da["journal.incident.drill"]!).check();
  }
  await page.getByRole("button", { name: da["journal.incident.create"]!, exact: true }).click();
  await expect(page.locator(".compose-card")).toBeVisible();
  await expectHubHolds(page, "incidents", name);
}

// The incident is per browser: B picks the one A created once the sync has brought it in. The
// switcher reads its list when it mounts, so the page is reloaded first (a follow-up). An open
// incident shows the compose card; a closed one (P4-14) the closed notice instead — the journal
// derives the state from the entries once they are loaded, so the card is asked for by state,
// never for the moment before the entries arrive (P4-17 found the walkthrough's step 8 leaning
// on that moment).
export async function pickIncident(
  page: Page,
  name: string,
  state: "open" | "closed" = "open",
): Promise<void> {
  await page.reload();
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
  await expectHubHolds(page, "register", label);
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

// One operation is open at a time (P4-14): the real one is closed before a drill is created,
// and reopened once the drill is closed, so the later steps write into it again.
export async function changeIncidentState(page: Page, reason: string): Promise<void> {
  await page.locator("[data-incident-state] button.chip").click();
  await page.locator("#incident-reason").fill(reason);
  await page.locator("#incident-reason").locator("..").locator("..").getByRole("button").click();
  await expect(page.locator("#incident-reason")).toBeHidden();
}

// POST /peers/pair from the box's admin device: the box enrols its key on the internet hub.
export async function pair(
  page: Page,
  url: string,
  code: string,
): Promise<{ id: string; url: string }> {
  const outcome = await page.evaluate(
    async ({ url, code }) => {
      const response = await fetch("/peers/pair", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-BCentral-Request": "1" },
        credentials: "include",
        body: JSON.stringify({ url, code }),
      });
      return {
        status: response.status,
        body: (await response.json()) as { id: string; url: string },
      };
    },
    { url, code },
  );
  if (outcome.status !== 201) {
    throw new Error(`pairing answered ${outcome.status}: ${JSON.stringify(outcome.body)}`);
  }
  return outcome.body;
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
