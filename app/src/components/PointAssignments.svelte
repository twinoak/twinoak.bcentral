<script lang="ts">
  // Who is on a point (P4-14): the contacts assigned to it as chips, each with ✕ to release,
  // and Assign, which opens a one-line form — a select over the register (every contact not
  // yet on the point, by label) and the button — under the chips. Both write an `assignment`
  // entry (store/assignments.ts); nothing is stored on the point or the contact, and an
  // incoming message from an assigned radio is tagged with the point by the hub from then on.
  // A closed point keeps its chips (who was on it) and their ✕ (a radio moves on), but takes
  // no new assignment. Shown on the Points card, in the origin row's open area and on the
  // handover's points list; the board shows the chips alone. The look is components.css's
  // `.chip` / `.chip-remove` / `.row-form`; this file lays nothing out of its own.
  import { t } from "../i18n/index.svelte.ts";
  import type { PointView } from "../store/journalView.ts";
  import type { JournalEntry, RegisterEntry } from "../store/types.ts";
  import Icon from "./Icon.svelte";

  interface Props {
    point: PointView;
    // The contacts assigned now, oldest assignment first (store/assignments.ts
    // assignedContacts), resolved to register entries by the parent.
    assigned: readonly RegisterEntry[];
    // The register, sorted as the parent shows it: what Assign offers.
    register: readonly RegisterEntry[];
    // Logged out (P4-06): the chips, nothing to click.
    readOnly?: boolean;
    onassign: (point: JournalEntry, registerEntryId: string) => Promise<void>;
    onrelease: (point: JournalEntry, registerEntryId: string) => Promise<void>;
  }
  let { point, assigned, register, readOnly = false, onassign, onrelease }: Props = $props();

  let picking = $state(false);
  let choice = $state("");
  let busy = $state(false);
  let error: string | null = $state(null);

  const assignedIds = $derived(new Set(assigned.map((entry) => entry.id)));
  const candidates = $derived(register.filter((entry) => !assignedIds.has(entry.id)));
  const canAssign = $derived(!readOnly && point.state === "open");
  const selectId = $derived(`assign-${point.point.id}`);

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  function startPick() {
    picking = true;
    choice = "";
    error = null;
  }

  function cancelPick() {
    picking = false;
    choice = "";
    error = null;
  }

  // One write; a refused one stays as the row's error.
  async function write(action: () => Promise<void>): Promise<boolean> {
    if (busy) {
      return false;
    }
    busy = true;
    error = null;
    try {
      await action();
      return true;
    } catch (failure) {
      error = t("journal.assign.failed", { error: describe(failure) });
      return false;
    } finally {
      busy = false;
    }
  }

  async function assign(event: SubmitEvent) {
    event.preventDefault();
    if (choice === "") {
      return;
    }
    const registerEntryId = choice;
    if (await write(() => onassign(point.point, registerEntryId))) {
      picking = false;
      choice = "";
    }
  }

  async function release(entry: RegisterEntry) {
    await write(() => onrelease(point.point, entry.id));
  }
</script>

<div class="row-chips" data-assignments={point.point.id} title={t("journal.assign.help")}>
  <span class="row-meta">{t("journal.assign.title")}</span>
  {#if assigned.length === 0}
    <span class="row-meta" data-assigned-none>{t("journal.assign.none")}</span>
  {/if}
  {#each assigned as entry (entry.id)}
    <span class="chip" data-assigned={entry.id}>
      {entry.label}
      {#if !readOnly}
        <button
          type="button"
          class="chip-remove"
          aria-label={t("journal.assign.release", { label: entry.label })}
          title={t("journal.assign.release", { label: entry.label })}
          disabled={busy}
          onclick={() => release(entry)}
        >
          <Icon name="close" />
        </button>
      {/if}
    </span>
  {/each}
  {#if canAssign && !picking}
    <button
      type="button"
      class="btn btn-quiet btn-compact"
      data-assign
      disabled={busy || candidates.length === 0}
      onclick={startPick}
    >
      {t("journal.assign.action")}
    </button>
  {/if}
</div>
{#if canAssign && picking}
  <form class="row-form no-print" data-assign-form onsubmit={assign}>
    <div class="field">
      <label class="visually-hidden" for={selectId}>{t("journal.assign.pick")}</label>
      <select id={selectId} bind:value={choice} disabled={busy}>
        <option value="">{t("journal.assign.pick")}</option>
        {#each candidates as entry (entry.id)}
          <option value={entry.id}>{entry.label}</option>
        {/each}
      </select>
    </div>
    <button type="submit" class="btn btn-primary" disabled={busy || choice === ""}>
      {t("journal.assign.action")}
    </button>
    <button type="button" class="btn" onclick={cancelPick}>{t("journal.action.cancel")}</button>
  </form>
{/if}
{#if error}
  <p class="field-error row-chips" role="alert"><Icon name="warning" />{error}</p>
{/if}
