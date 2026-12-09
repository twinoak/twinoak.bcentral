<script lang="ts">
  // Settings → Box → Backups (P5-12, admin): the USB stick in the box's black port and the
  // copies on it, as the box reads their manifests (no key needed) — the stick's state, each
  // copy's time, reason, size and entry count, how the last run ended and when the box looks
  // next — with Back up now, Use this stick for backups (the box never writes to a stick it was
  // not told to use) and Forget this stick. The backup key: its public half is on the box, its
  // private half only on the admin card; a box set up before the key existed, or one whose card
  // is lost, makes a new one here — shown once, to be printed at once. The takeover from a
  // stick is not here: it is offered by the setup wizard on a box in setup mode only.
  import { t, language } from "../i18n/index.svelte.ts";
  import { backupResultText } from "../lib/boxStatus.ts";
  import { megabytes } from "../lib/boxUpdates.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import type { BackupStick, BoxBackups } from "../sync/boxTypes.ts";
  import { boxErrorText, boxPortal, sync } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  interface Props {
    // The key made on this page a moment ago (the AGE-SECRET-KEY line), until the page is left.
    madeKey: string | null;
    keyBusy: boolean;
    keyError: string | null;
    onnewkey: () => void;
    onprint: () => void;
  }

  let { madeKey, keyBusy, keyError, onnewkey, onprint }: Props = $props();

  let list = $state.raw<BoxBackups | null>(null);
  let missing = $state(false);
  let error: string | null = $state(null);
  let busy = $state(false);
  // "New backup key" on a box that has one asks first: the old card stops matching new copies.
  let askingKey = $state(false);

  const backup = $derived(boxPortal.status()?.backup ?? null);
  const running = $derived(backup?.running === true || list?.running === true);
  const stick = $derived(list?.stick ?? null);
  const hasKey = $derived(list !== null && list.recipient !== null);

  function formatInstant(iso: string | null | undefined): string {
    if (iso === null || iso === undefined) {
      return t("box.status.none");
    }
    return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
  }

  function sizeText(bytes: number | null): string {
    const size = megabytes(bytes);
    return size === null ? t("box.status.none") : t("box.updates.megabytes", { n: size });
  }

  // "BACKUP · exfat · 32000 MB, 31000 MB free"
  function stickText(found: BackupStick): string {
    return [
      found.label ?? t("box.backups.noLabel"),
      found.filesystem ?? "",
      found.sizeBytes === null ? "" : sizeText(found.sizeBytes),
      found.freeBytes === null ? "" : t("box.backups.free", { size: sizeText(found.freeBytes) }),
    ]
      .filter((part) => part !== "")
      .join(" · ");
  }

  async function load() {
    try {
      const answer = await boxPortal.backups();
      missing = answer === null;
      list = answer ?? list;
      error = null;
    } catch (failure) {
      error = boxErrorText(failure);
    }
  }

  // Read once a hub answers, and again whenever the status says the stick, the copies or the
  // last run changed (the `box` event carries the block).
  $effect(() => {
    void backup?.stick.present;
    void backup?.stick.known;
    void backup?.stick.refused;
    void backup?.copies;
    void backup?.last?.at;
    void backup?.running;
    void madeKey;
    if (sync.activeClient() !== null) {
      void load();
    }
  });

  async function backUpNow() {
    busy = true;
    error = null;
    try {
      await boxPortal.backUpNow();
      showToast(t("box.backups.started"));
      void boxPortal.refreshStatus();
    } catch (failure) {
      error = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  async function setStick(action: "use" | "forget") {
    busy = true;
    error = null;
    try {
      list = await boxPortal.setBackupStick(action);
      showToast(t(action === "use" ? "box.backups.adopted" : "box.backups.forgotten"));
      void boxPortal.refreshStatus();
    } catch (failure) {
      error = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  function newKey() {
    if (hasKey && !askingKey) {
      askingKey = true;
      return;
    }
    askingKey = false;
    onnewkey();
  }
</script>

<section class="card backups" aria-labelledby="box-backups-heading" data-box-backups>
  <h2 id="box-backups-heading" class="card-title">
    <span>{t("box.backups.title")}</span>
    <button
      type="button"
      class="btn btn-compact"
      disabled={busy || running || list === null || !list.known || stick === null || !hasKey}
      onclick={backUpNow}
      data-backup-now
    >
      <Icon name="storage" />{t("box.backups.now")}
    </button>
  </h2>
  <p class="msg">{t("box.backups.intro")}</p>

  {#if list === null && missing}
    <p class="msg" data-backups-missing>{t("box.backups.missing")}</p>
  {/if}

  {#if backup?.stick.refused === "superspeed" && stick?.state !== "refused"}
    <!-- P5-19, P5-20: the status says a stick is in a blue port before the list has been read
         again; the sentence is said at once. -->
    <p class="msg msg-warn" role="status" data-backup-refused>
      <Icon name="warning" />{t("box.backups.state.refused")}
    </p>
  {/if}

  {#if list !== null}
    <!-- The stick in the port, and what the box may do with it. -->
    {#if stick === null}
      <p class="msg" class:msg-warn={list.known} role="status" data-backup-stick="none">
        {#if list.known}<Icon name="warning" />{/if}{t(
          list.known ? "box.backups.stick.absent" : "box.backups.stick.none",
        )}
      </p>
      {#if !list.known}
        <p class="msg">{t("box.backups.stick.which")}</p>
      {/if}
    {:else}
      <p
        class="msg"
        class:msg-ok={stick.state === "adopted"}
        class:msg-warn={stick.state === "foreign" ||
          stick.state === "unusable" ||
          stick.state === "refused"}
        role="status"
        data-backup-stick={stick.state}
      >
        <!-- `refused` (P5-19): in a blue port; the sentence says to move it to a black one. -->
        <Icon
          name={stick.state === "adopted"
            ? "check"
            : stick.state === "refused"
              ? "warning"
              : "storage"}
        />{t(`box.backups.state.${stick.state}`, { box: stick.boxName ?? "" })}
        <span class="row-meta">{stickText(stick)}</span>
      </p>
      {#if stick.state === "unusable" && stick.reason !== null}
        <p class="msg" data-backup-unusable={stick.reason}>
          {t(`box.backups.unusable.${stick.reason}`)}
        </p>
      {/if}
      {#if stick.state === "foreign"}
        <p class="msg">{t("box.backups.foreignHelp")}</p>
      {/if}
    {/if}

    <!-- The backup key: without its public half the box cannot write a copy. -->
    {#if !hasKey}
      <p class="msg msg-warn" role="status" data-backup-key="none">
        <Icon name="warning" />{t("box.backups.noKey")}
      </p>
    {/if}
    {#if madeKey !== null}
      <div class="made" data-backup-key="made">
        <p class="msg msg-warn" role="status">
          <Icon name="warning" />{t("box.backups.keyMade")}
        </p>
        <code class="secret" data-secret="backupKey">{madeKey}</code>
        <div class="form-actions">
          <button type="button" class="btn btn-primary" onclick={onprint} data-backup-print>
            <Icon name="print" />{t("box.wizard.printCards")}
          </button>
        </div>
      </div>
    {/if}
    {#if askingKey}
      <p class="msg msg-danger" role="alert" data-backup-key-ask>
        <Icon name="warning" />{t("box.backups.newKeyWarning")}
      </p>
    {/if}
    {#if keyError !== null}
      <p class="msg msg-danger" role="alert"><Icon name="warning" />{keyError}</p>
    {/if}

    <!-- The run under way, or how the last one ended. -->
    {#if running}
      <p class="msg msg-warn" role="status" data-backup-running>
        <Icon name="update" />{t("box.backups.running")}
      </p>
    {:else if list.last !== null}
      <p
        class="msg"
        class:msg-ok={list.last.result === "ok"}
        class:msg-danger={list.last.result === "failed" || list.last.result === "stick_full"}
        role="status"
        data-backup-last={list.last.result}
      >
        <Icon
          name={list.last.result === "ok" || list.last.result === "nothing" ? "check" : "warning"}
        />{t("box.backups.last", {
          at: formatInstant(list.last.at),
          result: backupResultText(list.last),
        })}
      </p>
    {/if}
    <p class="msg" data-backup-next>
      {t("box.backups.next", {
        good: formatInstant(list.newestGoodAt),
        next: formatInstant(list.nextCheckAt),
      })}
    </p>
  {/if}

  {#if error !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}

  {#if list !== null}
    {#if list.copies.length === 0}
      {#if stick !== null && stick.state !== "unusable" && stick.state !== "refused"}
        <p class="msg" data-backups-empty>{t("box.backups.empty")}</p>
      {/if}
    {:else}
      <div class="table-box">
        <table class="table">
          <thead>
            <tr>
              <th scope="col">{t("box.backups.column.at")}</th>
              <th scope="col">{t("box.backups.column.reason")}</th>
              <th scope="col">{t("box.backups.column.box")}</th>
              <th scope="col" class="num">{t("box.backups.column.entries")}</th>
              <th scope="col" class="num">{t("box.backups.column.size")}</th>
            </tr>
          </thead>
          <tbody>
            {#each list.copies as copy (copy.id)}
              <tr data-backup-copy={copy.id}>
                <td class="label">{formatInstant(copy.at)}</td>
                <td>{t(`box.backups.reason.${copy.reason}`)}</td>
                <td>{copy.boxName}</td>
                <td class="num">{copy.entries}</td>
                <td class="num">{sizeText(copy.sizeBytes)}</td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      <p class="msg">
        {t("box.backups.keep", {
          hourly: t("box.backups.keep.hours", { n: list.keep.hours }),
          daily: t("box.backups.keep.days", { n: list.keep.days }),
          weekly: t("box.backups.keep.weeks", { n: list.keep.weeks }),
          beforeUpdate: t("box.backups.keep.beforeUpdate", { n: list.keep.beforeUpdateDays }),
        })}
      </p>
    {/if}

    <div class="form-actions">
      {#if stick !== null && stick.state === "new"}
        <button
          type="button"
          class="btn btn-primary"
          disabled={busy || running}
          onclick={() => setStick("use")}
          data-backup-use
        >
          {t("box.backups.use")}
        </button>
      {/if}
      {#if list.known}
        <button
          type="button"
          class="btn"
          disabled={busy || running}
          onclick={() => setStick("forget")}
          data-backup-forget
        >
          {t("box.backups.forget")}
        </button>
      {/if}
      <button
        type="button"
        class="btn"
        class:btn-danger={askingKey}
        disabled={busy || running || keyBusy}
        onclick={newKey}
        data-backup-new-key
      >
        {t(askingKey ? "box.backups.newKeyConfirm" : "box.backups.newKey")}
      </button>
      {#if askingKey}
        <button type="button" class="btn" onclick={() => (askingKey = false)}>
          {t("journal.action.cancel")}
        </button>
      {/if}
    </div>
  {/if}
</section>

<style>
  /* Layout only. */
  .backups,
  .made {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .backups .card-title {
    margin-bottom: 0;
  }

  .msg {
    margin: 0;
  }

  .table-box {
    max-height: 20rem;
  }

  .secret {
    overflow-wrap: anywhere;
    user-select: all;
  }
</style>
