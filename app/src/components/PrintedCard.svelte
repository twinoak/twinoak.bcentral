<script lang="ts">
  // One of the two printed cards (P5-12, lib/cards.svelte.ts): the kit card for the staff — the
  // staff wifi and its passphrase, the box's address, the staff password, and the one rule: the
  // box must have been online within 60 days — or the admin card, kept apart from the kit — the
  // admin password, the setup passphrase and the backup key, as a QR code and as text. A `.doc`
  // in the A6 size class (`.doc-a6`, components.css: A6 on paper), dated; a secret the app does
  // not know here is a blank line to fill in by hand. Monospaced secrets, so an l and a 1 are
  // told apart.
  import { t } from "../i18n/index.svelte.ts";
  import {
    CARD_RULES,
    cardLines,
    ONLINE_WITHIN_DAYS,
    wifiQrText,
    type CardKind,
    type Cards,
  } from "../lib/cards.svelte.ts";
  import { qrCode } from "../lib/qr.ts";

  interface Props {
    kind: CardKind;
    card: Cards;
  }
  const { kind, card }: Props = $props();

  const lines = $derived(cardLines(kind, card));
  // The admin card's QR code is the backup key (a phone's camera reads it where typing 74
  // characters would not do); the kit card's is the staff wifi, which a camera joins from.
  const qrText = $derived(kind === "admin" ? card.backupKey : wifiQrText(card));
  const qr = $derived(qrText === null ? null : qrCode(qrText));
  // Four modules of quiet zone on every side, as the standard asks. The code is black on
  // white whatever the theme: a reader wants dark modules on a light ground, on screen too.
  const quiet = 4;
</script>

<article class="doc doc-a6" data-printed-card={kind}>
  <header class="doc-head">
    <h1>{t(`box.cards.${kind}.title`)}</h1>
    <p class="doc-meta">{t(`box.cards.${kind}.intro`)}</p>
    <p class="doc-meta" data-card-date>{t("box.cards.printedOn", { date: card.printedOn })}</p>
  </header>
  <dl class="dl card-lines">
    {#each lines as line (line.key)}
      <dt>{t(`box.cards.${line.key}`)}</dt>
      <dd>
        {#if line.value === null}
          <span class="doc-blank" data-card-blank={line.key} aria-label={t("box.cards.blank")}
          ></span>
        {:else}
          <code data-card-value={line.key}>{line.value}</code>
        {/if}
      </dd>
    {/each}
  </dl>
  {#if qr !== null}
    <svg
      class="card-qr"
      viewBox={`${String(-quiet)} ${String(-quiet)} ${String(qr.size + 2 * quiet)} ${String(qr.size + 2 * quiet)}`}
      role="img"
      aria-label={t(kind === "admin" ? "box.cards.backupKeyQr" : "box.cards.wifiQr")}
      shape-rendering="crispEdges"
      data-card-qr
    >
      <rect
        x={-quiet}
        y={-quiet}
        width={qr.size + 2 * quiet}
        height={qr.size + 2 * quiet}
        fill="white"
      />
      <path d={qr.path} fill="black" />
    </svg>
  {/if}
  {#each CARD_RULES[kind] as rule, index (rule)}
    <p class={index === 0 ? "msg msg-warn doc-rule" : "doc-meta doc-rule"} data-card-rule={rule}>
      {t(`box.cards.${kind}.${rule}`, { days: ONLINE_WITHIN_DAYS })}
    </p>
  {/each}
</article>

<style>
  /* Layout only: the card's lines in two columns, a blank line where a value is missing, the
     QR code at a size a phone reads from a hand's distance. */
  .card-lines {
    grid-template-columns: max-content minmax(0, 1fr);
    margin: 0 0 var(--s-4);
  }

  .card-qr {
    display: block;
    width: 32mm;
    height: 32mm;
    margin: 0 0 var(--s-4);
  }

  .doc-rule {
    margin: 0 0 var(--s-2);
  }
</style>
