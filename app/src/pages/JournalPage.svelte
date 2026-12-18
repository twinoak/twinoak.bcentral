<script lang="ts">
  // The journal screen (P0-07; on the design language in P2-03): the screen the staff live
  // on. The main column starts with one card with two tabs, one job each (P3-01) — New
  // record (ManualEntryForm: a note, an incoming or an outgoing message by hand, never the
  // radio) first, MeshCore (ComposeForm: a message over the radio, nothing else) second —
  // above the newest-first row list (Timeline), where new rows appear; the list takes the
  // rest of the viewport and scrolls inside. Reply on a row opens the tab the incoming
  // message's transport decides (lib/composePrefill.ts). The side
  // column holds three cards — points (P3-05: the staff's to-do list, opened from any row),
  // undelivered messages (P4-00: the radio messages not yet at the recipient's radio, oldest
  // first) and "last heard from" — each with its count in the title; under 60 rem it stacks
  // under the main column. On
  // first run (no operator name) a
  // setup card sits at the top of the main column and goes when the name is saved. The
  // incident itself — picking, creating, closing, export, print — is the switcher in the
  // top bar (P2-02). Everything shown is derived from the incident's entries on every reload
  // (store/journalView.ts); a reload runs on an incident change, when the switcher closes or
  // reopens the incident, on every entry the sync brings in or the hub's radio state changes
  // (P4-06), and after every write from this screen. Logged out, the cached journal is shown
  // read-only with a line saying so; with no hub reachable the MeshCore tab is disabled and
  // records keep working on the cache. Selecting a point in the Points card filters the rows
  // and the undelivered card to what is tagged with it plus its origin and history (P4-14,
  // store/journalView.ts entriesForPoint; the chip in the bar and "All" clear it; Esc too, as
  // the last resort), the points carry their assignments (Assign, ✕) and the compose forms a
  // Point select; a closed operation is shown for reading only.
  import { t, tText, language } from "../i18n/index.svelte.ts";
  import { replyPrefill } from "../lib/composePrefill.ts";
  import { currentIncidentId, incidentRevision } from "../lib/currentIncident.svelte.ts";
  import { clearPointFilter, pointFilter, setPointFilter } from "../lib/pointFilter.svelte.ts";
  import { openPopover } from "../lib/popover.svelte.ts";
  import { hasOperatorName, isEnrolled } from "../lib/settings.svelte.ts";
  import { inflightText, sendStateOf, type SendState } from "../lib/sendState.ts";
  import { onShortcut } from "../lib/shortcutDispatch.ts";
  import { auth, hubRadio, radioErrorText, sync } from "../sync/index.ts";
  import {
    addCorrection,
    assignContact,
    closePoint,
    entriesForIncident,
    lastHeardByCounterparty,
    listIncidents,
    listOpenOperations,
    listRegister,
    openPoint,
    releaseContact,
    reopenPoint,
  } from "../store/index.ts";
  import { assignmentsByPoint } from "../store/assignments.ts";
  import { incidentStateOf, isDrill, type OpenOperation } from "../store/incidents.ts";
  import {
    buildTimeline,
    entriesById,
    entriesForPoint,
    pointsFor,
    sortedByLastHeard,
    undeliveredItems,
    type PointView,
  } from "../store/journalView.ts";
  import { sortedByLabel } from "../store/register.ts";
  import { statusOf } from "../store/status.ts";
  import type { Incident, JournalEntry, RegisterEntry, Status } from "../store/types.ts";
  import ComposeForm from "../components/ComposeForm.svelte";
  import Icon from "../components/Icon.svelte";
  import LastHeardPanel from "../components/LastHeardPanel.svelte";
  import ManualEntryForm from "../components/ManualEntryForm.svelte";
  import UndeliveredPanel from "../components/UndeliveredPanel.svelte";
  import PointsPanel from "../components/PointsPanel.svelte";
  import SetupCard from "../components/SetupCard.svelte";
  import SeveralOpenNotice from "../components/SeveralOpenNotice.svelte";
  import Timeline from "../components/Timeline.svelte";

  let incidents: Incident[] = $state([]);
  // Every open operation in the rule's order (P5-27): more than one gets a warning line.
  let openOperations = $state.raw<OpenOperation[]>([]);
  let register: RegisterEntry[] = $state([]);
  let entries: JournalEntry[] = $state([]);
  // The incident whose entries `entries` holds, or null before the first read (P5-01): until
  // the current incident's own entries are in, open or closed is not known and neither the
  // compose card nor the closed notice is shown — a loading line is.
  let entriesFor: string | null = $state(null);
  let heard: Map<string, string> = $state(new Map());
  let loadError: string | null = $state(null);
  let actionError: string | null = $state(null);
  // Bumped after every write from this screen, so the effect below reloads.
  let ownRevision = $state(0);
  let timeline: Timeline | undefined = $state(undefined);
  let compose: ComposeForm | undefined = $state(undefined);
  let record: ManualEntryForm | undefined = $state(undefined);
  // Which form the compose card shows; New record on load. Both stay mounted, so a
  // half-typed message survives a look at the other tab; A and N (and a reply) switch to
  // their form first.
  let tab: "record" | "meshcore" = $state("record");

  const incidentId = $derived(currentIncidentId());
  const current = $derived(incidents.find((incident) => incident.id === incidentId) ?? null);
  // A drill incident (P1-05): the compose forms show the ØVELSE prefix.
  const drill = $derived(isDrill(current));
  // A closed operation is shown for reading (P4-14: one is open at a time, and a closed one
  // is reopened from the switcher — when none other is open). The state is derived from the
  // entries, so it is unknown (`loading`) until this incident's entries have been read.
  const loading = $derived(current !== null && entriesFor !== current.id);
  const incidentOpen = $derived(
    current !== null && !loading && incidentStateOf(entries, current.id) === "open",
  );
  const sortedRegister = $derived(sortedByLabel(register, language()));
  const registerById = $derived(new Map(register.map((entry) => [entry.id, entry])));
  const labels = $derived(new Map(register.map((entry) => [entry.id, entry.label])));
  // The point view is a filter (P4-14, lib/pointFilter.svelte.ts): the rows and the
  // undelivered card read the entries tagged with the point plus its origin and history; the
  // points, the assignments and "last heard from" read everything.
  const filter = $derived(pointFilter());
  const shown = $derived(filter === null ? entries : entriesForPoint(entries, filter.id));
  const rows = $derived(buildTimeline(shown));
  const byId = $derived(entriesById(entries));
  const undelivered = $derived(undeliveredItems(shown));
  // Every point of the incident, and the point of each origin entry (P3-05).
  const points = $derived(pointsFor(entries));
  const pointsByOrigin = $derived(
    new Map<string, PointView>(points.map((view) => [view.point.refersTo ?? "", view])),
  );
  // Who is on each point (P4-14, store/assignments.ts), as register entries.
  const assignments = $derived(
    new Map(
      [...assignmentsByPoint(entries)].map(([pointId, contactIds]) => [
        pointId,
        contactIds
          .map((contactId) => registerById.get(contactId))
          .filter((entry): entry is RegisterEntry => entry !== undefined),
      ]),
    ),
  );
  const heardRows = $derived(sortedByLastHeard(register, heard));
  // The hub's send queue (P4-06): what is on its way, read off /radio/state and the radio
  // events; null while no hub with a radio answers.
  const queue = $derived(hubRadio.queue());
  const radioAvailable = $derived(hubRadio.availability() === "ok");
  // The "Undelivered messages" card's help line (P3-08): how many of its items wait in the
  // hub's queue while it is paused for lack of a radio.
  const pausedCount = $derived(
    queue !== null && queue.phase === "paused"
      ? [...undelivered.values()].flat().filter((item) => queue.waiting.includes(item.message.id))
          .length
      : 0,
  );
  // Logged out (P4-06): the journal as it last synced, read-only, with a line saying so. An
  // enrolled browser with no hub in reach is not logged out: it works on its cache.
  const authPhase = $derived(auth.phase());
  const readOnly = $derived(
    authPhase === "enrol" ||
      authPhase === "password" ||
      (authPhase === "starting" && !isEnrolled()),
  );

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  async function reload(id: string | null) {
    try {
      incidents = await listIncidents();
      openOperations = await listOpenOperations();
      register = await listRegister();
      heard = await lastHeardByCounterparty();
      if (id === null) {
        entries = [];
        entriesFor = null;
      } else {
        const loaded = await entriesForIncident(id);
        if (currentIncidentId() === id) {
          entries = loaded;
          entriesFor = id;
        }
      }
      loadError = null;
    } catch (failure) {
      loadError = t("journal.loadFailed", { error: describe(failure) });
    }
  }

  $effect(() => {
    sync.revision();
    hubRadio.revision();
    incidentRevision();
    void ownRevision;
    void reload(incidentId);
  });

  // Esc, when no form and no row took it: back to All (the last resort of the key, after the
  // overlay's own).
  $effect(() =>
    onShortcut(
      "cancel",
      () => {
        if (pointFilter() === null) {
          return false;
        }
        clearPointFilter();
        return true;
      },
      { fallback: true },
    ),
  );

  async function changed() {
    ownRevision += 1;
    await reload(currentIncidentId());
  }

  // Show only this point (the Points card), or All.
  function filterTo(view: PointView | null) {
    setPointFilter(view === null ? null : { id: view.point.id, title: view.title });
  }

  // --- outgoing messages (P0-05's path; the hub's since P4-06) ------------------------------

  // Retry / Send on a row: the hub queues the message again (POST /radio/retry); a refusal is
  // shown under the compose card.
  async function transmit(message: JournalEntry) {
    actionError = null;
    try {
      await hubRadio.retry(message.id);
    } catch (failure) {
      actionError = t("send.failed", { error: radioErrorText(failure) });
    }
    await changed();
  }

  // MeshCore's Send: the hub wrote and queued the message; the list reloads.
  async function onsent(message: JournalEntry) {
    actionError = null;
    void message;
    await changed();
  }

  // The status column's words while the hub holds the message: the outbox's phase, or
  // "waiting for its turn" (also while the queue is paused).
  function inflight(messageId: string): string | null {
    const text = inflightText(messageId, queue);
    return text === null ? null : tText(text);
  }

  // Transmitting, waiting or held by nobody (lib/sendState.ts): what decides Give up and
  // Retry.
  function sendState(messageId: string): SendState {
    return sendStateOf(messageId, queue);
  }

  // The status rule for Retry / Send: given up or never sent, and a hub with a radio to ask;
  // the row rule adds "nobody holds it".
  function canRetry(message: JournalEntry): boolean {
    if (message.transport !== "mesh" || !radioAvailable) {
      return false;
    }
    const status = statusOf(entries, message);
    return status === "given_up" || status === "pending";
  }

  // --- row actions -------------------------------------------------------------------------

  // Give up by hand (P3-08; the hub's since P4-06): POST /radio/give-up with the reason — the
  // hub takes the message out of its queue and writes the status change; refused while the
  // radio is transmitting it (the row hides Give up then). The one manual status is given up.
  async function manual(message: JournalEntry, status: Status, reason: string) {
    if (status !== "given_up") {
      throw new Error(`${status} is not a status the operator sets by hand`);
    }
    try {
      await hubRadio.giveUp(message.id, reason);
    } catch (failure) {
      throw new Error(radioErrorText(failure), { cause: failure });
    }
    await changed();
  }

  async function correct(entry: JournalEntry, text: string) {
    await addCorrection(entry, text);
    await changed();
  }

  function showEntry(id: string) {
    void timeline?.scrollToEntry(id);
  }

  // The three point writes (P3-05), from the row or from the Points card.
  async function openPointFrom(origin: JournalEntry, title: string) {
    await openPoint(origin, title);
    await changed();
  }

  async function closePointWith(point: JournalEntry, reason: string) {
    await closePoint(point, reason);
    await changed();
  }

  async function reopenPointAgain(point: JournalEntry) {
    await reopenPoint(point);
    await changed();
  }

  // The two assignment writes (P4-14), from the Points card, the origin row or the handover.
  async function assign(point: JournalEntry, registerEntryId: string) {
    await assignContact(point, registerEntryId);
    await changed();
  }

  async function release(point: JournalEntry, registerEntryId: string) {
    await releaseContact(point, registerEntryId);
    await changed();
  }

  // Reply from the row (P1-02, rerouted in P3-01): an incoming mesh message is answered on
  // MeshCore, one by phone, courier or verbal on New record as an outgoing message on the
  // same transport; both link the answer to it.
  function reply(entry: JournalEntry) {
    actionError = null;
    const intent = replyPrefill(entry);
    tab = intent.tab;
    if (intent.tab === "meshcore") {
      void compose?.prefill(intent);
    } else {
      void record?.prefill(intent);
    }
  }
</script>

<!-- The page heading is for assistive technology; the bar names the incident (P2-02). -->
<h1 class="visually-hidden">{t("journal.title")}</h1>

{#snippet setup()}
  {#if !hasOperatorName()}
    <SetupCard />
  {/if}
{/snippet}

{#if loadError}
  <p class="msg msg-danger" role="alert"><Icon name="warning" />{loadError}</p>
{/if}

<!-- More than one open operation (P5-27): one line, whichever of them this browser is in. -->
<SeveralOpenNotice open={openOperations} />

{#if current === null}
  <!-- No incident: the setup card on first run, then one sentence and the switcher. -->
  {@render setup()}
  <div class="empty">
    <p>{t("journal.incident.none")}</p>
    <button type="button" class="btn btn-primary" onclick={() => openPopover("incident")}>
      {t("journal.incident.choose")}
    </button>
  </div>
{:else}
  <div class="layout">
    <div class="main">
      {@render setup()}

      {#if readOnly}
        <!-- Logged out (P4-06): the journal as it last synced, nothing to be done in it. -->
        <p class="msg msg-warn" role="status" data-read-only>
          <Icon name="warning" />{t("journal.readOnly")}
        </p>
      {:else if loading}
        <!-- The entries are not in yet (P5-01): neither the compose card nor "closed" is true
             until they are. -->
        <p class="msg" role="status" data-journal-loading>{t("journal.loading")}</p>
      {:else if !incidentOpen}
        <!-- A closed operation (P4-14): shown for reading; the switcher reopens it. -->
        <p class="msg msg-warn" role="status" data-incident-closed>
          <Icon name="warning" />{t("journal.incident.closedNotice")}
        </p>
      {:else}
        <!-- One card, two tabs with one job each: what is written by hand, and what goes over
             the radio; above the list where their rows appear. -->
        <section class="card compose-card">
          <div class="tabs" role="tablist">
            <button
              type="button"
              class="tab"
              role="tab"
              id="tab-record"
              aria-selected={tab === "record"}
              aria-controls="panel-record"
              onclick={() => (tab = "record")}
            >
              {t("journal.add.title")}
            </button>
            <button
              type="button"
              class="tab"
              role="tab"
              id="tab-meshcore"
              aria-selected={tab === "meshcore"}
              aria-controls="panel-meshcore"
              onclick={() => (tab = "meshcore")}
            >
              {t("journal.compose.title")}
            </button>
          </div>
          <div
            id="panel-record"
            role="tabpanel"
            aria-labelledby="tab-record"
            hidden={tab !== "record"}
          >
            {#key current.id}
              <ManualEntryForm
                bind:this={record}
                incidentId={current.id}
                register={sortedRegister}
                {points}
                onadded={changed}
                onreveal={() => (tab = "record")}
              />
            {/key}
          </div>
          <div
            id="panel-meshcore"
            role="tabpanel"
            aria-labelledby="tab-meshcore"
            hidden={tab !== "meshcore"}
          >
            {#key current.id}
              <ComposeForm
                bind:this={compose}
                incidentId={current.id}
                {drill}
                register={sortedRegister}
                {points}
                {onsent}
                onreveal={() => (tab = "meshcore")}
              />
            {/key}
          </div>
        </section>
      {/if}

      {#if actionError}
        <p class="msg msg-danger" role="alert"><Icon name="warning" />{actionError}</p>
      {/if}

      <section class="list" aria-labelledby="timeline-heading" data-filtered={filter?.id}>
        <h2 id="timeline-heading" class="visually-hidden">{t("journal.timeline.title")}</h2>
        {#if filter !== null && rows.length === 0}
          <p class="msg" data-filter-empty>{t("journal.filter.empty")}</p>
        {/if}
        <Timeline
          bind:this={timeline}
          {rows}
          {labels}
          {byId}
          points={pointsByOrigin}
          register={sortedRegister}
          {assignments}
          onassign={assign}
          onrelease={release}
          {inflight}
          {sendState}
          {canRetry}
          onretry={transmit}
          onmanual={manual}
          oncorrect={correct}
          onreply={reply}
          onopenpoint={openPointFrom}
          onclosepoint={closePointWith}
          onreopenpoint={reopenPointAgain}
          readOnly={readOnly || !incidentOpen}
        />
      </section>
    </div>

    <aside class="side">
      <PointsPanel
        {points}
        {labels}
        register={sortedRegister}
        {assignments}
        filter={filter?.id ?? null}
        onfilter={filterTo}
        onselect={showEntry}
        onclose={closePointWith}
        onassign={assign}
        onrelease={release}
        readOnly={readOnly || !incidentOpen}
      />
      <UndeliveredPanel groups={undelivered} {labels} {pausedCount} onselect={showEntry} />
      <LastHeardPanel rows={heardRows} />
    </aside>
  </div>
{/if}

<style>
  /* Layout only (docs/design.md §Space: two columns minmax(0, 1fr) 320px, collapsing under
     60 rem). The layout is as tall as the viewport leaves under the bar and the gutters, so
     the list, not the page, scrolls; under 60 rem the page scrolls and the list is capped. */
  .layout {
    display: grid;
    grid-template-columns: minmax(0, 1fr) 320px;
    gap: var(--s-5);
    align-items: stretch;
    height: calc(100vh - 3.5rem - 2 * var(--s-5));
    min-height: 24rem;
  }

  .main {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
    min-width: 0;
    min-height: 0;
  }

  /* The compose card is padded s-4 top and bottom (the card's s-5 at the sides) and its
     tabs sit s-2 above the form: the rows under it are what the screen is for, and ten
     one-line rows have to fit under the card at 1280 × 720 (P1-09's rule). */
  .compose-card {
    flex: none;
    padding-top: var(--s-4);
    padding-bottom: var(--s-4);
  }

  .compose-card .tabs {
    margin-bottom: var(--s-2);
  }

  .list {
    display: flex;
    flex-direction: column;
    flex: 1 1 auto;
    min-height: 0;
  }

  .side {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    min-height: 0;
    overflow-y: auto;
  }

  .msg {
    margin: 0 0 var(--s-4);
  }

  .main > .msg {
    margin: 0;
  }

  @media (max-width: 60rem) {
    .layout {
      grid-template-columns: minmax(0, 1fr);
      height: auto;
    }

    .list {
      max-height: 60vh;
    }

    .side {
      overflow: visible;
    }
  }
</style>
