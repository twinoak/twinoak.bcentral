<script lang="ts">
  // The kit label (P4-10): the A6 card for the kit — the association, the staff wifi and its
  // passphrase, the box's address, the setup password, the staff and admin passwords, and the
  // one rule: the box must have been online within 60 days. A `.doc` on the components with
  // the label's own size class (`.doc-label`, components.css: A6 on paper); a secret the app
  // does not know here is a blank line to fill in by hand. Monospaced secrets, so an l and a 1
  // are told apart.
  import { t } from "../i18n/index.svelte.ts";
  import { labelLines, ONLINE_WITHIN_DAYS, type KitLabel } from "../lib/kitLabel.svelte.ts";

  interface Props {
    label: KitLabel;
  }
  const { label }: Props = $props();

  const lines = $derived(labelLines(label));
</script>

<article class="doc doc-label" data-kit-label>
  <header class="doc-head">
    <h1>{t("box.label.title")}</h1>
    <p class="doc-meta">{t("box.label.intro")}</p>
  </header>
  <dl class="dl label-lines">
    {#each lines as line (line.key)}
      <dt>{t(`box.label.${line.key}`)}</dt>
      <dd>
        {#if line.value === null}
          <span class="label-blank" data-label-blank={line.key} aria-label={t("box.label.blank")}
          ></span>
        {:else}
          <code data-label-value={line.key}>{line.value}</code>
        {/if}
      </dd>
    {/each}
  </dl>
  <p class="msg msg-warn doc-rule">
    {t("box.label.onlineWithin", { days: ONLINE_WITHIN_DAYS })}
  </p>
  <p class="doc-meta">{t("box.label.setupHelp")}</p>
</article>

<style>
  /* Layout only: the label's lines in two columns, a blank line where a value is missing. */
  .label-lines {
    grid-template-columns: max-content minmax(0, 1fr);
    margin: 0 0 var(--s-4);
  }

  .doc-rule {
    margin: 0 0 var(--s-3);
  }
</style>
