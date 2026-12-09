// What the database says about other tabs (P5-16; P5-03's follow-up), as state the shell
// shows across its width. IndexedDB upgrades a database only when no other connection is open
// on it, so a tab still open on the old version of the app holds the upgrade back:
//
//   blocked     this tab waits for the upgrade; another tab holds it back. Shown until the
//               upgrade has run (the other tab was closed or reloaded).
//   superseded  this tab is the old one: a newer tab asked for the upgrade, this tab closed
//               its connection so it can run, and can only be reloaded — the notice has the
//               button.
//
// store/db.ts calls the hooks; store/index.ts hands them to the app's one store.

import type { DatabaseHooks } from "../store/db.ts";

export type DbNotice = "blocked" | "superseded";

export interface DbNoticeState {
  notice(): DbNotice | null;
  hooks: DatabaseHooks;
}

export function createDbNotice(): DbNoticeState {
  let notice: DbNotice | null = $state(null);
  return {
    notice: () => notice,
    hooks: {
      onBlocked: () => {
        notice = "blocked";
      },
      // The upgrade ran: nothing holds this tab back any more.
      onOpened: () => {
        if (notice === "blocked") {
          notice = null;
        }
      },
      // Final for this page load: the connection is closed.
      onSuperseded: () => {
        notice = "superseded";
      },
    },
  };
}

// The app's.
export const dbNotice = createDbNotice();
