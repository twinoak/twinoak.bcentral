<script lang="ts">
  // The printable kit label (P4-10, `#/box/label`): the label the wizard filled in — or, from
  // Settings → Box, one with the SSID and the address and blanks for the secrets the app no
  // longer knows — under a no-print toolbar with Print and the way back. The same page in setup
  // mode (from the wizard's "print this") and in operational mode.
  import { t } from "../i18n/index.svelte.ts";
  import { emptyKitLabel, kitLabel } from "../lib/kitLabel.svelte.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import { auth } from "../sync/index.ts";
  import Icon from "../components/Icon.svelte";
  import KitLabel from "../components/KitLabel.svelte";

  const label = $derived(kitLabel() ?? emptyKitLabel());
  const backRoute = $derived(auth.phase() === "setup" ? "portal" : "box");

  function print() {
    const title = document.title;
    document.title = t("box.label.pageTitle");
    try {
      window.print();
    } finally {
      document.title = title;
    }
    showToast(t("box.label.printed"));
  }
</script>

<div class="toolbar controls no-print">
  <a class="btn" href={hashFor(backRoute)}>{t("box.label.back")}</a>
  <span class="toolbar-end"></span>
  <button type="button" class="btn btn-primary" onclick={print}>
    <Icon name="print" />{t("print.print")}
  </button>
</div>

{#if kitLabel() === null}
  <p class="msg msg-warn no-print" role="status">
    <Icon name="warning" />{t("box.label.noSecrets")}
  </p>
{/if}

<KitLabel {label} />

<style>
  /* Layout only: the toolbar's controls on one line above the sheet. */
  .controls {
    align-items: center;
    margin-bottom: var(--s-4);
  }

  .msg {
    margin: 0 0 var(--s-4);
  }
</style>
