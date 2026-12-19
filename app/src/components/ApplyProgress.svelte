<script lang="ts">
  // The apply's progress (P4-10): the phases the wizard or a Settings → Box card goes through
  // — saving, applying, pairing — as one line, then the agent's per-item result
  // (contract ApplyResult): applied, unchanged, failed with the agent's reason, needs reboot;
  // each item a row with a chip whose tint is the outcome's pair (ok / neutral / danger /
  // warn) and the word beside it, so the state is never colour alone.
  import { t } from "../i18n/index.svelte.ts";
  import type { ApplyPhase } from "../lib/wizard.svelte.ts";
  import type { ApplyItem, ApplyResult } from "../sync/boxTypes.ts";
  import Icon from "./Icon.svelte";

  interface Props {
    phase: ApplyPhase;
    result: ApplyResult | null;
    // The refusal's sentence when the apply failed, or null.
    error: string | null;
  }
  const { phase, result, error }: Props = $props();

  // The chip class and icon per outcome (lib/journalRows.ts's pairs; the words carry the state).
  function chipClass(item: ApplyItem): string {
    switch (item.result) {
      case "applied":
        return "chip chip-ok";
      case "failed":
        return "chip chip-danger";
      case "needs_reboot":
        return "chip chip-warn";
      default:
        return "chip";
    }
  }

  // `reconnecting` (P5-35): the apply's answer was lost while the box's wifi restarted.
  const running = $derived(
    phase === "saving" || phase === "applying" || phase === "reconnecting" || phase === "pairing",
  );
</script>

<div class="apply" data-apply-phase={phase}>
  {#if running}
    <p class="msg" role="status"><Icon name="update" />{t(`box.apply.phase.${phase}`)}</p>
  {:else if phase === "failed" && error !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}
  {#if result !== null}
    <ol class="items" data-apply-items>
      {#each result.items as item (item.item)}
        <li class="item" data-apply-item={item.item} data-apply-result={item.result}>
          <span class="name">{t(`box.apply.item.${item.item}`)}</span>
          <span class={chipClass(item)}>
            {#if item.result === "applied"}
              <Icon name="check" />
            {:else if item.result === "failed"}
              <Icon name="close" />
            {:else if item.result === "needs_reboot"}
              <Icon name="retry" />
            {/if}
            {t(`box.apply.result.${item.result}`)}
          </span>
          {#if item.reason !== null && item.reason !== ""}
            <span class="row-meta reason">{item.reason}</span>
          {/if}
        </li>
      {/each}
    </ol>
    {#if result.needsReboot}
      <p class="msg msg-warn" role="status"><Icon name="warning" />{t("box.apply.needsReboot")}</p>
    {/if}
  {/if}
</div>

<style>
  /* Layout only. */
  .apply {
    display: flex;
    flex-direction: column;
    gap: var(--s-2);
  }

  .items {
    display: flex;
    flex-direction: column;
    gap: var(--s-1);
    margin: 0;
    padding: 0;
    list-style: none;
  }

  .item {
    display: grid;
    grid-template-columns: 11rem max-content minmax(0, 1fr);
    gap: var(--s-3);
    align-items: center;
  }

  .reason {
    overflow-wrap: anywhere;
  }

  .msg {
    margin: 0;
  }
</style>
