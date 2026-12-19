// A browser on a box for the portal tests (P4-10): the box hub in memory (setup or operational
// mode), the auth, the box portal and — in setup mode — the wizard over them, with short polls
// so a test runs in milliseconds. The internet hub is there for pairing.

import { setImmediate as nextTurn, setTimeout as realSleep } from "node:timers/promises";
import { createAuth, type Auth } from "../sync/auth.svelte.ts";
import { createBoxPortal, type BoxPortal } from "../sync/box.svelte.ts";
import { createHubClient, type HubClient } from "../sync/hubClient.ts";
import { createWizard, type Wizard } from "../lib/wizard.svelte.ts";
import type { Random } from "../lib/generate.ts";
import type { JournalStore } from "../store/journalStore.ts";
import { FakeBrowser, FakeHub } from "./fakeHub.ts";
import { openTestStore, steppingClock } from "./testStore.ts";
import { BOX, BOX_ID, NET, NET_ID } from "./syncRig.ts";

export const POLL_MS = 20;

// A random source that walks the word list in order: deterministic secrets.
export function steppingRandom(): Random {
  let n = 0;
  return (max) => {
    n += 1;
    return n % max;
  };
}

export interface BoxRig {
  box: FakeHub;
  net: FakeHub;
  browser: FakeBrowser;
  store: JournalStore;
  auth: Auth;
  portal: BoxPortal;
  wizard: Wizard;
  client: (origin: string) => HubClient;
  deviceId: () => string;
  now: () => number;
  // Lets the pending microtasks, the store and a poll or two run.
  settle: (turns?: number) => Promise<void>;
  // Waits until the condition holds, polling; throws after `ms`.
  until: (condition: () => boolean, ms?: number) => Promise<void>;
  // Moves the clock the hubs and the wizard read (P5-28: a wait of 30 s in a test of a second).
  advance: (ms: number) => void;
  // The page is loaded again (P5-35): the wizard is stopped, and a new auth, portal and wizard
  // are made in the same browser (its cookies kept) and put in their places on this rig.
  reload: () => Wizard;
}

export async function boxRig(options: { mode?: "setup" | "operational" } = {}): Promise<BoxRig> {
  let clock = Date.parse("2026-12-05T10:00:00Z");
  const now = () => clock;
  const box = new FakeHub({
    origin: BOX,
    role: "box",
    name: "gvf",
    hubId: BOX_ID,
    mode: options.mode ?? "setup",
  });
  const net = new FakeHub({
    origin: NET,
    role: "internet",
    name: "hub",
    hubId: NET_ID,
    hasRadio: false,
  });
  box.now = now;
  net.now = now;
  box.pairTarget = net;
  const browser = new FakeBrowser([box, net]);
  let deviceId = "";
  const store = await openTestStore({
    deviceId: () => deviceId,
    clock: steppingClock(now()),
    sign: true,
  });
  const fetch = browser.fetch();
  const clients = new Map<string, HubClient>();
  const client = (origin: string): HubClient => {
    let held = clients.get(origin);
    if (held === undefined) {
      held = createHubClient(origin, { fetch, timeoutMs: 1_000 });
      clients.set(origin, held);
    }
    return held;
  };
  const page = () => {
    const auth = createAuth({
      origin: BOX,
      client,
      store: async () => store,
      deviceId: () => deviceId,
      setEnrolled: (id) => {
        deviceId = id;
      },
      now,
      readHubs: () => null,
      writeHubs: () => {},
      subtle: crypto.subtle,
    });
    const portal = createBoxPortal({ client: () => client(BOX), now, fetch });
    const wizard = createWizard({
      auth,
      box: portal,
      now,
      timezone: "Europe/Copenhagen",
      // An English browser: not the box's default, so a test sees the wizard's choice (P5-21).
      displayLanguage: "en",
      random: steppingRandom(),
      pollMs: POLL_MS,
      uplinkWaitMs: 400,
    });
    return { auth, portal, wizard };
  };
  const { auth, portal, wizard } = page();
  const settle = async (turns = 40) => {
    for (let i = 0; i < turns; i++) {
      await nextTurn();
      if (i % 8 === 7) {
        await realSleep(2);
      }
    }
  };
  const until = async (condition: () => boolean, ms = 3_000) => {
    const deadline = Date.now() + ms;
    while (!condition()) {
      if (Date.now() > deadline) {
        throw new Error("the condition did not hold in time");
      }
      await realSleep(POLL_MS);
      clock += POLL_MS;
    }
  };
  const rig: BoxRig = {
    box,
    net,
    browser,
    store,
    auth,
    portal,
    wizard,
    client,
    deviceId: () => deviceId,
    now,
    settle,
    until,
    advance: (ms) => {
      clock += ms;
    },
    reload: () => {
      rig.wizard.stop();
      const next = page();
      rig.auth = next.auth;
      rig.portal = next.portal;
      rig.wizard = next.wizard;
      return next.wizard;
    },
  };
  return rig;
}
