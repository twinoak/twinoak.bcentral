<script lang="ts">
  // The shift handover (P1-08; on the design language in P2-04): the screen a new operator
  // opens first. A slim card on top — the incident and how long it has been open, the
  // operator name field where changing the name is the handover (one note "handover: ‹old›
  // → ‹new›", then the new name on everything), the clock-confirm box from the settings, the
  // radio's state, Print — then five cards, each a row list with its count in the title,
  // oldest first, derived from the entries on every reload (store/handoverView.ts): the open
  // points (P3-05, first of the five and across the width: the to-do list, each with its
  // title, age, origin, who is on it with ✕ and Assign (P4-14), "Send status request" to its
  // radios as one batch tagged with it, and Close with a reason), then in a 2 × 2 grid undelivered and
  // given-up messages — radio messages only (P3-07): a message by phone, courier or verbal
  // has no status chain, and its follow-up is a point — the undelivered ones still waiting
  // on the radio (pending or sent; a delivered message is done, text-protocol.md v2) as
  // plain rows with their history, the given-up ones with the two decisions (retry, or send
  // by courier, which takes the message out of the send queue first and is hidden while the
  // radio is transmitting it, P3-08; leaving it is the third), unanswered incoming messages
  // with Reply, and quiet radios with "Send status request" ("Meld status"). An outgoing row
  // carries the journal's status column (P3-03, StatusSlots.svelte) under the same header
  // labels, and its age after the time. The entry rows are the journal's rows
  // (components/Row.svelte, P3-04): one line at rest, nothing on hover; a click opens the
  // row with its history (RowHistory.svelte) and its actions under the line, one row open at
  // a time across the page, Esc closes. Reply and "send by courier" open a compose card
  // between the head and the lists holding the journal's tab the action belongs to (P3-01,
  // lib/composePrefill.ts): MeshCore (ComposeForm) for a reply to an incoming mesh message,
  // New record (ManualEntryForm) for a reply to one by phone, courier or verbal and for the
  // courier copy of a given-up message, prefilled; it closes on send or record, or with its
  // ✕. The page reloads on every entry the inbox, the outbox or the queue writes, and after
  // every write from here. The journal's point filter (P4-14) narrows the three message lists
  // while it is active; the points list is whole. The handover done, a courier copy and a status request are
  // toasts; errors stay inline. The journal's point filter (P4-14) narrows the three message
  // lists while it is active; the points list is whole. Print handover prints this page: the lists as they are under
  // a header with the handover time and both names (the bar and the controls are no-print).
  // Every text shown is the entry's current one — its latest correction's when it was
  // corrected (store/journalView.ts currentText, P3-02).
  import { tick } from "svelte";
  import { t, tText, language } from "../i18n/index.svelte.ts";
  import { clockTrust, now, setClockConfirmed } from "../lib/clock.svelte.ts";
  import { courierPrefill, replyPrefill, type ComposePrefill } from "../lib/composePrefill.ts";
  import { currentIncidentId, incidentRevision } from "../lib/currentIncident.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { chipClass, DIRECTION_GLYPH } from "../lib/journalRows.ts";
  import { formatDateTime, formatShortTime, incidentName } from "../lib/journalText.ts";
  import { pointFilter } from "../lib/pointFilter.svelte.ts";
  import { openPopover } from "../lib/popover.svelte.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { hasOperatorName, settings } from "../lib/settings.svelte.ts";
  import { onShortcut } from "../lib/shortcutDispatch.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import { inflightText, sendStateOf, type SendState } from "../lib/sendState.ts";
  import { assignmentsByPoint } from "../store/assignments.ts";
  import { STATUS_REQUEST_BODY } from "../store/handover.ts";
  import { buildHandover, quietRadios } from "../store/handoverView.ts";
  import { incidentStateOf, isDrill, openSinceOf } from "../store/incidents.ts";
  import {
    assignContact,
    closePoint,
    entriesForIncident,
    handOver,
    lastHeardByCounterparty,
    listIncidents,
    listRegister,
    releaseContact,
  } from "../store/index.ts";
  import {
    correctionsByTarget,
    currentText,
    entriesForPoint,
    textVersions,
    type MessageView,
    type PointView,
  } from "../store/journalView.ts";
  import { hasRadio, sortedByLabel } from "../store/register.ts";
  import type { Incident, JournalEntry, RegisterEntry } from "../store/types.ts";
  import { hubRadio, radioErrorText, sync } from "../sync/index.ts";
  import ComposeForm from "../components/ComposeForm.svelte";
  import Icon from "../components/Icon.svelte";
  import ManualEntryForm, { type Recorded } from "../components/ManualEntryForm.svelte";
  import PointAssignments from "../components/PointAssignments.svelte";
  import Row from "../components/Row.svelte";
  import RowHistory from "../components/RowHistory.svelte";
  import StatusColumnHead from "../components/StatusColumnHead.svelte";
  import StatusSlots from "../components/StatusSlots.svelte";

  let incidents: Incident[] = $state([]);
  let register: RegisterEntry[] = $state([]);
  let entries: JournalEntry[] = $state([]);
  let heard: Map<string, string> = $state(new Map());
  let loadError: string | null = $state(null);
  let actionError: string | null = $state(null);
  // Bumped after every write from this screen, so the effect below reloads.
  let ownRevision = $state(0);
  let busy = $state(false);
  // Ticks once a second: the ages and the incident's open time move without a reload.
  let nowMs = $state(Date.now());
  let compose: ComposeForm | undefined = $state(undefined);
  let record: ManualEntryForm | undefined = $state(undefined);
  // The compose card: which of the journal's two tabs it holds while a reply or a courier
  // copy is being written, or null when it is closed.
  let composeOpen: "meshcore" | "record" | null = $state(null);

  // The name typed for the operator taking over; the handover happens on Take over.
  let newOperator = $state(settings.operatorName);
  // The handover done on this visit, for the printed header; null until one is done.
  interface Handover {
    from: string;
    to: string;
    at: string;
  }
  let lastHandover = $state<Handover | null>(null);
  // The print time, taken when Print is pressed.
  let printedAt = $state("");
  // The one open row across the five lists (P3-04), or null.
  let openRow: string | null = $state(null);
  // The point (P3-05) whose Close form is open, and the reason typed for it (required).
  let closing: string | null = $state(null);
  let reason = $state("");

  const incidentId = $derived(currentIncidentId());
  const current = $derived(incidents.find((incident) => incident.id === incidentId) ?? null);
  const incidentState = $derived(current === null ? null : incidentStateOf(entries, current.id));
  // Since when it has been open (P5-37, as the top bar since P5-29): its latest reopening, else
  // its creation (store/incidents.ts openSinceOf); a closed one keeps its creation.
  const openSince = $derived(
    current === null ? null : (openSinceOf(current, entries) ?? current.createdAt),
  );
  const drill = $derived(isDrill(current));
  const labels = $derived(new Map(register.map((entry) => [entry.id, entry.label])));
  const sortedRegister = $derived(sortedByLabel(register, language()));
  const registerById = $derived(new Map(register.map((entry) => [entry.id, entry])));
  // The point filter (P4-14, the journal's): the three message lists read the entries tagged
  // with the point plus its origin and history while one is active; the points list reads
  // everything — it is where the points are.
  const filter = $derived(pointFilter());
  const everything = $derived(buildHandover(entries));
  const lists = $derived.by(() => {
    if (filter === null) {
      return everything;
    }
    const filtered = buildHandover(entriesForPoint(entries, filter.id));
    return { ...filtered, points: everything.points };
  });
  // Who is on each point (store/assignments.ts), as register entries.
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
  // Every correction by the entry it corrects: a row's text is its current one (P3-02).
  const corrections = $derived(correctionsByTarget(entries));
  const blindAfterMs = $derived(settings.blindAfterMinutes * 60_000);
  const quiet = $derived(quietRadios(register, heard, { nowMs, blindAfterMs }));
  // The hub's radio (P4-06): its state as /radio/state and the radio events say, its queue.
  const hubState = $derived(hubRadio.state());
  const radioAvailability = $derived(hubRadio.availability());
  const radioState = $derived(
    radioAvailability === "ok" && hubState !== null ? hubState.state : null,
  );
  const radioElapsed = $derived(hubRadio.elapsedMs(nowMs));
  const radioReason = $derived(radioState === "disconnected" ? (hubState?.reason ?? null) : null);
  // A radio message can be sent while the hub with the radio answers; the hub's own queue
  // pauses while its companion is away.
  const radioReady = $derived(radioAvailability === "ok");
  // The radio chip's tint, as the bar's chip (lib/statusChips.ts): connected grey, connecting
  // warn, blind, disconnected and no radio danger.
  const radioTint = $derived(
    radioState === "connected" ? "neutral" : radioState === "connecting" ? "warn" : "danger",
  );
  const queue = $derived(hubRadio.queue());
  const canTakeOver = $derived(
    !busy && newOperator.trim() !== "" && newOperator.trim() !== settings.operatorName.trim(),
  );
  // The printed header: the handover done here, or else the operator now and the name typed
  // for the next one; while that is still the current name, "To" is a line to write on
  // (P2-05: the field starts with the current name, which is not a handover).
  const printFrom = $derived(lastHandover?.from ?? settings.operatorName.trim());
  const printTo = $derived(
    lastHandover?.to ??
      (newOperator.trim() === settings.operatorName.trim() ? "" : newOperator.trim()),
  );
  const printTime = $derived(lastHandover?.at ?? printedAt);

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  async function reload(id: string | null) {
    try {
      incidents = await listIncidents();
      register = await listRegister();
      heard = await lastHeardByCounterparty();
      if (id === null) {
        entries = [];
      } else {
        const loaded = await entriesForIncident(id);
        if (currentIncidentId() === id) {
          entries = loaded;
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
    // The switcher in the top bar closed or reopened the incident (P2-02).
    incidentRevision();
    void ownRevision;
    void reload(incidentId);
  });

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  async function changed() {
    ownRevision += 1;
    await reload(currentIncidentId());
  }

  function age(timestamp: string): string {
    return formatElapsed(nowMs - Date.parse(timestamp));
  }

  // --- the open row (P3-04) --------------------------------------------------------------

  // A click, Enter or Space on a row's line opens it and closes any other; the close form
  // goes with the row that held it.
  function toggleRow(id: string) {
    openRow = openRow === id ? null : id;
    closing = null;
    reason = "";
  }

  // Esc: the close form first, then the open row.
  $effect(() =>
    onShortcut("cancel", () => {
      if (closing !== null) {
        cancelClose();
        return true;
      }
      if (openRow === null) {
        return false;
      }
      openRow = null;
      return true;
    }),
  );

  // How many lines a row's history has: an outgoing message's transitions and the versions
  // of a corrected text. A row with none and no action is a plain line.
  function historyLines(view: MessageView): number {
    return view.history.length + textVersions(view.entry, view.corrections).length;
  }

  // --- the handover ----------------------------------------------------------------------

  async function takeOver(event: SubmitEvent) {
    event.preventDefault();
    if (!canTakeOver || current === null) {
      return;
    }
    busy = true;
    actionError = null;
    const from = settings.operatorName.trim();
    try {
      const note = await handOver(current.id, newOperator);
      if (note !== null) {
        lastHandover = { from, to: note.operator, at: note.timestamp };
        newOperator = note.operator;
        showToast(t("handover.operator.done", { from, to: note.operator }));
      }
      await changed();
    } catch (failure) {
      actionError = t("handover.operator.failed", { error: describe(failure) });
    } finally {
      busy = false;
    }
  }

  // --- the rows' actions (the journal screen's paths, P0-05 / P0-07 / P1-02; the hub's since P4-06)

  // Retry on a given-up row: the hub queues the message again (POST /radio/retry).
  async function transmit(message: JournalEntry) {
    try {
      await hubRadio.retry(message.id);
    } catch (failure) {
      actionError = t("send.failed", { error: radioErrorText(failure) });
    }
    await changed();
  }

  // The status column's words while the hub holds the message.
  function inflight(messageId: string): string | null {
    const text = inflightText(messageId, queue);
    return text === null ? null : tText(text);
  }

  // Transmitting, waiting or held by nobody (lib/sendState.ts, P3-08).
  function sendState(messageId: string): SendState {
    return sendStateOf(messageId, queue);
  }

  function canRetry(view: MessageView): boolean {
    return view.entry.transport === "mesh" && sendState(view.entry.id) === null && radioReady;
  }

  // "Send by courier" writes a status by hand, which a live transmission refuses (P3-08): it
  // is hidden while the radio is transmitting the message; a message waiting in a queue (a
  // retry from the queue screen) offers it and leaves the queue.
  function canMark(view: MessageView): boolean {
    return sendState(view.entry.id) !== "transmitting";
  }

  async function retry(view: MessageView) {
    actionError = null;
    await transmit(view.entry);
  }

  // "Send by courier" (P3-01): the New record tab opens as an outgoing courier message to
  // the same recipient with the original's text; adding it writes the copy with a point on
  // it (P3-07) and the reason on the original (store/handover.ts).
  async function courier(view: MessageView) {
    await open(courierPrefill(view.entry));
  }

  function cancelClose() {
    closing = null;
    reason = "";
  }

  // --- points (P3-05) --------------------------------------------------------------------

  function startClosePoint(view: PointView) {
    actionError = null;
    closing = view.point.id;
    reason = "";
  }

  // Close point with the reason: the point leaves the list; the journal keeps it, closed.
  async function closePointRow(view: PointView, event: SubmitEvent) {
    event.preventDefault();
    if (busy || reason.trim() === "") {
      return;
    }
    busy = true;
    actionError = null;
    try {
      await closePoint(view.point, reason);
      closing = null;
      reason = "";
      await changed();
    } catch (failure) {
      actionError = t("journal.point.failed", { error: describe(failure) });
    } finally {
      busy = false;
    }
  }

  // The two assignment writes (P4-14), from the points list.
  async function assign(point: JournalEntry, registerEntryId: string) {
    await assignContact(point, registerEntryId);
    await changed();
  }

  async function release(point: JournalEntry, registerEntryId: string) {
    await releaseContact(point, registerEntryId);
    await changed();
  }

  // The radios on a point: its assigned contacts with a public key, for the status request.
  function radiosOn(view: PointView): RegisterEntry[] {
    return (assignments.get(view.point.id) ?? []).filter(hasRadio);
  }

  // "Meld status" to every radio assigned to a point (P4-14): one send-to-all, tagged with the
  // point, written and sent by the hub.
  async function pointStatusRequest(view: PointView) {
    const radios = radiosOn(view);
    if (busy || current === null || radios.length === 0) {
      return;
    }
    busy = true;
    actionError = null;
    try {
      await hubRadio.sendAll({
        incidentId: current.id,
        counterpartyIds: radios.map((entry) => entry.id),
        text: STATUS_REQUEST_BODY,
        pointIds: [view.point.id],
      });
      showToast(t("handover.points.statusRequested", { n: radios.length }));
      await changed();
    } catch (failure) {
      actionError = t("send.failed", { error: radioErrorText(failure) });
    } finally {
      busy = false;
    }
  }

  // The line a point was opened from: the direction glyph and the counterparty of a
  // message, the operator of a note, then its time.
  function originText(view: PointView): string {
    const origin = view.origin;
    if (origin === undefined) {
      return "";
    }
    const time = formatShortTime(origin.timestamp);
    if (origin.type === "message_in" || origin.type === "message_out") {
      const glyph = DIRECTION_GLYPH[origin.type === "message_in" ? "in" : "out"];
      return `${glyph} ${label(origin)} · ${time}`;
    }
    return `${origin.operator} · ${time}`;
  }

  // The compose card opens between the head and the lists with the tab the action decided,
  // prefilled.
  async function open(intent: ComposePrefill) {
    actionError = null;
    composeOpen = intent.tab;
    await tick();
    if (intent.tab === "meshcore") {
      void compose?.prefill(intent);
    } else {
      void record?.prefill(intent);
    }
  }

  // Reply from the row (P1-02, rerouted in P3-01): MeshCore for an incoming mesh message,
  // New record on the same transport for one by phone, courier or verbal.
  async function reply(entry: JournalEntry) {
    await open(replyPrefill(entry));
  }

  function closeCompose() {
    composeOpen = null;
  }

  // The hub wrote and queued the reply; the lists reload.
  async function onsent(message: JournalEntry) {
    actionError = null;
    composeOpen = null;
    void message;
    await changed();
  }

  // A record from the card: a reply by hand, or the courier copy (with its point) that
  // replaced a given-up message, which is a toast; when the hub could not write the reason on
  // the original (not connected), the toast says so instead.
  async function onadded(recorded: Recorded) {
    actionError = null;
    composeOpen = null;
    if (recorded.replaced !== null) {
      showToast(
        t("handover.givenUp.resentDone", {
          via: t(`send.transport.${recorded.entry.transport ?? "courier"}`),
        }),
      );
    } else if (recorded.hubError !== null) {
      showToast(t("handover.givenUp.resentNoHub", { error: recorded.hubError }));
    }
    await changed();
  }

  // "Meld status" to a quiet radio: a radio message, written and sent by the hub (P4-06).
  async function statusRequest(entry: RegisterEntry) {
    if (busy || current === null) {
      return;
    }
    busy = true;
    actionError = null;
    try {
      await hubRadio.send({
        incidentId: current.id,
        counterpartyId: entry.id,
        text: STATUS_REQUEST_BODY,
      });
      showToast(t("send.result", { label: entry.label }));
      await changed();
    } catch (failure) {
      actionError = t("send.failed", { error: radioErrorText(failure) });
    } finally {
      busy = false;
    }
  }

  // --- print -----------------------------------------------------------------------------

  // The page prints itself: the header below is print-only, the controls and forms are not
  // printed. The document title carries the incident while the dialog is open.
  async function print() {
    if (current === null) {
      return;
    }
    printedAt = now().timestamp;
    await tick();
    const title = document.title;
    document.title = t("handover.print.pageTitle", { incident: incidentName(current) });
    try {
      window.print();
    } finally {
      document.title = title;
    }
  }

  function label(entry: JournalEntry): string {
    return labels.get(entry.counterpartyId ?? "") ?? "";
  }

  // What an entry says now: the latest correction's text when it was corrected.
  function text(entry: JournalEntry): string {
    return currentText(entry, corrections.get(entry.id) ?? []);
  }
</script>

<!-- The time of an entry with its age after it, and the counterparty with the direction
     glyph and the transport when it is not the radio: the journal's cells
     (components/Timeline.svelte). -->
{#snippet timeCell(entry: JournalEntry)}
  <span class="row-time" title={formatDateTime(entry.timestamp)}>
    {formatShortTime(entry.timestamp)}<span class="row-meta age" title={t("handover.column.age")}>
      {age(entry.timestamp)}
    </span>
  </span>
{/snippet}

{#snippet whoCell(entry: JournalEntry, direction: "out" | "in")}
  <span class="row-who">
    <span class="row-dir" aria-hidden="true">{DIRECTION_GLYPH[direction]}</span><span
      class="visually-hidden"
    >
      {t(`journal.type.message_${direction}`)}
    </span>{label(entry)}
    {#if entry.transport !== undefined && entry.transport !== "mesh"}
      <span class="row-meta">· {t(`send.transport.${entry.transport}`)}</span>
    {/if}
  </span>
{/snippet}

<!-- A radio message's status column: the two slots, with the in-flight words in the tooltip
     while the outbox or the queue holds it. -->
{#snippet stripCell(view: MessageView)}
  <StatusSlots strip={view.strip} inflightText={inflight(view.entry.id)} />
{/snippet}

<!-- The page heading is for assistive technology; the bar's navigation names the screen. -->
<h1 class="visually-hidden no-print">{t("handover.title")}</h1>

{#if loadError}
  <p class="msg msg-danger no-print" role="alert"><Icon name="warning" />{loadError}</p>
{/if}

{#if current === null}
  <div class="empty no-print">
    <p>{t("print.noIncident")}</p>
    <button type="button" class="btn btn-primary" onclick={() => openPopover("incident")}>
      {t("journal.incident.choose")}
    </button>
  </div>
{:else}
  <!-- The header on paper: the incident, the handover time and both names. -->
  <header class="print-only">
    <h1>{t("handover.print.title", { incident: incidentName(current) })}</h1>
    {#if drill}
      <p class="msg msg-drill"><Icon name="drill" />{t("print.drill")}</p>
    {/if}
    <dl class="dl">
      <dt>{t("handover.print.time")}</dt>
      <dd>{printTime === "" ? "" : formatDateTime(printTime)}</dd>
      <dt>{t("handover.print.from")}</dt>
      <dd>{printFrom}</dd>
      <dt>{t("handover.print.to")}</dt>
      <dd>
        {#if printTo === ""}<span class="blank" aria-hidden="true"></span>{:else}{printTo}{/if}
      </dd>
    </dl>
  </header>

  <div class="layout" class:replying={composeOpen !== null}>
    <!-- The slim card: the incident, the operator change, the clock, the radio, Print. -->
    <section class="card head no-print" aria-label={t("handover.title")} data-handover-head>
      <div class="field">
        <span class="field-label">{t("journal.incident.label")}</span>
        <span class="value">
          {incidentName(current)}
          {#if incidentState === "closed"}
            <span class="chip">
              <span class="chip-dot"></span>{t("journal.incident.state.closed")}
            </span>
          {/if}
        </span>
        <span class="field-help">
          {t("handover.incident.openFor", {
            elapsed: formatElapsed(nowMs - Date.parse(openSince ?? current.createdAt)),
          })}
        </span>
      </div>

      <!-- Changing the name here is the handover. -->
      <form class="field operator" onsubmit={takeOver}>
        <label for="handover-operator">{t("handover.operator.label")}</label>
        <div class="field-line">
          <input
            id="handover-operator"
            type="text"
            autocomplete="name"
            bind:value={newOperator}
            disabled={busy}
            aria-describedby="handover-operator-help"
          />
          <button type="submit" class="btn btn-primary" disabled={!canTakeOver}>
            {t("handover.operator.takeOver")}
          </button>
        </div>
        <span class="field-help" id="handover-operator-help" title={t("handover.operator.help")}>
          {t("handover.operator.current", { name: settings.operatorName })}
        </span>
      </form>

      <!-- The settings' clock box, repeated: a clock not confirmed is the first thing to fix. -->
      <div class="field">
        <span class="field-label">{t("settings.clock")}</span>
        <label class="check">
          <input
            type="checkbox"
            checked={clockTrust() !== "unknown"}
            disabled={clockTrust() === "ntp"}
            onchange={(event) => setClockConfirmed(event.currentTarget.checked)}
          />
          {t("settings.clockConfirm")}
        </label>
        <span
          class="field-help"
          role="status"
          data-trust={clockTrust()}
          title={t(`settings.clockTrust.${clockTrust()}`)}
        >
          {t(`settings.clockTrust.${clockTrust()}`)}
        </span>
      </div>

      <div class="field">
        <span class="field-label">{t("topbar.radio")}</span>
        <span class="value">
          <a
            class="chip {chipClass(radioTint)}"
            href={hashFor("radio")}
            data-state={radioState ?? radioAvailability}
          >
            <Icon name="radio" />
            {#if radioState === null}
              {t(
                radioAvailability === "noRadioHere"
                  ? "radio.status.elsewhere"
                  : radioAvailability === "unknown"
                    ? "radio.status.unknown"
                    : "radio.status.disconnected",
              )}
            {:else}
              {t(`radio.status.${radioState}`)}{#if radioReason !== null}
                · {t(`radio.reason.${radioReason}`)}{/if}
            {/if}
          </a>
        </span>
        <span class="field-help">
          {#if radioElapsed === null}
            {t("handover.radio.never")}
          {:else}
            {t("radio.heard", { elapsed: formatElapsed(radioElapsed) })}
          {/if}
        </span>
      </div>

      <div class="head-actions">
        <button type="button" class="btn" onclick={print}>
          <Icon name="print" />{t("handover.print")}
        </button>
      </div>
    </section>

    <!-- Reply and "send by courier" land here: the journal's tab the action belongs to,
         prefilled from the row. -->
    {#if composeOpen !== null}
      <section
        class="card compose-card no-print"
        aria-labelledby="handover-compose-heading"
        data-compose={composeOpen}
      >
        <h2 id="handover-compose-heading" class="card-title">
          <span>
            {composeOpen === "meshcore" ? t("journal.compose.title") : t("journal.add.title")}
          </span>
          <button
            type="button"
            class="btn btn-quiet btn-icon"
            aria-label={t("handover.compose.close")}
            title={t("handover.compose.close")}
            onclick={closeCompose}
          >
            <Icon name="close" />
          </button>
        </h2>
        {#key current.id}
          {#if composeOpen === "meshcore"}
            <ComposeForm
              bind:this={compose}
              incidentId={current.id}
              {drill}
              register={sortedRegister}
              points={everything.points}
              {onsent}
            />
          {:else}
            <ManualEntryForm
              bind:this={record}
              incidentId={current.id}
              register={sortedRegister}
              points={everything.points}
              {onadded}
            />
          {/if}
        {/key}
      </section>
    {/if}

    {#if actionError}
      <p class="msg msg-danger no-print" role="alert"><Icon name="warning" />{actionError}</p>
    {/if}

    <div class="lists">
      <!-- The open points (P3-05): the to-do list, first and across the width; a row opens
           on its Close with the reason field in place. -->
      <section
        class="card list-card points-card"
        aria-labelledby="handover-points-heading"
        data-list="points"
      >
        <h2 id="handover-points-heading" class="card-title" title={t("handover.points.help")}>
          <span>{t("handover.points.title")} <span class="count">{lists.points.length}</span></span>
        </h2>
        {#if lists.points.length === 0}
          <p class="msg">{t("handover.points.empty")}</p>
        {:else}
          <div class="rows-box list-box">
            <ol class="rows rows-3">
              {#each lists.points as view (view.point.id)}
                <Row
                  id={view.point.id}
                  type="point"
                  open={openRow === view.point.id}
                  ontoggle={() => toggleRow(view.point.id)}
                >
                  {#snippet line()}
                    <span class="row-time" title={formatDateTime(view.openedAt)}>
                      {formatShortTime(view.openedAt)}<span
                        class="row-meta age"
                        title={t("handover.column.age")}
                      >
                        {age(view.openedAt)}
                      </span>
                    </span>
                    <span class="row-body">{view.title}</span>
                    <span class="row-meta">{originText(view)}</span>
                  {/snippet}
                  {#snippet area()}
                    <!-- Who is on the point (P4-14): chips with ✕, Assign. -->
                    <PointAssignments
                      point={view}
                      assigned={assignments.get(view.point.id) ?? []}
                      register={sortedRegister}
                      onassign={assign}
                      onrelease={release}
                    />
                    {#if closing === view.point.id}
                      <form
                        class="row-form no-print"
                        onsubmit={(event) => closePointRow(view, event)}
                      >
                        <div class="field">
                          <input
                            type="text"
                            placeholder={t("journal.manual.reason")}
                            aria-label={t("journal.manual.reason")}
                            bind:value={reason}
                          />
                        </div>
                        <button
                          type="submit"
                          class="btn btn-primary"
                          disabled={busy || reason.trim() === ""}
                        >
                          {t("journal.point.close")}
                        </button>
                        <button type="button" class="btn" onclick={cancelClose}>
                          {t("journal.action.cancel")}
                        </button>
                      </form>
                    {:else}
                      <span class="row-actions no-print">
                        <!-- "Meld status" to the point's radios, as one batch tagged with it. -->
                        <button
                          type="button"
                          class="btn btn-quiet"
                          data-point-status-request={view.point.id}
                          title={radiosOn(view).length === 0
                            ? t("handover.points.noRadios")
                            : radioReady
                              ? t("handover.points.statusRequestHelp")
                              : t("send.offline")}
                          disabled={busy ||
                            !radioReady ||
                            !hasOperatorName() ||
                            radiosOn(view).length === 0}
                          onclick={() => pointStatusRequest(view)}
                        >
                          <Icon name="send" />{t("handover.quiet.request")}
                        </button>
                        <button
                          type="button"
                          class="btn btn-quiet"
                          disabled={busy}
                          onclick={() => startClosePoint(view)}
                        >
                          <Icon name="check" />{t("journal.point.close")}
                        </button>
                      </span>
                    {/if}
                  {/snippet}
                </Row>
              {/each}
            </ol>
          </div>
        {/if}
      </section>

      <!-- Undelivered: still waiting on the radio. Plain rows with their history; the
           given-up ones are the next card's. -->
      <section
        class="card list-card"
        aria-labelledby="handover-undelivered-heading"
        data-list="undelivered"
      >
        <h2
          id="handover-undelivered-heading"
          class="card-title"
          title={t("handover.undelivered.help")}
        >
          <span>
            {t("handover.undelivered.title")}
            <span class="count">{lists.undelivered.length}</span>
          </span>
        </h2>
        {#if lists.undelivered.length === 0}
          <p class="msg">{t("handover.undelivered.empty")}</p>
        {:else}
          <div class="rows-box list-box">
            <StatusColumnHead />
            <ol class="rows">
              {#each lists.undelivered as view (view.entry.id)}
                <Row
                  id={view.entry.id}
                  type="message_out"
                  openable={historyLines(view) > 0}
                  open={openRow === view.entry.id}
                  ontoggle={() => toggleRow(view.entry.id)}
                >
                  {#snippet line()}
                    {@render timeCell(view.entry)}
                    {@render whoCell(view.entry, "out")}
                    <span class="row-body">{currentText(view.entry, view.corrections)}</span>
                    {@render stripCell(view)}
                  {/snippet}
                  {#snippet area()}
                    <RowHistory
                      entry={view.entry}
                      history={view.history}
                      corrections={view.corrections}
                    />
                  {/snippet}
                </Row>
              {/each}
            </ol>
          </div>
        {/if}
      </section>

      <section
        class="card list-card"
        aria-labelledby="handover-givenup-heading"
        data-list="givenUp"
      >
        <h2 id="handover-givenup-heading" class="card-title" title={t("handover.givenUp.help")}>
          <span>
            {t("handover.givenUp.title")} <span class="count">{lists.givenUp.length}</span>
          </span>
        </h2>
        {#if lists.givenUp.length === 0}
          <p class="msg">{t("handover.givenUp.empty")}</p>
        {:else}
          <div class="rows-box list-box">
            <StatusColumnHead />
            <ol class="rows">
              {#each lists.givenUp as view (view.entry.id)}
                <Row
                  id={view.entry.id}
                  type="message_out"
                  status="given_up"
                  open={openRow === view.entry.id}
                  ontoggle={() => toggleRow(view.entry.id)}
                >
                  {#snippet line()}
                    {@render timeCell(view.entry)}
                    {@render whoCell(view.entry, "out")}
                    <span class="row-body">{currentText(view.entry, view.corrections)}</span>
                    {@render stripCell(view)}
                  {/snippet}
                  {#snippet area()}
                    <RowHistory
                      entry={view.entry}
                      history={view.history}
                      corrections={view.corrections}
                    />
                    <span class="row-actions no-print">
                      {#if canRetry(view)}
                        <button
                          type="button"
                          class="btn btn-quiet"
                          disabled={busy}
                          onclick={() => retry(view)}
                        >
                          <Icon name="retry" />{t("send.retry")}
                        </button>
                      {/if}
                      {#if canMark(view)}
                        <button
                          type="button"
                          class="btn btn-quiet"
                          title={t("handover.givenUp.courierHelp")}
                          disabled={busy}
                          onclick={() => courier(view)}
                        >
                          <Icon name="send" />{t("handover.givenUp.courier")}
                        </button>
                      {/if}
                    </span>
                  {/snippet}
                </Row>
              {/each}
            </ol>
          </div>
        {/if}
      </section>

      <section
        class="card list-card"
        aria-labelledby="handover-unanswered-heading"
        data-list="unanswered"
      >
        <h2
          id="handover-unanswered-heading"
          class="card-title"
          title={t("handover.unanswered.help")}
        >
          <span>
            {t("handover.unanswered.title")}
            <span class="count">{lists.unanswered.length}</span>
          </span>
        </h2>
        {#if lists.unanswered.length === 0}
          <p class="msg">{t("handover.unanswered.empty")}</p>
        {:else}
          <div class="rows-box list-box">
            <ol class="rows rows-in">
              {#each lists.unanswered as entry (entry.id)}
                <Row
                  id={entry.id}
                  type="message_in"
                  open={openRow === entry.id}
                  ontoggle={() => toggleRow(entry.id)}
                >
                  {#snippet line()}
                    {@render timeCell(entry)}
                    {@render whoCell(entry, "in")}
                    <span class="row-body">{text(entry)}</span>
                  {/snippet}
                  {#snippet area()}
                    <RowHistory {entry} corrections={corrections.get(entry.id) ?? []} />
                    <span class="row-actions no-print">
                      <button type="button" class="btn btn-quiet" onclick={() => reply(entry)}>
                        <Icon name="reply" />{t("journal.action.reply")}
                      </button>
                    </span>
                  {/snippet}
                </Row>
              {/each}
            </ol>
          </div>
        {/if}
      </section>

      <section class="card list-card" aria-labelledby="handover-quiet-heading" data-list="quiet">
        <h2
          id="handover-quiet-heading"
          class="card-title"
          title={t("handover.quiet.help", { n: settings.blindAfterMinutes })}
        >
          <span>{t("handover.quiet.title")} <span class="count">{quiet.length}</span></span>
        </h2>
        {#if quiet.length === 0}
          <p class="msg">{t("handover.quiet.empty", { n: settings.blindAfterMinutes })}</p>
        {:else}
          <div class="rows-box list-box">
            <!-- Register rows, not journal rows: the one action sits on a line under the
                 row, always. -->
            <ol class="rows rows-2">
              {#each quiet as row (row.entry.id)}
                <li
                  data-register-id={row.entry.id}
                  data-never={row.at === null ? "true" : undefined}
                >
                  <span class="row-who">{row.entry.label}</span>
                  {#if row.at === null}
                    <span class="row-strip chip chip-danger">
                      <span class="glyph">!</span>{t("journal.heard.never")}
                    </span>
                  {:else}
                    <span class="row-strip row-time" title={formatDateTime(row.at)}>
                      {t("journal.heard.ago", { elapsed: age(row.at) })}
                    </span>
                  {/if}
                  <span class="row-actions no-print">
                    <button
                      type="button"
                      class="btn btn-quiet"
                      title={radioReady ? t("handover.quiet.requestHelp") : t("send.offline")}
                      disabled={busy || !radioReady || !hasOperatorName()}
                      onclick={() => statusRequest(row.entry)}
                    >
                      <Icon name="send" />{t("handover.quiet.request")}
                    </button>
                  </span>
                </li>
              {/each}
            </ol>
          </div>
        {/if}
      </section>
    </div>
  </div>
{/if}

<style>
  /* Layout only (docs/design.md §Screens → Handover): the slim card, then the points card
     across the width, as tall as its rows up to a cap, and the four cards in a 2 × 2 grid
     that takes the rest of the viewport, each list scrolling in its card; one column under
     60 rem, where the page scrolls. */
  .print-only {
    display: none;
  }

  .layout {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    height: calc(100vh - 3.5rem - 2 * var(--s-5));
    min-height: 24rem;
  }

  .head {
    flex: none;
    display: flex;
    flex-wrap: wrap;
    align-items: flex-start;
    gap: var(--s-3) var(--s-5);
    padding-top: var(--s-4);
    padding-bottom: var(--s-4);
  }

  .head > .field {
    flex: 1 1 11rem;
    min-width: 0;
  }

  .head > .operator {
    flex: 1.5 1 16rem;
  }

  .head .value {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--s-2);
    min-height: 2.25rem;
    overflow-wrap: anywhere;
  }

  .head .field-help {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  /* Print sits at the row's end, level with the controls. */
  .head-actions {
    display: flex;
    align-items: center;
    flex: none;
    margin-left: auto;
    margin-top: calc(var(--fs-14) * 1.45 + var(--s-1));
  }

  .compose-card {
    flex: none;
    padding-top: var(--s-4);
    padding-bottom: var(--s-4);
  }

  .compose-card .card-title {
    margin-bottom: var(--s-2);
  }

  .lists {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    grid-template-rows: auto repeat(2, minmax(0, 1fr));
    gap: var(--s-4);
    flex: 1 1 auto;
    min-height: 0;
  }

  .points-card {
    grid-column: 1 / -1;
  }

  .points-card .list-box {
    max-height: 30vh;
  }

  .list-card {
    display: flex;
    flex-direction: column;
    min-height: 0;
    padding-top: var(--s-4);
    padding-bottom: var(--s-4);
  }

  .list-card .card-title {
    margin-bottom: var(--s-2);
  }

  .list-card .msg {
    margin: 0;
  }

  .list-box {
    flex: 1 1 auto;
  }

  .age {
    margin-left: var(--s-2);
  }

  .msg {
    margin: 0;
  }

  /* While a reply is being written the compose card takes its room and the page scrolls,
     rather than the lists shrinking to their titles. */
  .layout.replying {
    height: auto;
  }

  .layout.replying .lists {
    grid-template-rows: auto;
  }

  .layout.replying .list-box {
    max-height: 40vh;
  }

  @media (max-width: 60rem) {
    .layout {
      height: auto;
    }

    .lists {
      grid-template-columns: minmax(0, 1fr);
      grid-template-rows: auto;
    }

    .list-box,
    .points-card .list-box {
      max-height: 50vh;
    }
  }

  /* On paper (styles/base.css hides the bar; the controls are no-print): the header with the
     time and both names, then the five lists one after the other, as plain rows. */
  @media print {
    .print-only {
      display: block;
    }

    .print-only h1 {
      margin: 0 0 var(--s-2);
    }

    .print-only .dl {
      margin: var(--s-2) 0 var(--s-4);
    }

    .blank {
      display: inline-block;
      width: 12rem;
      border-bottom: 1px solid var(--ink);
    }

    .layout {
      display: block;
      height: auto;
    }

    .lists {
      display: block;
    }

    .list-card {
      display: block;
      padding: 0;
      border-width: 0;
      margin-bottom: var(--s-4);
      break-inside: avoid;
    }

    .list-box,
    .points-card .list-box {
      max-height: none;
      overflow: visible;
      border-width: 0;
    }

    .list-box li {
      break-inside: avoid;
    }
  }
</style>
