// `npm run e2e` (P4-07): build the hub and the fake companion images from this checkout, write
// the hubs' self-signed certificate (P4-12) and the hashes of the stack's passwords (P4-21,
// hashes.mjs), bring the stack of docker-compose.e2e.yml up, wait for the hubs, run the Playwright
// specs, take the stack down and delete e2e/.env; the exit code is the test run's. On a failure
// the containers' logs are kept in e2e/test-results/compose.log beside Playwright's own artefacts.
//
// The browser: Playwright's Chromium when it is installed (`npx playwright install chromium`;
// CI does `--with-deps`), else Edge, else Chrome — all Chromium, which is what the app targets.
// E2E_BROWSER_CHANNEL forces one (`msedge`, `chrome`, or an empty string for Playwright's own).
// The smoke spec (P5-23) also runs in Playwright's WebKit and Firefox (`npx playwright install
// webkit firefox`; CI: .github/actions/smoke-engines): both must start, or the run ends before the
// stack is built — a run without them would pass with the iPads' engine untested. E2E_ENGINES
// narrows the list by hand (`E2E_ENGINES=webkit`, or empty for Chromium alone).
// What follows `--` goes to Playwright (`npm run e2e -- smoke.spec.ts --project=webkit`: one spec
// in one engine, on a fresh stack).
// E2E_KEEP=1 leaves the stack running afterwards, for a look at the hubs by hand; `npm run
// e2e:down` (`node e2e/run.mjs down`) takes it down. E2E_PREBUILT=1 skips the image build: CI has
// built and loaded the two images from its layer cache (.github/workflows/e2e.yml).
import { spawnSync } from "node:child_process";
import { chmodSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { chromium, firefox, webkit } from "@playwright/test";
import { writeHashes } from "./hashes.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.join(here, "..");
const hubPort = process.env.E2E_HUB_PORT ?? "8080";
const setupPort = process.env.E2E_SETUP_PORT ?? "8081";
const shortPort = process.env.E2E_SHORT_PORT ?? "8082";
const envFile = path.join(here, ".env");
const compose = ["compose", "-f", path.join(here, "docker-compose.e2e.yml"), "-p", "bcentral-e2e"];

function docker(args, options = {}) {
  return spawnSync("docker", [...compose, ...args], { cwd: root, stdio: "inherit", ...options });
}

// The stack and its volumes away, and with them the hashes written for it (P5-07): no stale
// e2e/.env between runs.
function down(options = {}) {
  const result = docker(["down", "-v", "--remove-orphans"], { stdio: "ignore", ...options });
  rmSync(envFile, { force: true });
  return result;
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
      const browser = await chromium.launch({
        headless: true,
        ...(channel === "" ? {} : { channel }),
      });
      await browser.close();
      return channel;
    } catch (error) {
      lastError = error;
    }
  }
  throw new Error(
    `no Chromium found; run \`npx playwright install chromium\` (${lastError?.message ?? "unknown"})`,
  );
}

// The hubs' certificate (P4-12, both hubs since P5-07): self-signed for e2e.box.bcentral.localhost and
// hub.bcentral.localhost, two days, written by the hub image's own openssl into e2e/.certs as the
// image's user, so the hub containers (uid 10001) can read it; the box's SSL_CERT_FILE and
// Kestrel's certificate variables point at the two files.
function writeCertificate() {
  const dir = path.join(here, ".certs");
  mkdirSync(dir, { recursive: true });
  chmodSync(dir, 0o777);
  return spawnSync(
    "docker",
    [
      "run",
      "--rm",
      "--entrypoint",
      "openssl",
      "-v",
      `${dir}:/certs`,
      "bcentral-hub:e2e",
      "req",
      "-x509",
      "-newkey",
      "ec",
      "-pkeyopt",
      "ec_paramgen_curve:P-256",
      "-nodes",
      "-days",
      "2",
      "-keyout",
      "/certs/hubs-key.pem",
      "-out",
      "/certs/hubs.pem",
      "-subj",
      "/CN=bcentral.localhost",
      "-addext",
      "subjectAltName=DNS:e2e.box.bcentral.localhost,DNS:hub.bcentral.localhost,DNS:localhost",
    ],
    { cwd: root, stdio: "inherit" },
  );
}

// The interpolation, proven (P4-21): every hash each hub got through its `${E2E_*_HASH}` is the
// one written to e2e/.env, `$` for `$`. A wrongly quoted value would reach a hub mangled, and the
// run would fail at its first login with less to go on than this.
function checkHashes(hashes) {
  const expected = [
    [
      "hub",
      ["BCENTRAL_STAFF_PASSWORD_HASH", "BCENTRAL_ADMIN_PASSWORD_HASH"],
      ["E2E_STAFF_HASH", "E2E_ADMIN_HASH"],
    ],
    [
      "internet",
      ["BCENTRAL_STAFF_PASSWORD_HASH", "BCENTRAL_ADMIN_PASSWORD_HASH"],
      ["E2E_STAFF_HASH", "E2E_ADMIN_HASH"],
    ],
    [
      "short",
      ["BCENTRAL_STAFF_PASSWORD_HASH", "BCENTRAL_ADMIN_PASSWORD_HASH"],
      ["E2E_STAFF_HASH", "E2E_ADMIN_HASH"],
    ],
    [
      "setup",
      [
        "BCENTRAL_STAFF_PASSWORD_HASH",
        "BCENTRAL_ADMIN_PASSWORD_HASH",
        "BCENTRAL_SETUP_PASSWORD_HASH",
      ],
      ["E2E_STAFF_HASH", "E2E_ADMIN_HASH", "E2E_SETUP_HASH"],
    ],
  ];
  for (const [service, variables, names] of expected) {
    const script = variables.map((variable) => `printf '%s\\n' "$${variable}"`).join(" && ");
    const result = spawnSync("docker", [...compose, "exec", "-T", service, "sh", "-c", script], {
      cwd: root,
      encoding: "utf8",
      stdio: ["ignore", "pipe", "inherit"],
    });
    const got = (result.stdout ?? "").split("\n").slice(0, variables.length);
    const want = names.map((name) => hashes[name]);
    if (result.status !== 0 || got.some((value, i) => value !== want[i])) {
      console.error(
        `e2e: the ${service} hub did not get the hashes of e2e/.env (${variables.join(", ")})`,
      );
      return { status: 1 };
    }
  }
  console.log("e2e: the four hubs hold the hashes of e2e/.env");
  return { status: 0 };
}

async function waitForHub(url, name) {
  for (let i = 0; i < 120; i++) {
    try {
      // Node does not trust the harness's certificate; a refusal of the TLS handshake is still
      // an answer from a hub that is up (the box trusts it through SSL_CERT_FILE).
      const response = await fetch(url);
      if (response.ok) {
        console.log(`e2e: ${name} answers at ${url}`);
        return true;
      }
    } catch (error) {
      if (
        url.startsWith("https:") &&
        error instanceof TypeError &&
        /certificate|CERT/i.test(String(error.cause ?? error))
      ) {
        console.log(`e2e: ${name} answers at ${url} (self-signed)`);
        return true;
      }
    }
    await sleep(1000);
  }
  return false;
}

function keepLogs() {
  const dir = path.join(here, "test-results");
  mkdirSync(dir, { recursive: true });
  const logs = spawnSync("docker", [...compose, "logs", "--no-color"], {
    cwd: root,
    encoding: "utf8",
  });
  writeFileSync(path.join(dir, "compose.log"), `${logs.stdout ?? ""}${logs.stderr ?? ""}`);
  console.log(`e2e: container logs in ${path.join(dir, "compose.log")}`);
}

// The engines beside Chromium that run the smoke spec (playwright.config.ts reads the same
// variable): each must launch.
async function checkEngines() {
  const names = (process.env.E2E_ENGINES ?? "webkit,firefox")
    .split(",")
    .map((name) => name.trim())
    .filter((name) => name !== "");
  const known = { webkit, firefox };
  for (const name of names) {
    const type = known[name];
    if (type === undefined) {
      throw new Error(`E2E_ENGINES names ${name}; the smoke spec knows webkit and firefox`);
    }
    try {
      const browser = await type.launch({ headless: true });
      await browser.close();
    } catch (error) {
      throw new Error(
        `${name} does not start; run \`npx playwright install ${names.join(" ")}\` (${error?.message ?? "unknown"})`,
        { cause: error },
      );
    }
  }
  return names;
}

async function main() {
  const channel = await pickChannel();
  console.log(`e2e: browser ${channel === "" ? "Playwright's Chromium" : `channel ${channel}`}`);
  const engines = await checkEngines();
  console.log(
    `e2e: the smoke spec also runs in ${engines.length === 0 ? "no other engine" : engines.join(" and ")}`,
  );

  // A clean start: no volume from an earlier run (the hub would hold its journal and devices).
  down();
  if (process.env.E2E_PREBUILT === "1") {
    console.log("e2e: E2E_PREBUILT=1, the images are taken as they are");
  } else if (step("docker compose build", docker(["build"])) !== 0) {
    return 1;
  }
  if (step("the hubs' certificate", writeCertificate()) !== 0) {
    return 1;
  }
  const written = writeHashes(envFile);
  if (step("password hashes", written) !== 0) {
    return 1;
  }
  try {
    if (step("docker compose up", docker(["up", "-d"])) !== 0) {
      return 1;
    }
    if (step("the hashes in the hubs", checkHashes(written.hashes)) !== 0) {
      keepLogs();
      return 1;
    }
    for (const [url, name] of [
      [`https://localhost:${hubPort}/healthz`, "the box"],
      ["https://localhost:8443/healthz", "the internet hub"],
      [`http://localhost:${setupPort}/healthz`, "the box in setup mode"],
      [`https://localhost:${shortPort}/healthz`, "the hub with short-lived codes"],
    ]) {
      if (!(await waitForHub(url, name))) {
        console.error(`e2e: ${name} did not answer /healthz within 120 s`);
        keepLogs();
        return 1;
      }
    }
    const require = createRequire(import.meta.url);
    const cli = require.resolve("@playwright/test/cli");
    const test = spawnSync(
      process.execPath,
      [cli, "test", "--config", path.join(here, "playwright.config.ts"), ...process.argv.slice(2)],
      {
        cwd: root,
        stdio: "inherit",
        env: {
          ...process.env,
          E2E_BROWSER_CHANNEL: channel,
          E2E_ENGINES: engines.join(","),
          E2E_HUB_PORT: hubPort,
          E2E_SETUP_PORT: setupPort,
          E2E_SHORT_PORT: shortPort,
        },
      },
    );
    const code = step("playwright test", test);
    if (code !== 0) {
      keepLogs();
    }
    return code;
  } finally {
    if (process.env.E2E_KEEP === "1") {
      console.log(
        `e2e: E2E_KEEP=1, the stack stays up (https://e2e.box.bcentral.localhost:${hubPort}); npm run e2e:down takes it down`,
      );
    } else {
      down();
    }
  }
}

if (process.argv[2] === "down") {
  process.exit(down({ stdio: "inherit" }).status ?? 1);
}
process.exit(await main());
