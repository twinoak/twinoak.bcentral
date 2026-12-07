<script lang="ts">
  // Points (P3-05): the staff's to-do list, in the journal's side column above Open items.
  // A card titled "Points (n open)" with a row per open point — the title, its age, the line
  // it was opened from (who and when) — oldest first, so the one that has waited longest is
  // on top; a click on a point scrolls the timeline to its origin row and opens it (the
  // parent's jump); under the row its assignments (P4-14, PointAssignments.svelte: who is on
  // the point as chips with ✕, and Assign) and the action line: "Show only" turns the point
  // into the journal's filter (the parent's; aria-pressed while it is the one shown, and "All"
  // in the title clears it) and Close opens the reason field in place. "Show closed" lists the
  // closed points under the open ones, newest closed first, each with its reason and time;
  // a click jumps to the origin as well, and a closed point can be shown only too (its
  // history). Everything is derived from the entries on every reload (store/journalView.ts
  // pointsFor, store/assignments.ts); the card holds nothing but which row's close form is
  // open and whether the closed ones show. The look is components.css's `.rows` on `.rows-2`;
  // this file lays nothing out of its own.
  import { t } from "../i18n/index.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { DIRECTION_GLYPH } from "../lib/journalRows.ts";
  import { formatDateTime, formatShortTime } from "../lib/journalText.ts";
  import { closedPoints, openPoints, type PointView } from "../store/journalView.ts";
  import type { JournalEntry, RegisterEntry } from "../store/types.ts";
  import Icon from "./Icon.svelte";
  import PointAssignments from "./PointAssignments.svelte";

  interface Props {
    // Every point of the incident (journalView.ts pointsFor), oldest first.
    points: readonly PointView[];
    // Register entry id -> label, for the origin line.
    labels: ReadonlyMap<string, string>;
    // The register, sorted as the page shows it: what Assign offers.
    register: readonly RegisterEntry[];
    // Point id -> the contacts assigned to it now (store/assignments.ts assignmentsByPoint,
    // resolved to register entries).
    assignments: ReadonlyMap<string, readonly RegisterEntry[]>;
    // The point the journal is filtered to (lib/pointFilter.svelte.ts), or null for All.
    filter: string | null;
    // Show only this point, or null for All.
    onfilter: (point: PointView | null) => void;
    // A click on a point: the parent scrolls to the origin entry and opens its row.
    onselect: (entryId: string) => void;
    // Close with the reason typed on the row.
    onclose: (point: JournalEntry, reason: string) => Promise<void>;
    onassign: (point: JournalEntry, registerEntryId: string) => Promise<void>;
    onrelease: (point: JournalEntry, registerEntryId: string) => Promise<void>;
    readOnly?: boolean;
  }
  let {
    points,
    labels,
    register,
    assignments,
    filter,
    onfilter,
    onselect,
    onclose,
    onassign,
    onrelease,
    readOnly = false,
  }: Props = $props();

  let showClosed = $state(false);
  // The point whose close form is open, and the reason typed in it.
  let closing: string | null = $state(null);
  let reason = $state("");
  let error: string | null = $state(null);
  let busy = $state(false);
  // Ticks once a second: the ages move without a reload.
  let nowMs = $state(Date.now());

  const open = $derived(openPoints(points));
  const closed = $derived(closedPoints(points));

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  function age(timestamp: string): string {
    return formatElapsed(nowMs - Date.parse(timestamp));
  }

  // The line the point was opened from: "← Hans · 19.43" for an incoming message, "→ Hans ·
  // 19.00" for an outgoing one, "Thomas · 19.06" for a note; empty when the origin is not
  // in the list.
  function originText(view: PointView): string {
    const origin = view.origin;
    if (origin === undefined) {
      return "";
    }
    const time = formatShortTime(origin.timestamp);
    if (origin.type === "message_in" || origin.type === "message_out") {
      const glyph = DIRECTION_GLYPH[origin.type === "message_in" ? "in" : "out"];
      return `${glyph} ${labels.get(origin.counterpartyId ?? "") ?? ""} · ${time}`;
    }
    return `${origin.operator} · ${time}`;
  }

  function assignedTo(view: PointView): readonly RegisterEntry[] {
    return assignments.get(view.point.id) ?? [];
  }

  function jump(view: PointView) {
    if (view.point.refersTo !== undefined) {
      onselect(view.point.refersTo);
    }
  }

  // Show only: the point becomes the filter; pressed again, All.
  function toggleFilter(view: PointView) {
    onfilter(filter === view.point.id ? null : view);
  }

  function startClose(view: PointView) {
    closing = view.point.id;
    reason = "";
    error = null;
  }

  function cancelClose() {
    closing = null;
    reason = "";
    error = null;
  }

  async function close(view: PointView, event: SubmitEvent) {
    event.preventDefault();
    if (busy || reason.trim() === "") {
      return;
    }
    busy = true;
    error = null;
    try {
      await onclose(view.point, reason);
      closing = null;
      reason = "";
    } catch (failure) {
      error = t("journal.point.failed", { error: describe(failure) });
    } finally {
      busy = false;
    }
  }
</script>

<!-- The filter toggle of a row: pressed while the point is the one shown. -->
{#snippet filterButton(view: PointView)}
  <button
    type="button"
    class="btn btn-quiet"
    data-point-filter={view.point.id}
    aria-pressed={filter === view.point.id}
    title={t("journal.points.filterHelp")}
    onclick={() => toggleFilter(view)}
  >
    {filter === view.point.id ? t("journal.points.all") : t("journal.points.filter")}
  </button>
{/snippet}

<section class="card" aria-labelledby="points-heading" data-points>
  <h2 id="points-heading" class="card-title" title={t("journal.points.help")}>
    <span class="title-text"
      >{t("journal.points.title")}
      <span class="count">({t("journal.points.openCount", { n: open.length })})</span></span
    >
    <span class="card-actions">
      {#if filter !== null}
        <button
          type="button"
          class="btn btn-quiet btn-compact"
          data-points-all
          onclick={() => onfilter(null)}
        >
          {t("journal.points.all")}
        </button>
      {/if}
      <button
        type="button"
        class="btn btn-quiet btn-compact"
        aria-pressed={showClosed}
        onclick={() => (showClosed = !showClosed)}
      >
        {showClosed ? t("journal.points.hideClosed") : t("journal.points.showClosed")}
      </button>
    </span>
  </h2>
  {#if open.length === 0}
    <p class="msg">{t("journal.points.empty")}</p>
  {:else}
    <ol class="rows rows-2">
      {#each open as view (view.point.id)}
        <li
          data-point-id={view.point.id}
          data-state="open"
          data-filtered={filter === view.point.id ? "true" : undefined}
        >
          <button
            type="button"
            class="row-button"
            title={view.origin?.text ?? ""}
            onclick={() => jump(view)}
          >
            <span class="row-body text">{view.title}</span>
            <span class="row-time" title={formatDateTime(view.openedAt)}>{age(view.openedAt)}</span>
            <span class="row-meta">{originText(view)}</span>
          </button>
          <PointAssignments
            point={view}
            assigned={assignedTo(view)}
            {register}
            {readOnly}
            {onassign}
            {onrelease}
          />
          {#if closing === view.point.id}
            <form class="row-form no-print" onsubmit={(event) => close(view, event)}>
              <div class="field">
                <input
                  type="text"
                  placeholder={t("journal.manual.reason")}
                  aria-label={t("journal.manual.reason")}
                  bind:value={reason}
                />
              </div>
              <button type="submit" class="btn btn-primary" disabled={busy || reason.trim() === ""}>
                {t("journal.points.close")}
              </button>
              <button type="button" class="btn" onclick={cancelClose}>
                {t("journal.action.cancel")}
              </button>
              {#if error}
                <span class="field-error" role="alert"><Icon name="warning" />{error}</span>
              {/if}
            </form>
          {:else}
            <span class="row-actions no-print">
              {@render filterButton(view)}
              {#if !readOnly}
                <button
                  type="button"
                  class="btn btn-quiet"
                  disabled={busy}
                  onclick={() => startClose(view)}
                >
                  <Icon name="check" />{t("journal.points.close")}
                </button>
              {/if}
            </span>
          {/if}
        </li>
      {/each}
    </ol>
  {/if}
  {#if showClosed}
    <h3>{t("journal.points.closedTitle")}</h3>
    {#if closed.length === 0}
      <p class="msg">{t("journal.points.noneClosed")}</p>
    {:else}
      <ol class="rows rows-2" data-closed-points>
        {#each closed as view (view.point.id)}
          <li
            data-point-id={view.point.id}
            data-state="closed"
            data-filtered={filter === view.point.id ? "true" : undefined}
          >
            <button
              type="button"
              class="row-button"
              title={view.origin?.text ?? ""}
              onclick={() => jump(view)}
            >
              <span class="row-body text">{view.title}</span>
              <span class="row-time" title={formatDateTime(view.closedAt ?? view.point.timestamp)}
                >{formatShortTime(view.closedAt ?? view.point.timestamp)}</span
              >
              <span class="row-meta"
                >{t("journal.points.closedAt", {
                  time: formatShortTime(view.closedAt ?? view.point.timestamp),
                  operator: view.closedBy ?? view.point.operator,
                  reason: view.reason ?? "",
                })}</span
              >
            </button>
            {#if assignedTo(view).length > 0}
              <PointAssignments
                point={view}
                assigned={assignedTo(view)}
                {register}
                {readOnly}
                {onassign}
                {onrelease}
              />
            {/if}
            <span class="row-actions no-print">
              {@render filterButton(view)}
            </span>
          </li>
        {/each}
      </ol>
    {/if}
  {/if}
</section>

<style>
  /* Layout only. */
  h3 {
    margin: var(--s-3) 0 var(--s-1);
  }

  /* In the 320 px column the title and its buttons do not fit one line: the buttons move to
     a second one together, and neither breaks inside itself (P5-03). */
  .card-title {
    flex-wrap: wrap;
  }

  .title-text,
  .card-actions {
    white-space: nowrap;
  }

  .card-actions {
    display: inline-flex;
    gap: var(--s-1);
  }

  .text {
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }

  .msg {
    margin: 0;
  }
</style>
