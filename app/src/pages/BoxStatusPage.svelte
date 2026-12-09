<script lang="ts">
  // The box status page, "Boksens tilstand" (P4-10, `#/box/status`): everything the agent
  // knows, in ten cards — network, power, time, storage, backup (P5-12), system, display (P5-20),
  // radio, certificate, peers
  // — live over the `box` event, each value with its unit and each card with its time of
  // measurement; a block the agent did not report says "not fitted", never an error. Copy on
  // every card puts the block as text on the clipboard for a support message; Download status
  // saves the raw JSON; "Test internet" reaches the internet hub's /healthz. The words and the
  // rows are lib/boxStatus.ts's; the power card draws the 24-hour sparkline from the samples
  // the agent lists or, failing that, the ones this browser has seen. First under Settings →
  // Box, and where the uplink chip's popover leads.
  import { onMount, untrack } from "svelte";
  import { t } from "../i18n/index.svelte.ts";
  import {
    blockText,
    formatAt,
    powerHistory,
    sparklinePath,
    statusBlocks,
    type StatusBlock,
  } from "../lib/boxStatus.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import type { JournalVerification, PowerSample } from "../sync/boxTypes.ts";
  import { auth, boxErrorText, boxPortal, sync } from "../sync/index.ts";
  import Icon from "../components/Icon.svelte";

  const SPARK_W = 240;
  const SPARK_H = 48;

  let nowMs = $state(Date.now());
  let history: PowerSample[] = $state.raw([]);
  let probing = $state(false);
  let probeResult: boolean | null = $state(null);
  let copyError: string | null = $state(null);
  // "Verify journal" (P4-16): the box checks every entry's signature; the report is shown as
  // one line, the devices, and the entries that do not verify. The box keeps its last report
  // (P5-10): the page shows that one with its time and the button runs a new check.
  let verifying = $state(false);
  let verification: JournalVerification | null = $state.raw(null);
  let verifyError: string | null = $state(null);

  const status = $derived(boxPortal.status());
  const blocks = $derived(statusBlocks(status));
  const path = $derived(sparklinePath(history, nowMs, SPARK_W, SPARK_H));
  // The internet hub to test against: the first one the hub announces (a paired peer).
  const internetHub = $derived(
    auth.announcedHubs().find((hub) => hub.role === "internet")?.url ??
      status?.peers?.find((peer) => peer.role === "internet")?.url ??
      null,
  );

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  // Every status the stream brings adds its reading to the sparkline's samples (the samples
  // themselves are read untracked, or the effect would re-run on its own write).
  $effect(() => {
    boxPortal.revision();
    const current = boxPortal.status();
    history = powerHistory(
      untrack(() => history),
      current,
      Date.now(),
    );
  });

  onMount(() => {
    void boxPortal.refreshStatus();
    // The report the box kept from its last check (P5-10), with its time: opening the page
    // runs nothing. A box that has none, or a hub that does not answer, shows the button alone.
    void boxPortal
      .lastVerification()
      .then((kept) => {
        if (kept !== null && verification === null && !verifying) {
          verification = kept;
        }
      })
      .catch(() => undefined);
  });

  async function copy(block: StatusBlock) {
    copyError = null;
    try {
      await navigator.clipboard.writeText(blockText(block));
      showToast(t("box.status.copied"));
    } catch (failure) {
      copyError = t("box.status.copyFailed", {
        error: failure instanceof Error ? failure.message : String(failure),
      });
    }
  }

  function download() {
    if (status === null) {
      return;
    }
    const name = status.system?.hostname ?? sync.activeHub()?.name ?? "box";
    const stamp = status.at.replace(/[:.]/g, "-");
    const blob = new Blob([JSON.stringify(status, null, 2)], { type: "application/json" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = `box-status-${name}-${stamp}.json`;
    link.click();
    URL.revokeObjectURL(url);
    showToast(t("box.status.downloaded", { filename: link.download }));
  }

  async function testInternet() {
    if (internetHub === null) {
      return;
    }
    probing = true;
    try {
      probeResult = await boxPortal.probe(internetHub);
    } finally {
      probing = false;
    }
  }

  async function verifyJournal() {
    verifying = true;
    verifyError = null;
    try {
      verification = await boxPortal.verifyJournal();
    } catch (failure) {
      verification = null;
      verifyError = t("box.status.verify.error", { error: boxErrorText(failure) });
    } finally {
      verifying = false;
    }
  }
</script>

<h1 class="visually-hidden">{t("box.status.title")}</h1>

<div class="column">
  <div class="toolbar controls">
    <a class="btn" href={hashFor("box")}>{t("box.status.backToBox")}</a>
    <h2 class="heading">{t("box.status.title")}</h2>
    {#if status !== null}
      <span class="chip" role="status" data-status-at
        >{t("box.status.updatedAt", { time: formatAt(status.at) })}</span
      >
    {:else}
      <span class="chip chip-warn" role="status" data-status-at="none"
        >{t("box.status.noStatus")}</span
      >
    {/if}
    <span class="toolbar-end"></span>
    <button type="button" class="btn" disabled={status === null} onclick={download}>
      <Icon name="export" />{t("box.status.download")}
    </button>
  </div>

  {#if copyError !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{copyError}</p>
  {/if}

  <div class="grid">
    {#each blocks as block (block.id)}
      <section
        class="card block"
        aria-labelledby="block-{block.id}"
        data-status-block={block.id}
        data-fitted={block.fitted}
      >
        <h2 id="block-{block.id}" class="card-title">
          <span>{t(`box.status.block.${block.id}`)}</span>
          <span class="title-end">
            {#if !block.fitted}
              <span class="chip" data-not-fitted>{t("box.status.notFitted")}</span>
            {:else if block.at !== null}
              <span class="count">{formatAt(block.at)}</span>
            {/if}
            <button
              type="button"
              class="btn btn-compact"
              disabled={!block.fitted}
              onclick={() => copy(block)}
              aria-label={t("box.status.copyBlock", { block: t(`box.status.block.${block.id}`) })}
            >
              {t("box.status.copy")}
            </button>
          </span>
        </h2>
        {#if !block.fitted}
          <p class="msg">{t(`box.status.notFittedHelp.${block.id}`)}</p>
        {:else}
          {#if block.id === "power"}
            <!-- The 24-hour sparkline (docs/design: one series, 2 px line, no colour alone — the
                 rows beside it carry the numbers). -->
            <figure class="spark">
              <svg
                class="sparkline"
                viewBox="0 0 {SPARK_W} {SPARK_H}"
                width={SPARK_W}
                height={SPARK_H}
                role="img"
                aria-label={t("box.status.sparkline", { n: history.length })}
              >
                <line
                  class="sparkline-base"
                  x1="0"
                  y1={SPARK_H - 0.5}
                  x2={SPARK_W}
                  y2={SPARK_H - 0.5}
                />
                {#if path !== ""}
                  <path d={path} />
                {/if}
              </svg>
              <figcaption class="row-meta">
                {path === ""
                  ? t("box.status.sparklineEmpty")
                  : t("box.status.sparkline", { n: history.length })}
              </figcaption>
            </figure>
          {/if}
          {#if block.rows.length > 0}
            <dl class="dl">
              {#each block.rows as row (row.key)}
                <dt>{t(`box.status.row.${row.key}`)}</dt>
                <dd data-status-row={row.key} data-status-warn={row.warn === true}>
                  {#if row.warn === true}
                    <span class="msg msg-warn"><Icon name="warning" />{row.value}</span>
                  {:else}
                    {row.value}
                  {/if}
                </dd>
              {/each}
            </dl>
          {/if}
          {#each block.tables as table (table.key)}
            <h3>{t(`box.status.table.${table.key}`)}</h3>
            {#if table.rows.length === 0}
              <p class="msg">{t("box.status.tableEmpty")}</p>
            {:else}
              <div class="table-box">
                <table class="table">
                  <thead>
                    <tr>
                      {#each table.columns as column (column)}
                        <th scope="col">{t(`box.status.column.${column}`)}</th>
                      {/each}
                    </tr>
                  </thead>
                  <tbody>
                    {#each table.rows as cells, index (index)}
                      <tr>
                        {#each cells as cell, cellIndex (cellIndex)}
                          <td>{cell}</td>
                        {/each}
                      </tr>
                    {/each}
                  </tbody>
                </table>
              </div>
            {/if}
          {/each}
          {#if block.id === "network"}
            <div class="form-actions">
              <button
                type="button"
                class="btn"
                disabled={internetHub === null || probing}
                onclick={testInternet}
                data-test-internet
              >
                <Icon name="export" />{probing
                  ? t("box.status.testing")
                  : t("box.status.testInternet")}
              </button>
              {#if internetHub === null}
                <span class="field-help">{t("box.status.testInternetNoHub")}</span>
              {:else if probeResult === true}
                <span class="msg msg-ok" role="status"
                  ><Icon name="check" />{t("box.status.testInternetOk", { hub: internetHub })}</span
                >
              {:else if probeResult === false}
                <span class="msg msg-danger" role="status"
                  ><Icon name="warning" />{t("box.status.testInternetFailed", {
                    hub: internetHub,
                  })}</span
                >
              {/if}
            </div>
          {/if}
        {/if}
      </section>
    {/each}

    <!-- The journal's signatures (P4-16): one button, the verdict, the devices, what fails. -->
    <section class="card block" aria-labelledby="block-journal" data-journal-verification>
      <h2 id="block-journal" class="card-title">
        <span>{t("box.status.verify.title")}</span>
        {#if verification !== null}
          <span class="title-end">
            <span class="count">
              {t("box.status.verify.checkedAt", { time: formatAt(verification.at) })}
            </span>
          </span>
        {/if}
      </h2>
      <p class="msg">{t("box.status.verify.help")}</p>
      <div class="form-actions">
        <button
          type="button"
          class="btn"
          disabled={verifying}
          onclick={verifyJournal}
          data-verify-journal
        >
          <Icon name="check" />{verifying
            ? t("box.status.verify.running")
            : t("box.status.verify.action")}
        </button>
      </div>
      {#if verifyError !== null}
        <p class="msg msg-danger" role="alert"><Icon name="warning" />{verifyError}</p>
      {/if}
      {#if verification !== null}
        {#if verification.ok}
          <p class="msg msg-ok" role="status" data-verify-result="ok">
            <Icon name="check" />{t("box.status.verify.ok", { n: verification.entries })}
          </p>
        {:else}
          <p class="msg msg-danger" role="status" data-verify-result="failed">
            <Icon name="warning" />{t("box.status.verify.failed", {
              n: verification.entries,
              failed: verification.failed,
              unsigned: verification.unsigned,
              unknown: verification.unknownDevices,
            })}
          </p>
        {/if}
        {#if verification.signedByRevoked > 0}
          <p class="msg" role="status" data-verify-revoked={verification.signedByRevoked}>
            <Icon name="warning" />{t("box.status.verify.revoked", {
              n: verification.signedByRevoked,
            })}
          </p>
        {/if}
        <div class="table-box">
          <table class="table">
            <thead>
              <tr>
                <th scope="col">{t("box.status.column.device")}</th>
                <th scope="col">{t("box.status.column.role")}</th>
                <th scope="col">{t("box.status.column.entries")}</th>
                <th scope="col">{t("box.status.column.verified")}</th>
                <th scope="col">{t("box.status.column.failed")}</th>
                <th scope="col">{t("box.status.column.unsigned")}</th>
              </tr>
            </thead>
            <tbody>
              {#each verification.devices as device (device.deviceId)}
                <tr data-verify-device={device.deviceId}>
                  <td>{device.name}</td>
                  <td>{device.role}</td>
                  <td>{device.entries}</td>
                  <td>{device.verified}</td>
                  <td>{device.failed}</td>
                  <td>{device.unsigned}</td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
        {#if verification.failures.length > 0}
          <h3>{t("box.status.verify.failures")}</h3>
          <ul class="verify-list">
            {#each verification.failures as failure (failure.id)}
              <li data-verify-failure={failure.id}>
                {t("box.status.verify.failure", {
                  id: failure.id,
                  device: failure.deviceId,
                  seq: failure.deviceSeq,
                  reason: t(`box.status.verify.reason.${failure.reason}`),
                })}
              </li>
            {/each}
          </ul>
        {/if}
        {#if verification.gaps.length > 0}
          <h3>{t("box.status.verify.gaps")}</h3>
          <ul class="verify-list">
            {#each verification.gaps as gap (`${gap.deviceId}:${gap.afterSeq}`)}
              <li>
                {t("box.status.verify.gap", {
                  device: gap.deviceId,
                  after: gap.afterSeq,
                  before: gap.beforeSeq,
                })}
              </li>
            {/each}
          </ul>
        {/if}
      {/if}
    </section>
  </div>
</div>

<style>
  /* Layout only: the cards in two columns from 60 rem, one below. */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
  }

  .controls {
    align-items: center;
  }

  .heading {
    margin: 0;
  }

  .grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: var(--s-4);
  }

  @media (max-width: 60rem) {
    .grid {
      grid-template-columns: minmax(0, 1fr);
    }
  }

  /* The network card holds the two wide tables (interfaces, wifi clients): it spans both
     columns, so they fit inside it at 1280 px with no sideways scroll (P5-20). */
  .block[data-status-block="network"] {
    grid-column: 1 / -1;
  }

  .block {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .block .card-title {
    margin-bottom: 0;
  }

  .title-end {
    display: inline-flex;
    align-items: center;
    gap: var(--s-2);
  }

  .block h3 {
    margin: var(--s-2) 0 0;
  }

  .msg {
    margin: 0;
  }

  .spark {
    display: flex;
    flex-direction: column;
    gap: var(--s-1);
    margin: 0;
  }

  .table-box {
    max-height: 16rem;
  }

  .verify-list {
    margin: 0;
    padding-left: var(--s-4);
  }
</style>
