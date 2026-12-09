// The end-to-end harness (P4-07): the specs of this folder, run against the stack of
// docker-compose.e2e.yml by `npm run e2e` (e2e/run.mjs brings the stack up, runs this, takes it
// down). One worker, no retries: the walkthrough is one story and a flaky step is a finding,
// not something to retry away. Every wait is an expectation polled on the DOM (no sleeps);
// the default expectation timeout is generous because the hub's failover rule and the radio's
// reconnect backoff are seconds long by contract, and the steps that promise a time set their
// own, shorter one.
//
// Every context runs under the Content-Security-Policy the hub serves (P5-23): no context, no
// project and no script sets it aside, a check beside the lint refuses the option's name
// (app/scripts/check-policy-enforced.mjs), and whatever a browser refuses a page is recorded and
// fails the step that did not say it expected it (e2e/support.ts, `watchPolicy`). Playwright's
// own init scripts, bindings and evaluations are not the page's and are not stopped by it.
//
// Three projects. `chromium` runs every spec: Playwright's own download when installed (CI:
// .github/actions/chromium), else the channel run.mjs found (Edge or Chrome). `webkit` — the
// engine of the iPads' Safari (docs/open-questions.md 4.36) — and `firefox` run the one smoke
// spec, smoke.spec.ts, after it; run.mjs checks that both start before it brings the stack up
// (E2E_ENGINES narrows the list by hand, for work on one engine). Danish, like the staff's
// browsers. The box and the
// internet hub are `https://e2e.box.bcentral.localhost:8080` and
// `https://hub.bcentral.localhost:8443` (P5-07) with the harness's self-signed certificate: a
// browser resolves *.localhost to 127.0.0.1, where the compose stack publishes the ports, and
// the contexts accept the certificate.
import { defineConfig } from "@playwright/test";

const channel = process.env["E2E_BROWSER_CHANNEL"];
// The engines beside Chromium that run the smoke spec; unset means both.
const engines = (process.env["E2E_ENGINES"] ?? "webkit,firefox")
  .split(",")
  .map((name) => name.trim())
  .filter((name) => name !== "");
const SMOKE = /smoke\.spec\.ts$/;

export default defineConfig({
  testDir: ".",
  testMatch: /.*\.spec\.ts/,
  outputDir: "./test-results",
  workers: 1,
  retries: 0,
  fullyParallel: false,
  forbidOnly: process.env["CI"] !== undefined,
  // A single test (the hub stopped and started) spans two failover windows.
  timeout: 180_000,
  expect: { timeout: 20_000 },
  reporter: [["list"], ["html", { open: "never", outputFolder: "./playwright-report" }]],
  use: {
    baseURL: `https://e2e.box.bcentral.localhost:${process.env["E2E_HUB_PORT"] ?? "8080"}`,
    headless: true,
    ignoreHTTPSErrors: true,
    viewport: { width: 1280, height: 720 },
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  projects: [
    {
      name: "chromium",
      use: {
        browserName: "chromium",
        ...(channel === undefined || channel === "" ? {} : { channel }),
      },
    },
    ...(engines.includes("webkit")
      ? [{ name: "webkit", testMatch: SMOKE, use: { browserName: "webkit" as const } }]
      : []),
    ...(engines.includes("firefox")
      ? [{ name: "firefox", testMatch: SMOKE, use: { browserName: "firefox" as const } }]
      : []),
  ],
});
