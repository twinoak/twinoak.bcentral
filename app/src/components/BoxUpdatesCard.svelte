<script lang="ts">
  // Settings → Box → Updates (P5-11, admin): the version and slot the box runs, the releases
  // its repository has published (newest first; test releases behind a switch), each with what
  // the box says of it — installed, newer, older, or cannot be installed and why — and Install.
  // The box downloads the bundle, verifies its signature against the release workflow, writes
  // it to the other slot and reboots into it on trial; a version that does not come up healthy
  // is left by the next boot. While an operation is open the admin types a sentence first: the
  // box, its radio and the staff wifi are away for minutes. Progress is the `update` block of
  // the box's status (the `box` event); the last outcome stays on the card.
  import { t, language } from "../i18n/index.svelte.ts";
  import {
    OPEN_OPERATION_PHRASE,
    hiddenTestReleases,
    installAllowed,
    installable,
    megabytes,
    progressPercent,
    refusalCode,
    updateReasonText,
    updateRunning,
    visibleReleases,
  } from "../lib/boxUpdates.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import { BoxActionError } from "../sync/box.svelte.ts";
  import type { BoxRelease, BoxUpdates } from "../sync/boxTypes.ts";
  import { boxErrorText, boxPortal, sync } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  let list = $state.raw<BoxUpdates | null>(null);
  let missing = $state(false);
  let error: string | null = $state(null);
  let busy = $state(false);
  let showTest = $state(false);
  // The release the admin pressed Install on, and what is typed under it.
  let asking = $state.raw<BoxRelease | null>(null);
  let typed = $state("");

  const update = $derived(boxPortal.status()?.update ?? null);
  const running = $derived(updateRunning(update));
  const percent = $derived(progressPercent(update));
  const uplinkUp = $derived(boxPortal.status()?.uplink?.up === true);
  const releases = $derived(list === null ? [] : visibleReleases(list.releases, showTest));
  const hidden = $derived(list === null ? 0 : hiddenTestReleases(list.releases));
  const operationOpen = $derived(list?.operationOpen ?? false);

  function formatInstant(iso: string | null | undefined): string {
    if (iso === null || iso === undefined) {
      return t("box.status.none");
    }
    return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
  }

  function sizeText(release: BoxRelease): string {
    const size = megabytes(release.sizeBytes);
    return size === null ? t("box.status.none") : t("box.updates.megabytes", { n: size });
  }

  // Why the box will not install it: the box's code as a sentence of this app's when it has
  // one, else the box's own words (P5-19).
  function reasonText(release: BoxRelease): string {
    return updateReasonText(release.reasonCode, release.reason, {
      version: release.version,
      schema: release.schemaVersion ?? "?",
      data: list?.dataSchemaVersion ?? "?",
    });
  }

  // A refused install: the reason's own sentence when the hub named a code this app has words
  // for, else the error as every other one is said.
  function installErrorText(failure: unknown, release: BoxRelease): string {
    const fallback = boxErrorText(failure);
    if (failure instanceof BoxActionError && failure.code === "cannot_install") {
      return updateReasonText(refusalCode(failure.details), fallback, {
        version: release.version,
        schema: release.schemaVersion ?? "?",
        data: list?.dataSchemaVersion ?? "?",
      });
    }
    return fallback;
  }

  async function load() {
    try {
      const answer = await boxPortal.updates();
      missing = answer === null;
      list = answer ?? list;
      error = null;
    } catch (failure) {
      error = boxErrorText(failure);
    }
  }

  // Read once a hub answers, and again whenever the box has read its releases or an install
  // changed state (the `box` event carries both).
  $effect(() => {
    void update?.checkedAt;
    void update?.state;
    if (sync.activeClient() !== null) {
      void load();
    }
  });

  async function checkNow() {
    busy = true;
    error = null;
    try {
      await boxPortal.checkUpdates();
      showToast(t("box.updates.checking"));
    } catch (failure) {
      error = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  function ask(release: BoxRelease) {
    asking = release;
    typed = "";
    error = null;
    // An operation may have been opened since the list was read.
    void load();
  }

  async function install() {
    if (asking === null || !installAllowed(operationOpen, typed)) {
      return;
    }
    const release = asking;
    busy = true;
    error = null;
    try {
      await boxPortal.installUpdate(release.tag, operationOpen ? typed.trim() : null);
      asking = null;
      typed = "";
      showToast(t("box.updates.started", { version: release.version }));
      void boxPortal.refreshStatus();
    } catch (failure) {
      error = installErrorText(failure, release);
      if (failure instanceof BoxActionError && failure.code === "operation_open") {
        // Opened in the meantime: the sentence is asked for now.
        await load();
      }
    } finally {
      busy = false;
    }
  }
</script>

<section class="card updates" aria-labelledby="box-updates-heading" data-box-updates>
  <h2 id="box-updates-heading" class="card-title">
    <span>{t("box.updates.title")}</span>
    <button
      type="button"
      class="btn btn-compact"
      disabled={busy || running || !uplinkUp}
      onclick={checkNow}
      data-updates-check
    >
      <Icon name="retry" />{t("box.updates.check")}
    </button>
  </h2>
  <p class="msg">{t("box.updates.intro")}</p>

  {#if list !== null}
    <p class="msg" data-updates-running>
      {t("box.updates.running", { version: list.running.version })}
      {#if list.running.slot !== null}
        <span class="row-meta">{t("box.updates.slot", { slot: list.running.slot })}</span>
      {/if}
    </p>
    <p class="msg" data-updates-source>
      {t("box.updates.source", { at: formatInstant(list.checkedAt) })}
      <code>{list.repository}</code>
    </p>
    {#if list.running.slot === null}
      <p class="msg msg-warn" role="status" data-updates-oneslot>
        <Icon name="warning" />{t("box.updates.oneSlot")}
      </p>
    {/if}
    {#if list.checkError !== null}
      <p class="msg msg-warn" role="status" data-updates-check-error>
        <Icon name="warning" />{t("box.updates.checkError", { error: list.checkError })}
      </p>
    {/if}
  {:else if missing}
    <p class="msg" data-updates-missing>{t("box.updates.missing")}</p>
  {/if}
  {#if !uplinkUp}
    <p class="msg msg-warn" role="status"><Icon name="warning" />{t("box.updates.noUplink")}</p>
  {/if}

  <!-- The install under way, or how the last one ended. -->
  {#if update !== null && update.state !== "idle"}
    <p
      class="msg"
      class:msg-danger={update.state === "failed"}
      class:msg-warn={update.state !== "failed"}
      role="status"
      data-update-state={update.state}
    >
      <Icon name={update.state === "failed" ? "warning" : "update"} />{t(
        `box.updates.state.${update.state}`,
        { tag: update.tag ?? "" },
      )}
      {#if percent !== null}<span class="row-meta">· {percent} %</span>{/if}
      {#if update.message !== null && update.message !== undefined}
        <span class="row-meta" data-update-reason={update.reasonCode ?? ""}
          >· {updateReasonText(update.reasonCode, update.message)}</span
        >
      {/if}
    </p>
    {#if percent !== null}
      <progress max="100" value={percent} aria-label={t("box.updates.progress")}></progress>
    {/if}
  {/if}
  {#if list !== null && list.last !== null}
    <p
      class="msg"
      class:msg-ok={list.last.result === "installed"}
      class:msg-danger={list.last.result === "failed"}
      role="status"
      data-update-last={list.last.result}
    >
      <Icon name={list.last.result === "installed" ? "check" : "warning"} />{t(
        `box.updates.last.${list.last.result}`,
        {
          version: list.last.version,
          from: list.last.fromVersion ?? "",
          at: formatInstant(list.last.at),
        },
      )}
      {#if list.last.message !== null && list.last.message !== undefined}
        <span class="row-meta" data-update-last-reason={list.last.reasonCode ?? ""}
          >· {updateReasonText(list.last.reasonCode, list.last.message)}</span
        >
      {/if}
    </p>
  {/if}

  {#if error !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}

  {#if list !== null}
    {#if hidden > 0 || showTest}
      <div class="field">
        <label class="check">
          <input type="checkbox" bind:checked={showTest} data-updates-show-test />
          {t("box.updates.showTest")}
        </label>
      </div>
    {/if}
    {#if releases.length === 0}
      <p class="msg" data-updates-empty>{t("box.updates.empty")}</p>
    {:else}
      <div class="table-box">
        <table class="table">
          <thead>
            <tr>
              <th scope="col">{t("box.updates.column.version")}</th>
              <th scope="col">{t("box.updates.column.published")}</th>
              <th scope="col" class="num">{t("box.updates.column.size")}</th>
              <th scope="col">{t("box.updates.column.state")}</th>
              <th scope="col">{t("box.devices.column.actions")}</th>
            </tr>
          </thead>
          <tbody>
            {#each releases as release (release.tag)}
              <tr data-release={release.tag} data-release-state={release.state}>
                <td class="label">
                  {release.version}
                  {#if release.prerelease}
                    <span class="chip chip-warn">{t("box.updates.test")}</span>
                  {/if}
                </td>
                <td>{formatInstant(release.publishedAt)}</td>
                <td class="num">{sizeText(release)}</td>
                <td>
                  {#if release.state === "installed"}
                    <span class="chip chip-ok"
                      ><Icon name="check" />{t("box.updates.release.installed")}</span
                    >
                  {:else if release.state === "cannot_install"}
                    <span class="chip chip-danger"
                      ><Icon name="close" />{t("box.updates.release.cannot_install")}</span
                    >
                    <span class="row-meta" data-release-reason>{reasonText(release)}</span>
                  {:else}
                    {t(`box.updates.release.${release.state}`)}
                  {/if}
                </td>
                <td>
                  {#if installable(release)}
                    <button
                      type="button"
                      class="btn btn-compact"
                      disabled={busy || running || !uplinkUp}
                      onclick={() => ask(release)}
                      data-release-install
                    >
                      {t("box.updates.install")}
                    </button>
                  {/if}
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
    {/if}
  {/if}

  {#if asking !== null}
    <form
      class="confirm-update"
      onsubmit={(event) => {
        event.preventDefault();
        void install();
      }}
      data-update-confirm={asking.tag}
    >
      <h3>{t("box.updates.confirm.title", { version: asking.version })}</h3>
      <p class="msg">{t("box.updates.confirm.what")}</p>
      {#if asking.state === "older"}
        <p class="msg msg-warn" role="status">
          <Icon name="warning" />{t("box.updates.confirm.older")}
        </p>
      {/if}
      {#if asking.notes !== null && asking.notes !== undefined && asking.notes !== ""}
        <pre class="notes">{asking.notes}</pre>
      {/if}
      {#if operationOpen}
        <p class="msg msg-danger" role="alert" data-update-operation-open>
          <Icon name="warning" />{t("box.updates.confirm.operationOpen")}
        </p>
        <div class="field">
          <label for="box-update-phrase">{t("box.updates.confirm.phraseLabel")}</label>
          <input
            id="box-update-phrase"
            type="text"
            autocomplete="off"
            spellcheck="false"
            bind:value={typed}
            placeholder={OPEN_OPERATION_PHRASE}
          />
          <span class="field-help"
            >{t("box.updates.confirm.phraseHelp", { phrase: OPEN_OPERATION_PHRASE })}</span
          >
        </div>
      {/if}
      <div class="form-actions">
        <button
          type="submit"
          class="btn btn-danger"
          disabled={busy || running || !installAllowed(operationOpen, typed)}
          data-update-install
        >
          {t("box.updates.confirm.install", { version: asking.version })}
        </button>
        <button type="button" class="btn" onclick={() => (asking = null)}>
          {t("journal.action.cancel")}
        </button>
      </div>
    </form>
  {/if}
</section>

<style>
  /* Layout only. */
  .updates,
  .confirm-update {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .updates .card-title {
    margin-bottom: 0;
  }

  .updates h3 {
    margin: var(--s-3) 0 0;
  }

  .msg {
    margin: 0;
  }

  progress {
    width: 100%;
  }

  .table-box {
    max-height: 20rem;
  }

  .field {
    max-width: 32rem;
  }

  .notes {
    max-height: 12rem;
    overflow: auto;
    white-space: pre-wrap;
    font: inherit;
    margin: 0;
  }
</style>
