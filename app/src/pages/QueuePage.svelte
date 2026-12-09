<script lang="ts">
  // Send to all (P0-08; on the design language in P2-04; the hub's queue since P4-06): the
  // compose card on top, the queue as a table below it, which the staff watch drain. The queue
  // is the hub's (`/radio/state` → `queue`, kept live by the `radio` event): its batches —
  // every send-to-all under its batchId, a single send as a batch of its own, the pending
  // messages the hub found at start as a restored batch — its waiting list, the message on
  // the air and the gap. The messages themselves are journal entries the sync brought in; the
  // state chip of a row is derived from the journal on every change, with the journal's
  // status symbol (the clock while the hub holds the message, P3-03). The card's title carries
  // the progress line — the counts as counter chips (lib/queueRows.ts), the phase (the next
  // transmission's countdown, who is being sent to, the paused chip while the hub's companion
  // is away) and the time to drain — and Retry all; every given-up row has its own Retry,
  // which posts `/radio/retry`; a waiting row has "Take out" (`/radio/cancel`, P5-03), and a row
  // taken out has Retry, which puts it back. Once a batch is queued the compose card closes and the queue
  // takes the screen; "New message to many" in the queue's title opens it again.
  import { t, language } from "../i18n/index.svelte.ts";
  import { currentIncidentId } from "../lib/currentIncident.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { chipClass, counterChips } from "../lib/journalRows.ts";
  import { openPopover } from "../lib/popover.svelte.ts";
  import { drainMs, earliestMs } from "../lib/queueEstimate.ts";
  import { queueCounters, queueRowChip, queueRowShape } from "../lib/queueRows.ts";
  import { isDrill } from "../store/incidents.ts";
  import { journalStore, listIncidents, listRegister } from "../store/index.ts";
  import { isMessageHandedOver, pointsFor } from "../store/journalView.ts";
  import { sortedByLabel } from "../store/register.ts";
  import { statusOf } from "../store/status.ts";
  import type { Incident, JournalEntry, RegisterEntry, Status } from "../store/types.ts";
  import { hubRadio, radioErrorText, sync } from "../sync/index.ts";
  import type { QueueBatch } from "../sync/radioTypes.ts";
  import BatchComposeForm from "../components/BatchComposeForm.svelte";
  import Icon from "../components/Icon.svelte";
  import SlotSymbol from "../components/SlotSymbol.svelte";

  let incidents: Incident[] = $state([]);
  let register: RegisterEntry[] = $state([]);
  // Every message the queue names, by id, and the entries of the incidents they belong to and of
  // the current one (its open points, for the compose card).
  let messages: Map<string, JournalEntry> = $state.raw(new Map());
  let entries: Map<string, JournalEntry[]> = $state.raw(new Map());
  let loadError: string | null = $state(null);
  let actionError: string | null = $state(null);
  let ownRevision = $state(0);
  // Ticks twice a second for the countdowns.
  let nowMs = $state(Date.now());
  // The compose card: open until a batch is queued, then opened again from the queue's title.
  let composeOpen = $state(true);

  const incidentId = $derived(currentIncidentId());
  const current = $derived(incidents.find((incident) => incident.id === incidentId) ?? null);
  const points = $derived(pointsFor(entries.get(incidentId ?? "") ?? []));
  const sortedRegister = $derived(sortedByLabel(register, language()));
  const labels = $derived(new Map(register.map((entry) => [entry.id, entry.label])));
  const queue = $derived(hubRadio.queue());
  const radioState = $derived(hubRadio.state());
  const availability = $derived(hubRadio.availability());
  const batches = $derived(queue?.batches ?? []);
  const messageIds = $derived(batches.flatMap((batch) => batch.messageIds));
  const phase = $derived(queue?.phase ?? "idle");
  const waiting = $derived(queue?.waiting ?? []);
  const sending = $derived(queue?.sending ?? null);
  const active = $derived(queue?.active ?? null);
  const errors = $derived(queue?.errors ?? {});

  // Re-read on every tick, so the countdown moves.
  const countdownMs = $derived.by(() => {
    void nowMs;
    const at = queue?.nextTransmissionAt ?? null;
    return at === null ? null : Math.max(0, Date.parse(at) - nowMs);
  });

  // The queue holds radio messages only, so every status is one of the chain's; a message
  // the sync has not brought in yet reads as pending, which is what the hub took it as.
  const statuses = $derived.by(() => {
    const map = new Map<string, Status>();
    for (const id of messageIds) {
      const message = messages.get(id);
      const loaded = message === undefined ? [] : (entries.get(message.incidentId) ?? []);
      const status = message === undefined ? "pending" : statusOf(loaded, message);
      if (status !== null) {
        map.set(id, status);
      }
    }
    return map;
  });

  const counters = $derived(counterChips(queueCounters(statuses.values())));

  // What "Retry all" takes: every given-up message the hub does not hold — but not one that
  // was then sent another way (a courier handoff, P5-17): that one is the copy's business, and
  // its own row still has Retry for whoever means it.
  const givenUpIds = $derived(
    messageIds.filter((id) => statuses.get(id) === "given_up" && !held(id) && !handedOver(id)),
  );

  const sendingLabel = $derived(
    labels.get(messages.get(sending ?? "")?.counterpartyId ?? "") ?? "",
  );

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  function held(messageId: string): boolean {
    return waiting.includes(messageId) || sending === messageId || active?.messageId === messageId;
  }

  function handedOver(messageId: string): boolean {
    const message = messages.get(messageId);
    return (
      message !== undefined && isMessageHandedOver(entries.get(message.incidentId) ?? [], message)
    );
  }

  async function reload(ids: readonly string[], currentId: string | null) {
    try {
      incidents = await listIncidents();
      register = await listRegister();
      const store = await journalStore();
      const found = new Map<string, JournalEntry>();
      for (const id of ids) {
        const entry = await store.getEntry(id);
        if (entry !== undefined) {
          found.set(id, entry);
        }
      }
      messages = found;
      const incidentIds = new Set<string>([...found.values()].map((entry) => entry.incidentId));
      if (currentId !== null) {
        incidentIds.add(currentId);
      }
      const loaded = new Map<string, JournalEntry[]>();
      for (const id of incidentIds) {
        loaded.set(id, await store.entriesForIncident(id));
      }
      entries = loaded;
      loadError = null;
    } catch (failure) {
      loadError = t("journal.loadFailed", { error: describe(failure) });
    }
  }

  $effect(() => {
    sync.revision();
    hubRadio.revision();
    void ownRevision;
    void reload(messageIds, incidentId);
  });

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 500);
    return () => clearInterval(timer);
  });

  // The hub wrote and queued the batch: the queue is what the operator watches now; the
  // compose card gives it the screen.
  function onstored(stored: JournalEntry[]) {
    actionError = null;
    void stored;
    composeOpen = false;
    ownRevision += 1;
  }

  async function retry(ids: readonly string[]) {
    actionError = null;
    try {
      for (const id of ids) {
        await hubRadio.retry(id);
      }
    } catch (failure) {
      actionError = t("send.failed", { error: radioErrorText(failure) });
    }
    ownRevision += 1;
  }

  // A waiting message leaves the queue; the hub writes nothing.
  async function takeOut(id: string) {
    actionError = null;
    try {
      await hubRadio.cancel(id);
    } catch (failure) {
      actionError = t("queue.item.cancelFailed", { error: radioErrorText(failure) });
    }
    ownRevision += 1;
  }

  // Retry is for a given-up message and for one that was taken out before it went (the hub
  // takes both); not for one the sync has not brought in yet.
  function canRetry(id: string, status: Status | null): boolean {
    return status === "given_up" || (status === "pending" && messages.has(id));
  }

  // What the state chip says for a row: the outbox's progress while the hub holds the
  // message, the queue's wait otherwise, else the derived status (null = held, the chip is warn).
  function rowState(id: string): { text: string; status: Status | null } {
    if (active !== null && active.messageId === id) {
      return {
        text: t(`send.inflight.${active.phase}`, {
          attempt: active.attempt + 1,
          max: active.maxAttempts,
        }),
        status: null,
      };
    }
    if (sending === id) {
      return { text: t("send.inflight.queued"), status: null };
    }
    if (waiting.includes(id)) {
      return { text: t("queue.item.waiting"), status: null };
    }
    const status = statuses.get(id) ?? "pending";
    return { text: t(`journal.status.${status}`), status };
  }

  function attemptText(id: string): string {
    if (active !== null && active.messageId === id) {
      return t("queue.item.attemptOf", { attempt: active.attempt + 1, max: active.maxAttempts });
    }
    return "";
  }

  // The earliest the message can go out (lib/queueEstimate.ts); nothing once it has gone.
  function earliestText(id: string): string {
    const ms = queue === null ? null : earliestMs(queue, id, nowMs);
    return ms === null ? "" : t("queue.item.earliest", { time: formatElapsed(ms) });
  }

  function formatTime(iso: string): string {
    return new Date(iso).toLocaleTimeString(language(), { timeStyle: "short" });
  }

  function batchTitle(batch: QueueBatch): string {
    const key = batch.restored ? "queue.batch.restored" : "queue.batch.title";
    return t(key, { time: formatTime(batch.createdAt), count: batch.messageIds.length });
  }
</script>

<!-- The page heading is for assistive technology; the bar's navigation names the screen. -->
<h1 class="visually-hidden">{t("queue.title")}</h1>

{#if loadError}
  <p class="msg msg-danger" role="alert"><Icon name="warning" />{loadError}</p>
{/if}

{#if current === null}
  <div class="empty">
    <p>{t("queue.noIncident")}</p>
    <button type="button" class="btn btn-primary" onclick={() => openPopover("incident")}>
      {t("journal.incident.choose")}
    </button>
  </div>
{:else}
  <div class="layout">
    {#if composeOpen}
      <section class="card compose-card" aria-labelledby="batch-compose-heading">
        <h2 id="batch-compose-heading" class="card-title">
          <span>{t("queue.compose.title")}</span>
          {#if messageIds.length > 0}
            <button
              type="button"
              class="btn btn-quiet btn-compact"
              onclick={() => (composeOpen = false)}
            >
              <Icon name="close" />{t("queue.compose.hide")}
            </button>
          {/if}
        </h2>
        {#key current.id}
          <BatchComposeForm
            incidentId={current.id}
            drill={isDrill(current)}
            register={sortedRegister}
            {points}
            {onstored}
          />
        {/key}
      </section>
    {/if}

    {#if actionError}
      <p class="msg msg-danger" role="alert"><Icon name="warning" />{actionError}</p>
    {/if}

    <section class="card queue-card" aria-labelledby="queue-heading">
      <h2 id="queue-heading" class="card-title">
        <span class="title-line">
          <span>{t("queue.list.title")}</span>
          <!-- The progress line: the counts, the phase, the time to drain. -->
          <span class="count progress" role="status">
            {#each counters as counter (counter.key)}
              <span class="chip {chipClass(counter.look.tint)}" data-kind={counter.key}>
                <span class="chip-dot" class:chip-dot-outline={counter.look.dot === "outline"}
                ></span>{t(`journal.batch.counter.${counter.key}`, { n: counter.n })}
              </span>
            {/each}
            {#if phase === "paused"}
              <span class="chip chip-warn" title={t("queue.paused")}>
                <span class="chip-dot chip-dot-outline"></span>{t("queue.pausedShort")}
              </span>
            {:else if phase === "gap" && countdownMs !== null}
              <span>{t("queue.next", { s: Math.ceil(countdownMs / 1000) })}</span>
            {:else if phase === "sending" && sending !== null}
              <span>{t("queue.sending", { label: sendingLabel })}</span>
            {:else if messageIds.length > 0}
              <span>{t("queue.idle")}</span>
            {/if}
            {#if queue !== null && waiting.length > 0}
              <span
                >{t("queue.drain", {
                  count: waiting.length,
                  time: formatElapsed(drainMs(queue)),
                })}</span
              >
            {/if}
          </span>
        </span>
        <span class="title-actions">
          {#if givenUpIds.length > 0}
            <button type="button" class="btn btn-compact" onclick={() => retry(givenUpIds)}>
              <Icon name="retry" />{t("queue.retryAll", { count: givenUpIds.length })}
            </button>
          {/if}
          {#if !composeOpen}
            <button
              type="button"
              class="btn btn-primary btn-compact"
              onclick={() => (composeOpen = true)}
            >
              <Icon name="send" />{t("queue.compose.open")}
            </button>
          {/if}
        </span>
      </h2>

      {#if messageIds.length === 0}
        <div class="empty">
          <p>{t("queue.list.empty")}</p>
          {#if availability !== "ok"}
            <p class="msg"><Icon name="radio" />{t("queue.list.noHub")}</p>
          {:else if radioState !== null && !radioState.connected}
            <p class="msg"><Icon name="radio" />{t("queue.list.noRadio")}</p>
          {/if}
        </div>
      {:else}
        <div class="table-box">
          <table class="table">
            <thead>
              <tr>
                <th scope="col">{t("queue.item.label")}</th>
                <th scope="col">{t("journal.entries.text")}</th>
                <th scope="col">{t("journal.timeline.status")}</th>
                <th scope="col" class="num">{t("queue.item.attempt")}</th>
                <th scope="col" class="num">{t("queue.item.next")}</th>
                <th scope="col"
                  ><span class="visually-hidden">{t("journal.timeline.actions")}</span></th
                >
              </tr>
            </thead>
            {#each batches as batch (batch.id)}
              <tbody data-batch-id={batch.id}>
                <tr>
                  <th scope="rowgroup" colspan="6">{batchTitle(batch)}</th>
                </tr>
                {#each batch.messageIds as id (id)}
                  {@const message = messages.get(id)}
                  {@const row = rowState(id)}
                  {@const look = queueRowChip(row.status)}
                  {@const refusal = errors[id]}
                  <tr data-message-id={id} data-status={row.status ?? "inflight"}>
                    <td class="label">{labels.get(message?.counterpartyId ?? "") ?? ""}</td>
                    <td class="text">{message?.text ?? ""}</td>
                    <td class="state">
                      <span
                        class="chip {chipClass(look.tint)}"
                        data-shape={queueRowShape(row.status)}
                      >
                        <SlotSymbol shape={queueRowShape(row.status)} />{row.text}
                      </span>
                      {#if refusal !== undefined}
                        <span class="field-error"><Icon name="warning" />{refusal}</span>
                      {/if}
                    </td>
                    <td class="num">{attemptText(id)}</td>
                    <td class="num">{earliestText(id)}</td>
                    <td class="actions">
                      {#if waiting.includes(id)}
                        <button
                          type="button"
                          class="btn btn-quiet btn-compact"
                          title={t("queue.item.cancelHelp")}
                          onclick={() => takeOut(id)}
                          data-queue-cancel
                        >
                          <Icon name="close" />{t("queue.item.cancel")}
                        </button>
                      {:else if canRetry(id, row.status)}
                        <button
                          type="button"
                          class="btn btn-quiet btn-compact"
                          onclick={() => retry([id])}
                        >
                          <Icon name="retry" />{t("send.retry")}
                        </button>
                      {/if}
                    </td>
                  </tr>
                {/each}
              </tbody>
            {/each}
          </table>
        </div>
      {/if}
    </section>
  </div>
{/if}

<style>
  /* Layout only: the column is as tall as the viewport leaves under the bar and the
     gutters, the compose card keeps its size and the queue's table scrolls in the rest;
     under 60 rem the page scrolls and the table is capped. */
  .layout {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    height: calc(100vh - 3.5rem - 2 * var(--s-5));
    min-height: 24rem;
  }

  .compose-card {
    flex: none;
  }

  .queue-card {
    display: flex;
    flex-direction: column;
    flex: 1 1 auto;
    min-height: 0;
  }

  .queue-card .table-box {
    flex: 1 1 auto;
  }

  .card-title {
    flex-wrap: wrap;
    align-items: center;
  }

  .title-line,
  .title-actions,
  .progress {
    display: inline-flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--s-2) var(--s-3);
  }

  .title-line {
    min-width: 0;
  }

  .progress {
    gap: var(--s-1) var(--s-2);
  }

  .text {
    overflow-wrap: anywhere;
  }

  .state {
    white-space: nowrap;
  }

  .state .field-error {
    white-space: normal;
  }

  .actions {
    width: 1px;
    white-space: nowrap;
  }

  .msg {
    margin: 0;
  }

  @media (max-width: 60rem) {
    .layout {
      height: auto;
    }

    .queue-card .table-box {
      max-height: 60vh;
    }
  }
</style>
