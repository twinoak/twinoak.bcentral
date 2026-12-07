<script lang="ts">
  // Undelivered messages (P0-07's open items; renamed in P4-00 with text protocol v2): per
  // register entry, every radio message not yet at the recipient's radio — pending, sent with
  // the receipt still out, or given up, the given-up ones flagged (a message by phone,
  // courier or verbal has no status and is never here, P3-07). Oldest first: the groups in
  // the order of their oldest item and the items within a group oldest first, as
  // undeliveredItems() hands them over, so the one that has waited longest is on top. A
  // card with the count in its title (P2-03); each group a row list in 14 / 16 px, each row
  // a button that scrolls the timeline to the message. The text is the message's current
  // one (its latest correction's when corrected, P3-02), and the status is the journal's two
  // slots (P3-03, StatusSlots.svelte), packed: the card is 320 px wide and the slots'
  // tooltips say what the journal's header labels say. While the send queue is paused for
  // lack of a radio, one help line under the title says how many of these items wait in it
  // and that a message can be given up by hand from its row (P3-08). A delivered message
  // leaves the card: whether it was acted on is a point's business.
  import { t, language } from "../i18n/index.svelte.ts";
  import type { UndeliveredItem } from "../store/journalView.ts";
  import StatusSlots from "./StatusSlots.svelte";

  interface Props {
    groups: ReadonlyMap<string, UndeliveredItem[]>;
    labels: ReadonlyMap<string, string>;
    // How many of the items wait in the paused send queue; 0 while the queue is not paused.
    pausedCount?: number;
    onselect: (entryId: string) => void;
  }
  let { groups, labels, pausedCount = 0, onselect }: Props = $props();

  const sortedGroups = $derived(
    [...groups.entries()].map(([counterpartyId, items]) => ({
      counterpartyId,
      label: labels.get(counterpartyId) ?? "",
      items,
    })),
  );
  const count = $derived(sortedGroups.reduce((n, group) => n + group.items.length, 0));

  function formatTime(timestamp: string): string {
    return new Date(timestamp).toLocaleTimeString(language(), { timeStyle: "short" });
  }
</script>

<section class="card" aria-labelledby="undelivered-heading" data-undelivered>
  <h2 id="undelivered-heading" class="card-title">
    {t("journal.undelivered.title")}
    <span class="count">{count}</span>
  </h2>
  {#if pausedCount > 0}
    <p class="msg msg-warn help" role="status" data-paused={pausedCount}>
      {t("journal.undelivered.paused", { n: pausedCount })}
    </p>
  {/if}
  {#if sortedGroups.length === 0}
    <p class="msg">{t("journal.undelivered.empty")}</p>
  {:else}
    {#each sortedGroups as group (group.counterpartyId)}
      <h3>{group.label}</h3>
      <ol class="rows rows-3">
        {#each group.items as item (item.message.id)}
          <li data-status={item.status}>
            <button type="button" class="row-button" onclick={() => onselect(item.message.id)}>
              <span class="row-time">{formatTime(item.message.timestamp)}</span>
              <span class="row-body text">{item.text}</span>
              <StatusSlots strip={item.strip} />
            </button>
          </li>
        {/each}
      </ol>
    {/each}
  {/if}
</section>

<style>
  /* Layout only. */
  h3 {
    margin: var(--s-3) 0 var(--s-1);
  }

  .text {
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }

  .msg {
    margin: 0;
  }

  .help {
    margin-bottom: var(--s-2);
  }
</style>
