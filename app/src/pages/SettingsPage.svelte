<script lang="ts">
  // Settings (P0-01 … P1-09; on the design language in P2-04): one column of cards, one per
  // topic — Operator, Clock, Radio, Hub, Text & contrast, Language, About. The save pattern:
  // a card with typed values (Operator, Radio, Hub) has its own Save button, validates its
  // own fields and shows the Saved toast; a card with switches (Clock, Text & contrast,
  // Language) applies at once, as before. The clock-confirm checkbox stays here and in the
  // clock chip's popover (docs/design.md §Screens). The browser's storage is a line under
  // About: the box is the journal of record (P4-00), the browser keeps its local copy. Since
  // P4-06 the Radio card is the hub's radio state and the quiet-radio threshold (the send
  // attempts and the gap are the hub's), and the Hub card is the hubs this browser knows —
  // the one it talks to, the announced list, "additional hubs" below it, never above — and
  // this device as the hub enrolled it, with Log out; since P5-01 a Devices line lists the
  // association's enrolled devices as the hub syncs them (name, let in by whom), read-only.
  // The Board card (P4-13) opens the projector view at one of its two sizes.
  import { t, language } from "../i18n/index.svelte.ts";
  import { FONT_SIZES, settings, updateSettings, type FontSize } from "../lib/settings.svelte.ts";
  import { clockTrust, setClockConfirmed } from "../lib/clock.svelte.ts";
  import { chipClass } from "../lib/journalRows.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { openHelp } from "../lib/shortcutHelp.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import { builtAt, versionLabel } from "../lib/version.ts";
  import { updater } from "../lib/updates.svelte.ts";
  import { formatBytes, persistence } from "../lib/persistence.svelte.ts";
  import { auth, hubRadio, isAdmin, onBox, ownOrigin, sync } from "../sync/index.ts";
  import type { Device } from "../sync/boxTypes.ts";
  import { hubList, normalizeOrigin } from "../sync/hubs.ts";
  import Icon from "../components/Icon.svelte";
  import LanguageSelect from "../components/LanguageSelect.svelte";

  // Build time and "last checked" as the operator reads them, in the UI language.
  function formatInstant(iso: string): string {
    return new Date(iso).toLocaleString(language(), { dateStyle: "medium", timeStyle: "short" });
  }

  const usage = $derived(persistence.usage());

  // The PC's clock, shown so the operator can judge it before confirming it. Ticks once a
  // second while the page is open.
  function formatClock(date: Date): string {
    return date.toLocaleString(language(), { dateStyle: "medium", timeStyle: "medium" });
  }
  let clockNow = $state(formatClock(new Date()));
  $effect(() => {
    const timer = setInterval(() => {
      clockNow = formatClock(new Date());
    }, 1000);
    return () => clearInterval(timer);
  });
  const clockUnknown = $derived(clockTrust() === "unknown");

  // The hub's radio state, for the Radio card's line (the page itself is reached from here).
  const radioAvailability = $derived(hubRadio.availability());
  const radioState = $derived(
    radioAvailability === "ok" ? (hubRadio.state()?.state ?? null) : null,
  );
  const radioTint = $derived(
    radioState === "connected" ? "neutral" : radioState === "connecting" ? "warn" : "danger",
  );
  const radioWord = $derived(
    radioState !== null
      ? t(`radio.status.${radioState}`)
      : t(
          radioAvailability === "noRadioHere"
            ? "radio.status.elsewhere"
            : radioAvailability === "unknown"
              ? "radio.status.unknown"
              : "radio.status.disconnected",
        ),
  );

  // The text size and the contrast (P1-09) apply at once, like the language: the operator
  // sees the change as they make it, and App.svelte puts it on the page from the saved value.
  function setFontSize(size: FontSize) {
    updateSettings({ fontSize: size });
  }

  function setHighContrast(on: boolean) {
    updateSettings({ highContrast: on });
  }

  // --- Operator: drafts, edited here, written to settings on the card's Save. ------------
  let operatorName = $state(settings.operatorName);
  const operatorNameError = $derived(
    operatorName.trim() === "" ? t("settings.operatorNameRequired") : null,
  );

  function saveOperator(event: SubmitEvent) {
    event.preventDefault();
    if (operatorNameError !== null) {
      return;
    }
    updateSettings({ operatorName: operatorName.trim() });
    // The confirmation is the toast (P2-02), not a line next to the button.
    showToast(t("settings.saved"));
  }

  // --- Radio: the quiet-radio threshold. The hub's own numbers are the hub's. -------------
  let blindAfterMinutes: number | undefined = $state(settings.blindAfterMinutes);

  const blindAfterError = $derived(
    blindAfterMinutes === undefined || !Number.isInteger(blindAfterMinutes) || blindAfterMinutes < 1
      ? t("settings.blindAfterInvalid")
      : null,
  );
  const canSaveRadio = $derived(blindAfterError === null);

  function saveRadio(event: SubmitEvent) {
    event.preventDefault();
    const minutes = blindAfterMinutes;
    if (!canSaveRadio || minutes === undefined) {
      return;
    }
    updateSettings({ blindAfterMinutes: minutes });
    showToast(t("settings.saved"));
  }

  // --- Hub: the hubs this browser knows, and this device (P4-06). ------------------------
  const activeHub = $derived(sync.activeHub());
  const announced = $derived(hubList(ownOrigin, auth.announcedHubs(), []));
  let additionalHubs = $state(settings.additionalHubs.join("\n"));
  const additionalLines = $derived(
    additionalHubs
      .split("\n")
      .map((line) => line.trim())
      .filter((line) => line !== ""),
  );
  const hubUrlError = $derived(
    additionalLines.some((line) => normalizeOrigin(line) === null || !line.startsWith("https://"))
      ? t("settings.hubUrlInvalid")
      : null,
  );
  let busy = $state(false);

  // The association's devices as the hub lists them at /sync/devices (P5-01), read-only: who
  // is let in, and by whom. Revoking is the admin's, on Settings → Box. `lastSeenAt` is a hub's
  // own and the synced rows do not carry it (contract: Device); it is shown where a row has it.
  const devices = $derived(sync.devices());

  function voucherText(device: Device): string {
    switch (device.enrolledBy.kind) {
      case "invitation": {
        const voucher = devices.find((row) => row.deviceId === device.enrolledBy.deviceId);
        return t("box.devices.by.invitation", {
          name: voucher?.name ?? (device.enrolledBy.deviceId ?? "").slice(0, 8),
        });
      }
      case "setup":
        return t("box.devices.by.setup");
      case "admin":
        return t("box.devices.by.admin");
      default:
        return t("box.devices.by.pairing");
    }
  }

  function saveHub(event: SubmitEvent) {
    event.preventDefault();
    if (hubUrlError !== null) {
      return;
    }
    updateSettings({
      additionalHubs: additionalLines.map((line) => normalizeOrigin(line) ?? line),
    });
    showToast(t("settings.saved"));
    void sync.syncNow();
  }

  async function logout() {
    busy = true;
    try {
      await auth.logout();
    } finally {
      busy = false;
    }
  }
</script>

<!-- The page heading is for assistive technology; the bar's navigation names the screen. -->
<h1 class="visually-hidden">{t("settings.title")}</h1>

<div class="column">
  <!-- Operator -->
  <form class="card" onsubmit={saveOperator} aria-labelledby="settings-operator-heading">
    <h2 id="settings-operator-heading" class="card-title">{t("settings.card.operator")}</h2>
    <div class="field">
      <label for="operator-name">{t("settings.operatorName")}</label>
      <input
        id="operator-name"
        type="text"
        autocomplete="name"
        required
        bind:value={operatorName}
        aria-invalid={operatorNameError !== null}
        aria-describedby="operator-name-help"
      />
      <span class="field-help" id="operator-name-help">{t("settings.operatorNameHelp")}</span>
      {#if operatorNameError}
        <span class="field-error" role="alert"><Icon name="warning" />{operatorNameError}</span>
      {/if}
    </div>
    <div class="form-actions">
      <button type="submit" class="btn btn-primary" disabled={operatorNameError !== null}>
        {t("settings.save")}
      </button>
    </div>
  </form>

  <!-- Clock: session state, not a saved setting; applies at once and lasts until the app is
       closed. -->
  <section class="card" aria-labelledby="clock-heading">
    <h2 id="clock-heading" class="card-title">{t("settings.clock")}</h2>
    <p class="msg clock-now"><Icon name="clock" />{t("settings.clockNow", { time: clockNow })}</p>
    <div class="field">
      <label class="check">
        <input
          type="checkbox"
          checked={clockTrust() !== "unknown"}
          disabled={clockTrust() === "ntp"}
          onchange={(event) => setClockConfirmed(event.currentTarget.checked)}
        />
        {t("settings.clockConfirm")}
      </label>
      <span class="field-help">{t("settings.clockHelp")}</span>
    </div>
    <p class="msg" class:msg-warn={clockUnknown} class:msg-ok={!clockUnknown} role="status">
      <Icon name={clockUnknown ? "warning" : "check"} />{t(`settings.clockTrust.${clockTrust()}`)}
    </p>
  </section>

  <!-- Radio: the hub's radio state and the page, and the quiet-radio threshold. -->
  <form class="card" onsubmit={saveRadio} aria-labelledby="settings-radio-heading">
    <h2 id="settings-radio-heading" class="card-title">
      <span>{t("topbar.radio")}</span>
      <span class="chip {chipClass(radioTint)}" role="status">
        <Icon name="radio" />{radioWord}
      </span>
    </h2>
    <p class="msg">{t("settings.radioHelp")}</p>
    <div class="form-actions radio-line">
      <a class="btn" href={hashFor("radio")}><Icon name="radio" />{t("popover.radio.open")}</a>
    </div>
    <div class="fields">
      <div class="field">
        <label for="blind-after">{t("settings.blindAfterMinutes")}</label>
        <input
          id="blind-after"
          type="number"
          min="1"
          step="1"
          bind:value={blindAfterMinutes}
          aria-invalid={blindAfterError !== null}
        />
        <span class="field-help">{t("settings.blindAfterHelp")}</span>
        {#if blindAfterError}
          <span class="field-error"><Icon name="warning" />{blindAfterError}</span>
        {/if}
      </div>
    </div>
    <div class="form-actions">
      <button type="submit" class="btn btn-primary" disabled={!canSaveRadio}>
        {t("settings.save")}
      </button>
    </div>
  </form>

  <!-- Hub (P4-06): the hubs this browser knows in priority order, the one it talks to, the
       additional ones below the announced list, and this device as the hub enrolled it. -->
  <form class="card" onsubmit={saveHub} aria-labelledby="settings-hub-heading">
    <h2 id="settings-hub-heading" class="card-title">{t("settings.card.hub")}</h2>
    <dl class="dl" data-settings-hubs>
      <dt>{t("settings.hub.active")}</dt>
      <dd>
        {#if activeHub === null}
          {t("sync.offline")}
        {:else}
          {activeHub.origin}
          {#if activeHub.role !== null}
            <span class="row-meta"
              >· {t(activeHub.role === "box" ? "sync.via.box" : "sync.via.internet")}</span
            >
          {/if}
        {/if}
      </dd>
      <dt>{t("settings.hub.announced")}</dt>
      <dd>
        <ol class="hub-list">
          {#each announced as hub (hub.origin)}
            <li>
              <code>{hub.origin}</code>
              {#if hub.role !== null}
                <span class="row-meta"
                  >· {t(`settings.hub.role.${hub.role}`)}{hub.name === null
                    ? ""
                    : ` ${hub.name}`}</span
                >
              {/if}
            </li>
          {/each}
        </ol>
      </dd>
      <dt>{t("settings.deviceId")}</dt>
      <dd>
        {#if settings.deviceId === ""}
          <span class="msg">{t("settings.hub.notEnrolled")}</span>
        {:else}
          <code>{settings.deviceId}</code>
          <span class="field-help"
            >{t("settings.hub.enrolledAs", {
              name: settings.deviceName,
              origin: settings.enrolledOn ?? "",
            })}</span
          >
        {/if}
      </dd>
      <!-- The enrolled devices (P5-01), read-only, as the hub lists them at /sync/devices. -->
      <dt>{t("settings.hub.devices")}</dt>
      <dd data-settings-devices>
        {#if devices.length === 0}
          <span class="msg">{t("settings.hub.devices.none")}</span>
        {:else}
          <ul class="hub-list">
            {#each devices as device (device.deviceId)}
              <li data-device={device.deviceId} data-revoked={device.revoked}>
                {device.name}
                <span class="row-meta">
                  {#if device.deviceId === settings.deviceId}· {t("box.devices.thisDevice")}{/if}
                  · {t("settings.hub.devices.by", { by: voucherText(device) })}
                  {#if device.lastSeenAt !== undefined}
                    · {t("settings.hub.devices.lastSeen", {
                      time: formatInstant(device.lastSeenAt),
                    })}
                  {/if}
                  {#if device.revoked}· {t("settings.hub.devices.revoked")}{/if}
                </span>
              </li>
            {/each}
          </ul>
        {/if}
      </dd>
    </dl>
    <div class="field">
      <label for="hub-additional">{t("settings.hub.additional")}</label>
      <textarea
        id="hub-additional"
        rows="2"
        placeholder="https://"
        bind:value={additionalHubs}
        aria-invalid={hubUrlError !== null}
      ></textarea>
      <span class="field-help">{t("settings.hub.additionalHelp")}</span>
      {#if hubUrlError}
        <span class="field-error"><Icon name="warning" />{hubUrlError}</span>
      {/if}
    </div>
    <div class="form-actions">
      <button type="submit" class="btn btn-primary" disabled={hubUrlError !== null}>
        {t("settings.save")}
      </button>
      {#if auth.phase() === "loggedIn"}
        <button type="button" class="btn" disabled={busy} onclick={logout}>
          {t("settings.hub.logout")}
        </button>
      {/if}
    </div>
  </form>

  <!-- Box (P4-10): on a box in operational mode, the way to the portal — the box status page
       first, Settings → Box for the admin. -->
  {#if onBox()}
    <section class="card" aria-labelledby="settings-box-heading" data-settings-box>
      <h2 id="settings-box-heading" class="card-title">{t("box.title")}</h2>
      <p class="msg">{t(isAdmin() ? "settings.box.help" : "settings.box.helpStaff")}</p>
      <div class="form-actions">
        <a class="btn" href={hashFor("boxStatus")}><Icon name="storage" />{t("box.status.title")}</a
        >
        {#if isAdmin()}
          <a class="btn btn-primary" href={hashFor("box")}>{t("settings.box.open")}</a>
        {/if}
      </div>
    </section>
  {/if}

  <!-- The board (P4-13): the projector view, opened in the projector's browser (let in with a
       code like any device) at one of its two sizes. -->
  <section class="card" aria-labelledby="settings-board-heading" data-settings-board>
    <h2 id="settings-board-heading" class="card-title">{t("board.title")}</h2>
    <p class="msg">{t("board.help")}</p>
    <div class="form-actions">
      <a class="btn" href={hashFor("board")}>{t("board.open")}</a>
      <a class="btn" href="{hashFor('board')}?size=xl">{t("board.openXl")}</a>
    </div>
  </section>

  <!-- Text & contrast (P1-09): applied at once and kept; nothing here waits for Save. -->
  <section class="card" aria-labelledby="text-heading">
    <h2 id="text-heading" class="card-title">{t("settings.card.text")}</h2>
    <fieldset class="field sizes">
      <legend class="field-label">{t("settings.fontSize")}</legend>
      <div class="options">
        {#each FONT_SIZES as size (size)}
          <label class="check" data-size={size}>
            <input
              type="radio"
              name="font-size"
              value={size}
              checked={settings.fontSize === size}
              onchange={() => setFontSize(size)}
            />
            {t(`settings.fontSize.${size}`)}
          </label>
        {/each}
      </div>
      <span class="field-help">{t("settings.fontSizeHelp")}</span>
    </fieldset>
    <div class="field">
      <label class="check">
        <input
          type="checkbox"
          checked={settings.highContrast}
          onchange={(event) => setHighContrast(event.currentTarget.checked)}
        />
        {t("settings.highContrast")}
      </label>
      <span class="field-help">{t("settings.highContrastHelp")}</span>
    </div>
    <div class="form-actions">
      <button type="button" class="btn" onclick={openHelp}>{t("settings.shortcuts")}</button>
    </div>
  </section>

  <!-- Language: applies at once. -->
  <section class="card" aria-labelledby="language-heading">
    <h2 id="language-heading" class="card-title">{t("language.label")}</h2>
    <div class="field language">
      <label for="settings-language">{t("language.label")}</label>
      <LanguageSelect id="settings-language" />
    </div>
  </section>

  <!-- About: the running code is the installed one; a new build waits for the reload button
       here or in the update chip of the top bar (lib/updates.svelte.ts). -->
  <section class="card" aria-labelledby="about-heading">
    <h2 id="about-heading" class="card-title">{t("settings.about")}</h2>
    <dl class="dl">
      <dt>{t("settings.installedVersion")}</dt>
      <dd>{versionLabel()}</dd>
      <dt>{t("settings.builtAt")}</dt>
      <dd>{formatInstant(builtAt)}</dd>
      <dt>{t("settings.lastChecked")}</dt>
      <dd>
        {#if updater.lastCheckedAt() !== null}
          {formatInstant(updater.lastCheckedAt() ?? "")}
        {:else}
          {t("settings.lastCheckedNever")}
        {/if}
      </dd>
      <dt>{t("settings.deviceId")}</dt>
      <dd>
        <code>{settings.deviceId}</code>
        <span class="field-help">{t("settings.deviceIdHelp")}</span>
      </dd>
      <!-- Persistent storage (P1-04): what navigator.storage said on start. The box keeps
           the journal (P4-00); this is the browser's own copy. -->
      <dt>{t("settings.storage")}</dt>
      <dd>
        {#if persistence.persisted() === null}
          <span class="msg">{t("settings.storage.unknown")}</span>
        {:else if persistence.persisted()}
          <span class="msg msg-ok"><Icon name="check" />{t("settings.storage.persisted")}</span>
        {:else}
          <span class="msg msg-warn"
            ><Icon name="warning" />{t("settings.storage.notPersisted")}</span
          >
        {/if}
        <span class="field-help">
          {#if usage === null}
            {t("settings.storage.estimateUnavailable")}
          {:else}
            {t("settings.storage.estimate", {
              usage: formatBytes(usage.usage, language()),
              quota: formatBytes(usage.quota, language()),
            })}
          {/if}
        </span>
      </dd>
    </dl>
    {#if updater.registered()}
      <div class="form-actions">
        <button
          type="button"
          class="btn"
          disabled={updater.checking()}
          onclick={() => updater.checkNow()}
        >
          <Icon name="update" />{updater.checking()
            ? t("settings.checking")
            : t("settings.checkNow")}
        </button>
        {#if updater.updateAvailable()}
          <button type="button" class="btn btn-primary" onclick={() => updater.reload()}>
            {t("update.reload")}
          </button>
        {/if}
      </div>
      {#if updater.updateAvailable()}
        <p class="msg msg-warn" role="status"><Icon name="update" />{t("update.available")}</p>
      {:else if updater.lastCheckError() !== null}
        <p class="msg msg-danger" role="status">
          <Icon name="warning" />{t("settings.checkFailed", {
            error: updater.lastCheckError() ?? "",
          })}
        </p>
      {/if}
    {:else}
      <p class="msg">{t("settings.updatesUnavailable")}</p>
    {/if}
    <!-- The design language's style guide (P2-01): for review, not in the navigation. -->
    <p class="msg"><a href={hashFor("styleguide")}>{t("settings.styleguide")}</a></p>
  </section>
</div>

<style>
  /* Layout only (docs/design.md §Screens → Settings): one column of cards, no wider than a
     form needs, at the left (no empty flanks). */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    max-width: 44rem;
  }

  .card {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .card-title {
    margin-bottom: 0;
  }

  .fields {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
  }

  .field,
  .language {
    max-width: 28rem;
  }

  .sizes {
    margin: 0;
    padding: 0;
    border-width: 0;
    min-width: 0;
  }

  .sizes legend {
    padding: 0;
    margin-bottom: var(--s-1);
  }

  .options {
    display: flex;
    flex-wrap: wrap;
    gap: 0 var(--s-5);
  }

  .msg {
    margin: 0;
  }

  .dl .field-help {
    display: block;
  }

  .radio-line {
    margin-top: calc(-1 * var(--s-1));
  }

  .hub-list {
    margin: 0;
    padding-left: var(--s-5);
  }
</style>
