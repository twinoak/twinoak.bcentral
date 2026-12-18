// Two tabs of one browser (P5-29): the board in a second tab kept the "two open" line after the
// other operation was closed elsewhere (P5-27, seen once). The cause, reproduced: the two tabs
// share one database, and the tab whose stream stores the close first makes the other tab's merge
// of the same objects "known" — its sync client bumps no revision, and its screens never read the
// store again. The fix: every tab tells the others what it stored.

import { setTimeout as sleep } from "node:timers/promises";
import { afterEach, describe, expect, it, vi } from "vitest";
import { closeIncident } from "../store/incidents.ts";
import type { JournalStore } from "../store/journalStore.ts";
import { openTestStore, uniqueDatabaseName } from "../test-support/testStore.ts";
import { linkTabs, TAB_COALESCE_MS } from "./otherTabs.ts";

const OTHER_DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W5A";

describe("two tabs of one browser", () => {
  const opened: JournalStore[] = [];
  const unlinks: (() => void)[] = [];

  afterEach(() => {
    for (const unlink of unlinks.splice(0)) {
      unlink();
    }
    for (const store of opened.splice(0)) {
      store.close();
    }
  });

  async function tabsAndElsewhere() {
    const name = uniqueDatabaseName();
    const journalTab = await openTestStore({ name });
    const boardTab = await openTestStore({ name });
    // A second browser, where the operation is closed.
    const elsewhere = await openTestStore({ deviceId: OTHER_DEVICE });
    opened.push(journalTab, boardTab, elsewhere);
    const incident = await elsewhere.createIncident({ name: "Oprettet to gange", createdBy: "Bo" });
    const close = await closeIncident(elsewhere, incident, {
      operator: "Bo",
      text: "Oprettet to gange",
    });
    return { journalTab, boardTab, incident, close };
  }

  it("the cause: what one tab's stream stored first is 'known' to the other tab's", async () => {
    const { journalTab, boardTab, incident, close } = await tabsAndElsewhere();
    expect(await journalTab.mergeIncident(incident)).toBe("accepted");
    expect(await journalTab.mergeEntry(close)).toBe("accepted");
    // The board tab's stream brings the same two events: nothing new to it, so its sync client
    // had nothing to tell its screens.
    expect(await boardTab.mergeIncident(incident)).toBe("known");
    expect(await boardTab.mergeEntry(close)).toBe("known");
    expect(await boardTab.isIncidentOpen(incident.id)).toBe(false);
  });

  it("linked, the other tab hears what one tab stored, once per burst", async () => {
    const { journalTab, boardTab, incident, close } = await tabsAndElsewhere();
    const channel = `test-tabs-${uniqueDatabaseName()}`;
    let journalTold = 0;
    let boardTold = 0;
    unlinks.push(
      linkTabs({
        onChange: (listener) => journalTab.onChange(listener),
        channel: new BroadcastChannel(channel),
        changedElsewhere: () => (journalTold += 1),
      }),
      linkTabs({
        onChange: (listener) => boardTab.onChange(listener),
        channel: new BroadcastChannel(channel),
        changedElsewhere: () => (boardTold += 1),
      }),
    );
    await journalTab.mergeIncident(incident);
    await journalTab.mergeEntry(close);
    await vi.waitFor(() => expect(boardTold).toBe(1), { timeout: 10 * TAB_COALESCE_MS });
    // The tab that stored it is not told its own change.
    expect(journalTold).toBe(0);
    // The board tab's own merge is "known" and posts nothing.
    expect(await boardTab.mergeEntry(close)).toBe("known");
    await sleep(3 * TAB_COALESCE_MS);
    expect(journalTold).toBe(0);
    expect(boardTold).toBe(1);
  });
});
