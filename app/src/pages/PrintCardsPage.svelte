<script lang="ts">
  // The two printable cards (P5-12, `#/box/cards`; they replace P4-10's kit label): the kit
  // card and the admin card as the wizard filled them in — or, from Settings → Box, with the
  // SSID and the address and blanks for the secrets the app no longer knows — under a no-print
  // toolbar with Print and the way back. Each card is its own A6 sheet on paper: the kit card
  // goes into the kit, the admin card somewhere else. The same page in setup mode (from the
  // wizard's "print the cards") and in operational mode.
  import { t } from "../i18n/index.svelte.ts";
  import { cardDate, cards, emptyCards } from "../lib/cards.svelte.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import { auth } from "../sync/index.ts";
  import Icon from "../components/Icon.svelte";
  import PrintedCard from "../components/PrintedCard.svelte";

  const card = $derived(cards() ?? emptyCards(cardDate(Date.now())));
  const backRoute = $derived(auth.phase() === "setup" ? "portal" : "box");

  function print() {
    const title = document.title;
    document.title = t("box.cards.pageTitle");
    try {
      window.print();
    } finally {
      document.title = title;
    }
    showToast(t("box.cards.printed"));
  }
</script>

<div class="toolbar controls no-print">
  <a class="btn" href={hashFor(backRoute)}>{t("box.cards.back")}</a>
  <span class="toolbar-end"></span>
  <button type="button" class="btn btn-primary" onclick={print}>
    <Icon name="print" />{t("print.print")}
  </button>
</div>

<p class="msg no-print" role="note">{t("box.cards.twoCards")}</p>
{#if cards() === null}
  <p class="msg msg-warn no-print" role="status">
    <Icon name="warning" />{t("box.cards.noSecrets")}
  </p>
{:else if card.backupKey !== null}
  <p class="msg msg-warn no-print" role="status" data-cards-once>
    <Icon name="warning" />{t("box.cards.shownOnce")}
  </p>
{/if}

<div class="sheets">
  <PrintedCard kind="kit" {card} />
  <PrintedCard kind="admin" {card} />
</div>

<style>
  /* Layout only: the toolbar's controls on one line above the sheets; the two cards side by
     side on a wide screen, each on its own page on paper. */
  .controls {
    align-items: center;
    margin-bottom: var(--s-4);
  }

  .msg {
    margin: 0 0 var(--s-4);
  }

  .sheets {
    display: flex;
    flex-wrap: wrap;
    gap: var(--s-5);
    align-items: flex-start;
  }

  @media print {
    .sheets {
      display: block;
    }

    .sheets > :global(*) {
      break-after: page;
    }
  }
</style>
