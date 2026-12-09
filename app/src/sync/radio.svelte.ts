// The hub's radio as this app sees it (P4-06; before phase 4 the browser owned the radio,
// app/src/radio/ on the archive branch): the `RadioState` the hub serves at `/radio/state`
// and sends on every change as the `radio` event, and the actions the screens post —
// `/radio/send`, `/radio/send-all`, `/radio/retry`, `/radio/cancel`, `/radio/give-up`. The
// hub is the single writer of radio facts (contract/sync-protocol.md): the app never writes a
// mesh message_out or a status change itself; what the hub answers with is merged into the
// local store at once (it arrives again as an event and is known then).
//
// On a hub without a radio (the internet hub) every route is 503 no_radio_here with the url
// of the hub that has one; with no hub reachable there is no radio to ask. Both are a state
// here, so the MeshCore tab can say why it is disabled.
//
// Since P5-01 a send, a send-all, a retry and a give-up first flush the sync client's pending
// push (`deps.flush`): the app coalesces its push 300 ms after a local write, and an incident or
// a contact created a moment ago must be on the hub before a radio action names it. A cancel is
// not held back by a push: it names a message the hub wrote itself. When the hub still answers
// 404 to a send, it is asked whether it holds the incident (`/sync/incidents`); if it does not,
// the refusal is `incident_not_found` with the incident's name, so the sentence says which of
// the two the box does not know.

import type { JournalStore } from "../store/journalStore.ts";
import type { JournalEntry } from "../store/types.ts";
import { HubRequestError, HubUnreachableError, type HubClient } from "./hubClient.ts";
import type { CompanionContact, QueueState, RadioState } from "./radioTypes.ts";

//   unknown      nothing asked yet
//   ok           the active hub has the radio; `state()` is its last word
//   noRadioHere  the active hub has no radio (`radioHubUrl()` says which has)
//   loggedOut    the active hub wants a login first
//   offline      no hub is reachable
export type RadioAvailability = "unknown" | "ok" | "noRadioHere" | "loggedOut" | "offline";

export interface SendInput {
  incidentId: string;
  counterpartyId: string;
  text: string;
  refersTo?: string;
  pointIds?: string[];
}

export interface SendAllInput {
  incidentId: string;
  counterpartyIds: string[];
  text: string;
  pointIds?: string[];
}

export interface SendAllResult {
  batchId: string;
  messages: JournalEntry[];
}

export interface HubRadioDeps {
  // The active hub's client, or null while none is reachable.
  client: () => HubClient | null;
  // Whether the active hub wants a login first (P5-16: the sync client stopped at the password
  // or the enrol card). The radio is then not known, whatever the last state said.
  loggedOut?: () => boolean;
  store: () => Promise<JournalStore>;
  // The sync client's flush (P5-01): what was written here a moment ago is pushed, and the
  // push waited for, before the hub is asked to act on it. Absent, nothing is waited for.
  flush?: () => Promise<void>;
  operator: () => string;
  now: () => number;
  log?: (line: string) => void;
}

export interface HubRadio {
  availability(): RadioAvailability;
  state(): RadioState | null;
  queue(): QueueState | null;
  radioHubUrl(): string | null;
  // now − lastHeardAt in ms, or null; `nowMs` is the caller's tick.
  elapsedMs(nowMs: number): number | null;
  // Bumped on every state the hub sends; the pages reload their rows on it.
  revision(): number;
  // GET /radio/state; sets the availability.
  refresh(): Promise<void>;
  // A `radio` event from the stream.
  applyState(state: RadioState): void;
  // The active hub changed or went away: nothing is known until the next refresh.
  reset(): void;
  send(input: SendInput): Promise<JournalEntry>;
  sendAll(input: SendAllInput): Promise<SendAllResult>;
  retry(messageId: string): Promise<QueueState>;
  cancel(messageId: string): Promise<QueueState>;
  giveUp(messageId: string, reason: string): Promise<JournalEntry>;
  contacts(): Promise<CompanionContact[]>;
}

// The hub refused or could not be asked; the screens turn the code into a sentence.
export class RadioActionError extends Error {
  readonly code: string;
  readonly details: Record<string, unknown>;
  constructor(code: string, message: string, details: Record<string, unknown> = {}) {
    super(message);
    this.name = "RadioActionError";
    this.code = code;
    this.details = details;
  }
}

function isRadioState(value: unknown): value is RadioState {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as RadioState).state === "string" &&
    typeof (value as RadioState).queue === "object"
  );
}

export function createHubRadio(deps: HubRadioDeps): HubRadio {
  let availability: RadioAvailability = $state("unknown");
  let state: RadioState | null = $state.raw(null);
  let radioHubUrl: string | null = $state(null);
  let revision = $state(0);

  function set(next: RadioState) {
    state = next;
    availability = "ok";
    revision += 1;
  }

  // The one error path of every call: a refusal keeps its code, a hub that is away is
  // `offline`, a lost session `logged_out`.
  function translate(error: unknown): RadioActionError {
    if (error instanceof HubRequestError) {
      if (error.code === "no_radio_here") {
        availability = "noRadioHere";
        const url = error.details["radioHubUrl"];
        radioHubUrl = typeof url === "string" ? url : null;
      } else if (error.status === 401) {
        availability = "loggedOut";
      }
      return new RadioActionError(error.code, error.message, error.details);
    }
    if (error instanceof HubUnreachableError) {
      availability = "offline";
      return new RadioActionError("offline", error.message);
    }
    return new RadioActionError("other", error instanceof Error ? error.message : String(error));
  }

  function require(): HubClient {
    const client = deps.client();
    if (client === null) {
      availability = "offline";
      throw new RadioActionError("offline", "no hub is reachable");
    }
    return client;
  }

  async function refresh(): Promise<void> {
    const client = deps.client();
    if (client === null) {
      availability = "offline";
      return;
    }
    try {
      const answer = await client.get("/radio/state");
      if (isRadioState(answer)) {
        set(answer);
      }
    } catch (error) {
      translate(error);
    }
  }

  async function merge(entry: JournalEntry): Promise<JournalEntry> {
    const store = await deps.store();
    try {
      await store.mergeEntry(entry);
    } catch (error) {
      deps.log?.(`radio: the hub's entry ${entry.id} could not be stored: ${String(error)}`);
    }
    return entry;
  }

  // The pending push first. A flush that fails changes nothing here: the action is asked of
  // the hub all the same and its own answer is what the operator reads.
  async function flushed(): Promise<void> {
    if (deps.flush === undefined) {
      return;
    }
    try {
      await deps.flush();
    } catch (error) {
      deps.log?.(`radio: the pending push failed before the action: ${String(error)}`);
    }
  }

  // Whether the hub lists the incident (GET /sync/incidents, page by page): asked only after a
  // 404 to a send, to say which id the hub does not know.
  async function hubHoldsIncident(client: HubClient, incidentId: string): Promise<boolean> {
    let cursor: string | null = null;
    do {
      const query = new URLSearchParams({ limit: "500" });
      if (cursor !== null) {
        query.set("next", cursor);
      }
      const page = (await client.get(`/sync/incidents?${query.toString()}`)) as {
        incidents?: { id: string }[];
        next: string | null;
      };
      if ((page.incidents ?? []).some((incident) => incident.id === incidentId)) {
        return true;
      }
      cursor = page.next;
    } while (cursor !== null);
    return false;
  }

  // A send's refusal: a 404 names the incident when the incident is what the hub lacks.
  async function translateSend(
    client: HubClient,
    incidentId: string,
    error: unknown,
  ): Promise<RadioActionError> {
    const translated = translate(error);
    if (translated.code !== "not_found") {
      return translated;
    }
    try {
      if (await hubHoldsIncident(client, incidentId)) {
        return translated;
      }
    } catch {
      // The hub could not be asked: the plain refusal stands.
      return translated;
    }
    const store = await deps.store();
    const incident = await store.getIncident(incidentId);
    return new RadioActionError("incident_not_found", translated.message, {
      ...translated.details,
      incidentId,
      incidentName: incident?.name ?? incidentId,
    });
  }

  async function send(input: SendInput): Promise<JournalEntry> {
    const client = require();
    await flushed();
    try {
      const entry = (await client.post("/radio/send", {
        incidentId: input.incidentId,
        counterpartyId: input.counterpartyId,
        text: input.text,
        operator: deps.operator(),
        ...(input.refersTo === undefined ? {} : { refersTo: input.refersTo }),
        ...(input.pointIds === undefined ? {} : { pointIds: input.pointIds }),
      })) as JournalEntry;
      return await merge(entry);
    } catch (error) {
      throw await translateSend(client, input.incidentId, error);
    }
  }

  async function sendAll(input: SendAllInput): Promise<SendAllResult> {
    const client = require();
    await flushed();
    try {
      const answer = (await client.post("/radio/send-all", {
        incidentId: input.incidentId,
        counterpartyIds: input.counterpartyIds,
        text: input.text,
        operator: deps.operator(),
        ...(input.pointIds === undefined ? {} : { pointIds: input.pointIds }),
      })) as SendAllResult;
      for (const message of answer.messages) {
        await merge(message);
      }
      return answer;
    } catch (error) {
      throw await translateSend(client, input.incidentId, error);
    }
  }

  async function queueAction(path: string, messageId: string): Promise<QueueState> {
    const client = require();
    try {
      const queue = (await client.post(path, {
        messageId,
        operator: deps.operator(),
      })) as QueueState;
      if (state !== null) {
        set({ ...state, queue });
      }
      return queue;
    } catch (error) {
      throw translate(error);
    }
  }

  async function giveUp(messageId: string, reason: string): Promise<JournalEntry> {
    const client = require();
    await flushed();
    try {
      const entry = (await client.post("/radio/give-up", {
        messageId,
        text: reason,
        operator: deps.operator(),
      })) as JournalEntry;
      return await merge(entry);
    } catch (error) {
      throw translate(error);
    }
  }

  async function contacts(): Promise<CompanionContact[]> {
    const client = require();
    try {
      return (await client.get("/radio/contacts")) as CompanionContact[];
    } catch (error) {
      throw translate(error);
    }
  }

  return {
    // With no hub to ask there is no radio, whatever the last answer was; and without a session
    // on the hub nothing is known of its radio (P5-16): the last state seen is not shown.
    availability: () =>
      deps.client() === null ? "offline" : deps.loggedOut?.() === true ? "loggedOut" : availability,
    state: () => (deps.loggedOut?.() === true ? null : state),
    queue: () => (deps.loggedOut?.() === true ? null : (state?.queue ?? null)),
    radioHubUrl: () => radioHubUrl,
    elapsedMs: (nowMs) =>
      state === null || state.lastHeardAt === null
        ? null
        : Math.max(0, nowMs - Date.parse(state.lastHeardAt)),
    revision: () => revision,
    refresh,
    applyState: set,
    reset: () => {
      state = null;
      availability = "unknown";
      radioHubUrl = null;
      revision += 1;
    },
    send,
    sendAll,
    retry: async (messageId) => {
      await flushed();
      return await queueAction("/radio/retry", messageId);
    },
    cancel: (messageId) => queueAction("/radio/cancel", messageId),
    giveUp,
    contacts,
  };
}
