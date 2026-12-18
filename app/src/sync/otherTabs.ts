// The tabs of one browser share one database (P5-29). Each tab runs its own sync client with its
// own event stream, and the screens of a tab read the store again when that tab's sync client
// says something new was stored (revision()). An object another tab stored first — its own write,
// or one its stream or its round brought in — is "known" to this tab's merge when the same event
// arrives here, so nothing here said so: a board in a second tab kept the "two open" line for
// more than 20 s after the other operation was closed elsewhere (P5-27). Now every tab tells the
// others over a BroadcastChannel what it stored, and their screens read the store again; a burst
// (a round's pull) is one read.

import type { StoreChange } from "../store/journalStore.ts";

export const TAB_CHANNEL = "bcentral.store";
// A round that pulls five hundred entries is five hundred messages; the screens read once.
export const TAB_COALESCE_MS = 100;

// What is needed of a BroadcastChannel; the browser's and node's both fit.
export interface TabChannel {
  postMessage(message: unknown): void;
  onmessage: ((event: MessageEvent) => void) | null;
  close(): void;
}

export interface TabLinkDeps {
  onChange: (listener: (change: StoreChange) => void) => () => void;
  channel: TabChannel;
  // Called once per burst of changes another tab stored.
  changedElsewhere: () => void;
}

// Links this tab's store to the other tabs'. Returns the unlink.
export function linkTabs(deps: TabLinkDeps): () => void {
  let timer: ReturnType<typeof setTimeout> | null = null;
  const unsubscribe = deps.onChange((change) => {
    deps.channel.postMessage({ kind: change.kind });
  });
  deps.channel.onmessage = () => {
    if (timer !== null) {
      return;
    }
    timer = setTimeout(() => {
      timer = null;
      deps.changedElsewhere();
    }, TAB_COALESCE_MS);
  };
  return () => {
    unsubscribe();
    deps.channel.onmessage = null;
    deps.channel.close();
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  };
}
