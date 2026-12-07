// `npm run e2e` (P4-07): build the hub and the fake companion images from this checkout, write
// the internet hub's self-signed certificate (P4-12) and the hashes of the stack's passwords
// (P4-21), bring the stack of docker-compose.e2e.yml up, wait for both hubs, run the Playwright
// walkthrough, take the stack down; the exit code is the test run's. On a failure the containers'
// logs are kept in e2e/test-results/compose.log beside Playwright's own artefacts.
//
// The browser: Playwright's Chromium when it is installed (`npx playwright install chromium`;
// CI does `--with-deps`), else Edge, else Chrome — all Chromium, which is what the app targets.
// E2E_BROWSER_CHANNEL forces one (`msedge`, `chrome`, or an empty string for Playwright's own).
// E2E_KEEP=1 leaves the stack running afterwards, for a look at the hub by hand.
//
// The passwords are imported from support.ts, a TypeScript file: node strips its types (22.18+).
import { spawnSync } from "node:child_process";
import { chmodSync, mkdirSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { chromium } from "@playwright/test";
import { ADMIN_PASSWORD, SETUP_PASSWORD, STAFF_PASSWORD } from "./support.ts";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.join(here, "..");
const hubPort = process.env.E2E_HUB_PORT ?? "8080";
const setupPort = process.env.E2E_SETUP_PORT ?? "8081";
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

// The internet hub's certificate (P4-12): self-signed for `internet` (its name on the compose
// network, and what the browser resolves to 127.0.0.1), two days, written by the hub image's
// own openssl into e2e/.certs as the image's user, so the hub containers (uid 10001) can read
// it; the box's SSL_CERT_FILE and Kestrel's certificate variables point at the two files.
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
      "/certs/internet-key.pem",
      "-out",
      "/certs/internet.pem",
      "-subj",
      "/CN=internet",
      "-addext",
      "subjectAltName=DNS:internet,DNS:localhost",
    ],
    { cwd: root, stdio: "inherit" },
  );
}

// The stack's password hashes (P4-21): the three fixture passwords of support.ts, hashed one by
// one by the hub image's own `hash-password` (the password on its stdin, never an argument), and
// written to e2e/.env — the compose project directory's own .env, which compose reads for
// `${E2E_STAFF_HASH}` and the other two in docker-compose.e2e.yml; `*.env` is ignored by git, so no
// hash literal is in the tree. Each value is single-quoted: a hash is `$`-separated fields, and
// compose's .env parser expands `$name` in an unquoted or double-quoted value but leaves a
// single-quoted one as it is. Returns the hashes by name, for the check after `up`.
const HASH_NAMES = [
  ["E2E_STAFF_HASH", STAFF_PASSWORD],
  ["E2E_ADMIN_HASH", ADMIN_PASSWORD],
  ["E2E_SETUP_HASH", SETUP_PASSWORD],
];

function writeHashes() {
  const hashes = {};
  for (const [name, password] of HASH_NAMES) {
    const result = spawnSync("docker", ["run", "--rm", "-i", "bcentral-hub:e2e", "hash-password"], {
      cwd: root,
      input: `${password}\n`,
      encoding: "utf8",
      stdio: ["pipe", "pipe", "inherit"],
    });
    const hash = (result.stdout ?? "").trim();
    if (
      result.status !== 0 ||
      !/^pbkdf2-sha256\$[0-9]+\$[A-Za-z0-9+/=]+\$[A-Za-z0-9+/=]+$/.test(hash)
    ) {
      console.error(
        `e2e: hash-password did not print a hash for ${name} (exit ${result.status ?? 1})`,
      );
      return { status: 1, hashes };
    }
    hashes[name] = hash;
  }
  const lines = HASH_NAMES.map(([name]) => `${name}='${hashes[name]}'`);
  writeFileSync(
    path.join(here, ".env"),
    `# Written by e2e/run.mjs for each run (P4-21): the hashes of the fixture passwords in\n# e2e/support.ts, read by docker-compose.e2e.yml. Ignored by git (*.env); never real ones.\n${lines.join("\n")}\n`,
  );
  return { status: 0, hashes };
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
  console.log("e2e: the three hubs hold the hashes of e2e/.env");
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

async function main() {
  const channel = await pickChannel();
  console.log(`e2e: browser ${channel === "" ? "Playwright's Chromium" : `channel ${channel}`}`);

  // A clean start: no volume from an earlier run (the hub would hold its journal and devices).
  docker(["down", "-v", "--remove-orphans"], { stdio: "ignore" });
  if (step("docker compose build", docker(["build"])) !== 0) {
    return 1;
  }
  if (step("internet hub certificate", writeCertificate()) !== 0) {
    return 1;
  }
  const written = writeHashes();
  if (step("password hashes", written) !== 0) {
    return 1;
  }
  let code = 1;
  try {
    if (step("docker compose up", docker(["up", "-d"])) !== 0) {
      return 1;
    }
    if (step("the hashes in the hubs", checkHashes(written.hashes)) !== 0) {
      keepLogs();
      return 1;
    }
    if (!(await waitForHub(`http://localhost:${hubPort}/healthz`, "the box"))) {
      console.error("e2e: the box did not answer /healthz within 120 s");
      keepLogs();
      return 1;
    }
    if (!(await waitForHub("https://localhost:8443/healthz", "the internet hub"))) {
      console.error("e2e: the internet hub did not answer /healthz within 120 s");
      keepLogs();
      return 1;
    }
    if (!(await waitForHub(`http://localhost:${setupPort}/healthz`, "the box in setup mode"))) {
      console.error("e2e: the box in setup mode did not answer /healthz within 120 s");
      keepLogs();
      return 1;
    }
    const require = createRequire(import.meta.url);
    const cli = require.resolve("@playwright/test/cli");
    const test = spawnSync(
      process.execPath,
      [cli, "test", "--config", path.join(here, "playwright.config.ts")],
      {
        cwd: root,
        stdio: "inherit",
        env: {
          ...process.env,
          E2E_BROWSER_CHANNEL: channel,
          E2E_HUB_PORT: hubPort,
          E2E_SETUP_PORT: setupPort,
        },
      },
    );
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
