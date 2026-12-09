// The end-to-end harness (P4-07): one spec, the phase-4 walkthrough, run against the stack of
// docker-compose.e2e.yml by `npm run e2e` (e2e/run.mjs brings the stack up, runs this, takes it
// down). One worker, no retries: the walkthrough is one story and a flaky step is a finding,
// not something to retry away. Every wait is an expectation polled on the DOM (no sleeps);
// the default expectation timeout is generous because the hub's failover rule and the radio's
// reconnect backoff are seconds long by contract, and the steps that promise a time set their
// own, shorter one.
//
// The browser is Chromium: Playwright's own download when installed (CI: `npx playwright
// install --with-deps chromium`), else the channel run.mjs found (Edge or Chrome); the hub's
// CSP has no `unsafe-inline`, which stops Playwright's helper scripts and not the app, so the
// contexts bypass it — all but the walkthrough's B (P5-16), whose browser enforces the page's
// policy as a real one does: step 12c is about what that policy refuses. Danish, like the
// staff's browsers. The box and the internet hub are
// `https://e2e.box.bcentral.localhost:8080` and `https://hub.bcentral.localhost:8443` (P5-07) with the
// harness's self-signed certificate: a browser resolves *.localhost to 127.0.0.1, where the
// compose stack publishes the ports, and the contexts accept the certificate.
import { defineConfig } from "@playwright/test";

const channel = process.env["E2E_BROWSER_CHANNEL"];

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
    ...(channel === undefined || channel === "" ? {} : { channel }),
    headless: true,
    ignoreHTTPSErrors: true,
    viewport: { width: 1280, height: 720 },
    locale: "da-DK",
    timezoneId: "Europe/Copenhagen",
    bypassCSP: true,
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
});
