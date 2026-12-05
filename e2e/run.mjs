// `npm run e2e` (P4-07): build the hub and the fake companion images from this checkout, bring
// the stack of docker-compose.e2e.yml up, wait for the hub, run the Playwright walkthrough, take
// the stack down; the exit code is the test run's. On a failure the containers' logs are kept in
// e2e/test-results/compose.log beside Playwright's own artefacts.
//
// The browser: Playwright's Chromium when it is installed (`npx playwright install chromium`;
// CI does `--with-deps`), else Edge, else Chrome — all Chromium, which is what the app targets.
// E2E_BROWSER_CHANNEL forces one (`msedge`, `chrome`, or an empty string for Playwright's own).
// E2E_KEEP=1 leaves the stack running afterwards, for a look at the hub by hand.
import { spawnSync } from "node:child_process";
import { mkdirSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { chromium } from "@playwright/test";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.join(here, "..");
const hubPort = process.env.E2E_HUB_PORT ?? "8080";
const compose = ["compose", "-f", path.join(here, "docker-compose.e2e.yml"), "-p", "bcentral-e2e"];

function docker(args, options = {}) {
  return spawnSync("docker", [...compose, ...args], { cwd: root, stdio: "inherit", ...options });
}

function step(name, result) {
  const code = result.status ?? 1;
  console.log(`e2e: ${name}: exit ${code}`);
  return code;
}

// The first Chromium that launches, as screenshots.mjs does it; the channel goes to the config.
async function pickChannel() {
  const forced = process.env.E2E_BROWSER_CHANNEL;
  if (forced !== undefined) {
    return forced;
  }
  let lastError;
  for (const channel of ["", "msedge", "chrome"]) {
    try {
      const browser = await chromium.launch({ headless: true, ...(channel === "" ? {} : { channel }) });
      await browser.close();
      return channel;
    } catch (error) {
      lastError = error;
    }
  }
  throw new Error(`no Chromium found; run \`npx playwright install chromium\` (${lastError?.message ?? "unknown"})`);
}

async function waitForHub() {
  const url = `http://localhost:${hubPort}/healthz`;
  for (let i = 0; i < 120; i++) {
    try {
      const response = await fetch(url);
      if (response.ok) {
        console.log(`e2e: hub answers at ${url}`);
        return true;
      }
    } catch {
      // not up yet
    }
    await sleep(1000);
  }
  return false;
}

function keepLogs() {
  const dir = path.join(here, "test-results");
  mkdirSync(dir, { recursive: true });
  const logs = spawnSync("docker", [...compose, "logs", "--no-color"], { cwd: root, encoding: "utf8" });
  writeFileSync(path.join(dir, "compose.log"), `${logs.stdout ?? ""}${logs.stderr ?? ""}`);
  console.log(`e2e: container logs in ${path.join(dir, "compose.log")}`);
}

async function main() {
  const channel = await pickChannel();
  console.log(`e2e: browser ${channel === "" ? "Playwright's Chromium" : `channel ${channel}`}`);

  // A clean start: no volume from an earlier run (the hub would hold its journal and devices).
  docker(["down", "-v", "--remove-orphans"], { stdio: "ignore" });
  if (step("docker compose build", docker(["build"])) !== 0) {
    return 1;
  }
  let code = 1;
  try {
    if (step("docker compose up", docker(["up", "-d"])) !== 0) {
      return 1;
    }
    if (!(await waitForHub())) {
      console.error("e2e: the hub did not answer /healthz within 120 s");
      keepLogs();
      return 1;
    }
    const require = createRequire(import.meta.url);
    const cli = require.resolve("@playwright/test/cli");
    const test = spawnSync(process.execPath, [cli, "test", "--config", path.join(here, "playwright.config.ts")], {
      cwd: root,
      stdio: "inherit",
      env: { ...process.env, E2E_BROWSER_CHANNEL: channel, E2E_HUB_PORT: hubPort },
    });
    code = step("playwright test", test);
    if (code !== 0) {
      keepLogs();
    }
    return code;
  } finally {
    if (process.env.E2E_KEEP === "1") {
      console.log("e2e: E2E_KEEP=1, the stack stays up");
    } else {
      docker(["down", "-v", "--remove-orphans"], { stdio: "ignore" });
    }
  }
}

process.exit(await main());
