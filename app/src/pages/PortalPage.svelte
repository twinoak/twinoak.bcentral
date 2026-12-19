<script module lang="ts">
  // One wizard for the session (P4-10): it survives the trip to the cards page and back. A reload
  // with the setup session alive on a box that has applied a configuration opens at the last
  // step (P5-35); otherwise it starts over (the box keeps what was saved; the secrets are shown
  // once).
  import { browserTimezone, displayLanguageFor } from "../lib/boxConfig.ts";
  import { createWizard, type Wizard } from "../lib/wizard.svelte.ts";
  import { auth, boxPortal } from "../sync/index.ts";

  let instance: Wizard | null = null;

  function wizardOf(): Wizard {
    instance ??= createWizard({
      auth,
      box: boxPortal,
      now: () => Date.now(),
      timezone: browserTimezone(Intl.DateTimeFormat().resolvedOptions().timeZone),
      // The display speaks the language of the browser that sets the box up (P5-21).
      displayLanguage: displayLanguageFor(
        navigator.languages.length > 0 ? navigator.languages : [navigator.language],
      ),
    });
    return instance;
  }
</script>

<script lang="ts">
  // The setup wizard (P4-10, P4-18; contract/sync-protocol.md "Box lifecycle"): the only screen
  // a box in setup mode serves — five numbered steps on one card, Back and Next under them, the
  // faults of a field under it as it is typed (the contract's patterns, lib/boxConfig.ts), the
  // generated secrets shown once in monospace with "generate again" and "print this" (the two
  // cards). The welcome step watches the box's button live (the public presence window) and
  // opens the password field once it was pressed. Apply shows the agent's per-item result
  // (ApplyProgress), then the done screen: reconnect to the staff wifi, open the box's address
  // and enrol the first device there with the admin password, with the certificate's state and
  // what to do when it does not arrive. The machine is lib/wizard.svelte.ts; this file lays it
  // out.
  import { onMount } from "svelte";
  import { language, t } from "../i18n/index.svelte.ts";
  import { CERT_PROVIDERS, UPLINK_KINDS } from "../lib/boxConfig.ts";
  import { WIZARD_STEPS } from "../lib/wizard.svelte.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { megabytes } from "../lib/boxUpdates.ts";
  import { copyText } from "../lib/copyText.ts";
  import { setCards } from "../lib/cards.svelte.ts";
  import type { BackupCopy } from "../sync/boxTypes.ts";
  import { boxErrorText } from "../sync/index.ts";
  import ApplyProgress from "../components/ApplyProgress.svelte";
  import Icon from "../components/Icon.svelte";

  const wizard = wizardOf();
  const drafts = wizard.drafts;
  const pairing = wizard.pairing;

  let setupPassword = $state("");
  let showSecrets = $state(true);

  const step = $derived(wizard.step());
  const faults = $derived(wizard.faults());
  const error = $derived(wizard.error());
  const errorText = $derived(error === null ? null : boxErrorText(error));
  const presenceOpen = $derived(wizard.presenceOpen());
  const scan = $derived(wizard.wifiScan());
  // No adapter in the UPLINK port (P5-32): wifi is not offered as the uplink.
  const noWifiAdapter = $derived(wizard.noWifiAdapter());
  const applyPhase = $derived(wizard.applyPhase());
  const certState = $derived(wizard.certState());
  const stick = $derived(wizard.stick());
  const stepNumber = $derived(wizard.stepNumber());
  const record = $derived(wizard.pendingChallenge());

  onMount(() => {
    void wizard.start();
    return () => wizard.stop();
  });

  function faultText(field: string): string | null {
    const fault = (faults as Record<string, string | undefined>)[field];
    return fault === undefined ? null : t(`box.invalid.${fault}`);
  }

  async function login(event: SubmitEvent) {
    event.preventDefault();
    if (await wizard.login(setupPassword)) {
      setupPassword = "";
    }
  }

  function submitStep(event: SubmitEvent) {
    event.preventDefault();
    if (step === "passwords") {
      void wizard.apply();
    } else {
      wizard.next();
    }
  }

  // The cards page shows what the wizard has so far (the passphrase at step 3; the passwords
  // and the backup key at step 5); printing is the operator's choice at either.
  function printCards() {
    setCards(wizard.cards());
    location.hash = hashFor("cards");
  }

  // The takeover (P5-12): the copies on the stick, the one picked, the backup key as typed.
  const takeover = wizard.takeover;
  let backupKeyText = $state("");
  const takeoverPhase = $derived(takeover.phase());
  const offer = $derived(takeover.offer());
  const chosen = $derived(takeover.copy());
  const takeoverError = $derived(takeover.error());

  function copyTime(copy: Pick<BackupCopy, "at"> | { newestAt: string }): string {
    const at = "at" in copy ? copy.at : copy.newestAt;
    return new Date(at).toLocaleString(language(), {
      dateStyle: "medium",
      timeStyle: "short",
    });
  }

  async function takeOver(event: SubmitEvent) {
    event.preventDefault();
    if (await takeover.submit(backupKeyText)) {
      // The key is not kept on the page a moment longer than it is needed.
      backupKeyText = "";
    }
  }

  // The TXT record's name or value onto the clipboard (P5-25); said under the record.
  let copied: "name" | "value" | null = $state(null);
  let copyFailed = $state(false);

  async function copyRecord(part: "name" | "value", text: string) {
    copyFailed = !(await copyText(text));
    copied = copyFailed ? null : part;
  }

  function pickNetwork(ssid: string) {
    drafts.uplinkSsid = ssid;
  }
</script>

<h1 class="visually-hidden">{t("portal.title")}</h1>

<div class="column">
  <section class="card wizard" aria-labelledby="portal-heading" data-portal data-wizard-step={step}>
    <h2 id="portal-heading" class="card-title">
      <span>{t("portal.title")}</span>
      {#if stepNumber !== null}
        <!-- A step outside the five (the takeover) has no number (P5-25). -->
        <span class="count" data-wizard-step-of>
          {t("box.wizard.stepOf", { n: stepNumber, total: WIZARD_STEPS.length })}
        </span>
      {/if}
    </h2>

    <!-- The five steps as a line of chips: the current one accent, the ones done grey with a
         check, the ones ahead plain. -->
    <ol class="steps" aria-label={t("box.wizard.steps")}>
      {#each WIZARD_STEPS as name, index (name)}
        {@const current = WIZARD_STEPS.indexOf(step)}
        {@const state =
          step === "apply" || step === "done"
            ? "done"
            : index < current
              ? "done"
              : index === current
                ? "current"
                : "ahead"}
        <li
          class="chip"
          class:chip-accent={state === "current"}
          aria-current={state === "current" ? "step" : undefined}
          data-step-state={state}
        >
          {#if state === "done"}<Icon name="check" />{/if}
          {index + 1} · {t(`box.wizard.step.${name}`)}
        </li>
      {/each}
    </ol>

    {#if step === "welcome"}
      <!-- 1. What this box is; the button, watched live before anyone logs in (the public
           presence window, P4-18); the admin card's setup passphrase once it was pressed. -->
      <form onsubmit={login} class="step">
        <p class="msg">{t("box.wizard.welcome.intro")}</p>
        <p class="msg">{t("box.wizard.welcome.what")}</p>
        {#if wizard.loggedIn()}
          <p
            class="msg msg-ok"
            role="status"
            data-presence={presenceOpen === true ? "open" : "closed"}
          >
            <Icon name="check" />{t("box.wizard.welcome.loggedIn")}
          </p>
        {:else if presenceOpen === true}
          <p class="msg msg-ok" role="status" data-presence="open">
            <Icon name="check" />{t("box.wizard.welcome.pressed")}
          </p>
        {:else if presenceOpen === false}
          <p class="msg msg-warn" role="status" data-presence="closed">
            <Icon name="warning" />{t("box.wizard.welcome.pressButton")}
          </p>
        {:else}
          <!-- The box has not answered yet: the window is unknown. -->
          <p class="msg" role="status" data-presence="unknown">
            <Icon name="update" />{t("box.wizard.welcome.waitingBox")}
          </p>
        {/if}
        {#if stick.kind !== "unknown"}
          <!-- The USB stick, before the takeover step is opened (P5-20): an adopted stick, how
               many copies it holds and the newest one's time. -->
          <div class="stick-line">
            <!-- While the box is asked the line counts, as the pairing's wait does; with no
                 answer it says after how long and what to do (P5-28). -->
            <p
              class="msg"
              class:msg-ok={stick.kind === "copies"}
              class:msg-warn={stick.kind === "refused" ||
                stick.kind === "unusable" ||
                stick.kind === "noAnswer"}
              role="status"
              data-wizard-stick={stick.kind}
            >
              <Icon
                name={stick.kind === "refused" || stick.kind === "noAnswer"
                  ? "warning"
                  : stick.kind === "reading"
                    ? "update"
                    : "storage"}
              />{stick.kind === "copies"
                ? t("box.wizard.welcome.stick.copies", {
                    n: stick.count,
                    at: copyTime(stick),
                    box: stick.boxName,
                  })
                : stick.kind === "reading"
                  ? t("box.wizard.welcome.stick.reading", {
                      waited: stick.waited,
                      max: stick.max,
                    })
                  : stick.kind === "noAnswer"
                    ? t("box.wizard.welcome.stick.noAnswer", { seconds: stick.waited })
                    : t(`box.wizard.welcome.stick.${stick.kind}`)}
            </p>
            {#if presenceOpen === true}
              <button
                type="button"
                class="btn btn-compact"
                disabled={stick.kind === "reading"}
                onclick={() => void wizard.readStick()}
                data-wizard-stick-read
              >
                <Icon name="retry" />{t("box.wizard.welcome.stick.read")}
              </button>
            {/if}
          </div>
        {/if}
        {#if !wizard.loggedIn()}
          <div class="field">
            <label for="setup-password">{t("box.wizard.welcome.setupPassword")}</label>
            <input
              id="setup-password"
              type="password"
              autocomplete="off"
              minlength="8"
              bind:value={setupPassword}
              disabled={!wizard.canLogin()}
              aria-describedby="setup-password-help"
            />
            <span class="field-help" id="setup-password-help">
              {t(
                presenceOpen === true
                  ? "box.wizard.welcome.setupPasswordHelp"
                  : "box.wizard.welcome.setupPasswordLocked",
              )}
            </span>
          </div>
        {/if}
        {#if errorText !== null}
          <!-- presence_required among them: the window closed between the poll and the login. -->
          <p class="msg msg-danger" role="alert" data-wizard-error={error?.code}>
            <Icon name="warning" />{errorText}
          </p>
        {/if}
        <div class="form-actions actions">
          {#if wizard.loggedIn()}
            <!-- The two ways on from the first screen: a new box, or a spare that takes over
                 from a backup stick (P5-12). -->
            <button
              type="button"
              class="btn"
              onclick={() => void takeover.open()}
              data-wizard-takeover
            >
              <Icon name="storage" />{t("box.wizard.welcome.takeOver")}
            </button>
            <span class="toolbar-end"></span>
            <button
              type="button"
              class="btn btn-primary"
              onclick={() => wizard.next()}
              data-wizard-new
            >
              {t("box.wizard.welcome.newBox")}
            </button>
          {:else}
            <button
              type="submit"
              class="btn btn-primary"
              disabled={setupPassword.length < 8 || !wizard.canLogin()}
            >
              {t("box.wizard.welcome.login")}
            </button>
          {/if}
        </div>
      </form>
    {:else if step === "takeover"}
      <!-- A spare box takes over from a backup stick (P5-12, docs/restore.md): the copies on
           the stick, the backup key from the admin card, and the box's own word on every check
           before it changes anything. -->
      <form onsubmit={takeOver} class="step" data-takeover={takeoverPhase}>
        <h3>{t("box.takeover.title")}</h3>
        <p class="msg">{t("box.takeover.intro")}</p>
        {#if takeoverPhase === "loading"}
          <p class="msg" role="status"><Icon name="update" />{t("box.takeover.loading")}</p>
        {:else if takeoverPhase === "running"}
          <p class="msg msg-ok" role="status" data-takeover-running>
            <Icon name="update" />{t("box.takeover.running", {
              name: chosen?.boxName ?? "",
              url: takeover.boxUrl(),
            })}
          </p>
          <p class="msg">
            {t("box.takeover.missing", { time: chosen === null ? "" : copyTime(chosen) })}
          </p>
        {:else if takeoverPhase === "done"}
          <p class="msg msg-ok" role="status" data-takeover-done>
            <Icon name="check" />{t("box.takeover.done", { url: takeover.boxUrl() })}
          </p>
          <p class="msg">
            {t("box.takeover.missing", { time: chosen === null ? "" : copyTime(chosen) })}
          </p>
          <p class="msg msg-warn"><Icon name="warning" />{t("box.takeover.oldBox")}</p>
        {:else if takeoverPhase === "failed"}
          <p class="msg msg-danger" role="alert" data-takeover-failed>
            <Icon name="warning" />{t("box.takeover.failed", { error: takeover.message() ?? "" })}
          </p>
          <div class="form-actions actions">
            <button type="button" class="btn" onclick={() => takeover.cancel()}>
              {t("box.wizard.back")}
            </button>
          </div>
        {:else}
          {#if offer === null}
            <!-- 403: the ten minutes after the press are over. -->
            <p class="msg msg-warn" role="status" data-takeover-offer="none">
              <Icon name="warning" />{t("box.takeover.noOffer")}
            </p>
          {:else if offer.stick === null}
            <p class="msg msg-warn" role="status" data-takeover-offer="no-stick">
              <Icon name="warning" />{t("box.takeover.noStick")}
            </p>
          {:else if offer.stick.state === "refused"}
            <!-- P5-19: the stick is in a blue port; the box reads nothing from it there. -->
            <p class="msg msg-warn" role="status" data-takeover-offer="refused">
              <Icon name="warning" />{t("box.backups.state.refused")}
            </p>
          {:else if offer.stick.state === "unusable"}
            <p class="msg msg-warn" role="status" data-takeover-offer="unusable">
              <Icon name="warning" />{t(
                `box.backups.unusable.${offer.stick.reason ?? "unreadable"}`,
              )}
            </p>
          {:else if offer.copies.length === 0}
            <p class="msg msg-warn" role="status" data-takeover-offer="empty">
              <Icon name="warning" />{t("box.takeover.noCopies")}
            </p>
          {:else}
            <div class="field" role="radiogroup" aria-labelledby="takeover-copies-label">
              <span class="field-label" id="takeover-copies-label">{t("box.takeover.copies")}</span>
              <div class="copies">
                {#each offer.copies as copy (copy.boxName + copy.id)}
                  <label class="check">
                    <input
                      type="radio"
                      name="takeover-copy"
                      checked={chosen?.id === copy.id && chosen.boxName === copy.boxName}
                      disabled={takeoverPhase === "sending"}
                      onchange={() => takeover.choose(copy)}
                      data-takeover-copy={copy.id}
                    />
                    {t("box.takeover.copy", {
                      time: copyTime(copy),
                      name: copy.boxName,
                      n: copy.entries,
                      size: megabytes(copy.sizeBytes) ?? 0,
                    })}
                  </label>
                {/each}
              </div>
              <span class="field-help">{t("box.takeover.copiesHelp")}</span>
            </div>
            <div class="field field-mono">
              <label for="takeover-key">{t("box.takeover.key")}</label>
              <textarea
                id="takeover-key"
                rows="3"
                autocomplete="off"
                autocapitalize="characters"
                spellcheck="false"
                bind:value={backupKeyText}
                disabled={takeoverPhase === "sending"}
                aria-describedby="takeover-key-help"
                data-takeover-key></textarea>
              <span class="field-help" id="takeover-key-help">{t("box.takeover.keyHelp")}</span>
            </div>
          {/if}
          {#if takeoverError !== null}
            <!-- The box names the file that failed; nothing was written. -->
            <p class="msg msg-danger" role="alert" data-takeover-error={takeoverError.code}>
              <Icon name="warning" />{boxErrorText(takeoverError)}
            </p>
          {/if}
          {#if takeoverPhase === "sending"}
            <p class="msg" role="status"><Icon name="update" />{t("box.takeover.checking")}</p>
          {/if}
          <div class="form-actions actions">
            <button
              type="button"
              class="btn"
              disabled={takeoverPhase === "sending"}
              onclick={() => takeover.cancel()}
              data-takeover-back
            >
              {t("box.wizard.back")}
            </button>
            <button
              type="button"
              class="btn"
              disabled={takeoverPhase === "sending"}
              onclick={() => void takeover.reload()}
            >
              <Icon name="retry" />{t("box.takeover.readAgain")}
            </button>
            <span class="toolbar-end"></span>
            <button
              type="submit"
              class="btn btn-primary"
              disabled={takeoverPhase === "sending" ||
                chosen === null ||
                backupKeyText.trim() === ""}
              data-takeover-submit
            >
              {t("box.takeover.submit")}
            </button>
          </div>
        {/if}
      </form>
    {:else if step === "association"}
      <!-- 2. The association and the box name. -->
      <form onsubmit={submitStep} class="step">
        <p class="msg">{t("box.wizard.association.intro")}</p>
        <div class="field">
          <label for="association-name">{t("box.wizard.association.name")}</label>
          <input
            id="association-name"
            type="text"
            maxlength="64"
            required
            bind:value={drafts.associationName}
            aria-invalid={faultText("associationName") !== null}
          />
          <span class="field-help">{t("box.wizard.association.nameHelp")}</span>
          {#if faultText("associationName") !== null}
            <span class="field-error"><Icon name="warning" />{faultText("associationName")}</span>
          {/if}
        </div>
        <div class="field">
          <label for="box-name">{t("box.wizard.association.boxName")}</label>
          <div class="field-line">
            <input
              id="box-name"
              type="text"
              maxlength="32"
              required
              autocapitalize="off"
              spellcheck="false"
              bind:value={drafts.boxName}
              aria-invalid={faultText("boxName") !== null}
            />
            <span class="row-meta host">.box.{wizard.domain()}</span>
          </div>
          <span class="field-help">
            {t("box.wizard.association.boxNameHelp", { url: wizard.boxUrl() })}
          </span>
          {#if faultText("boxName") !== null}
            <span class="field-error"><Icon name="warning" />{faultText("boxName")}</span>
          {:else if drafts.boxName !== ""}
            <span class="msg" data-box-name-provisional>
              {t("box.wizard.association.provisional")}
            </span>
          {/if}
        </div>
        {@render actions()}
      </form>
    {:else if step === "wifi"}
      <!-- 3. The staff wifi: SSID and the generated passphrase, shown once. -->
      <form onsubmit={submitStep} class="step">
        <p class="msg">{t("box.wizard.wifi.intro")}</p>
        <div class="field">
          <label for="wifi-ssid">{t("box.wizard.wifi.ssid")}</label>
          <input
            id="wifi-ssid"
            type="text"
            maxlength="32"
            required
            bind:value={drafts.ssid}
            aria-invalid={faultText("ssid") !== null}
          />
          <span class="field-help">{t("box.wizard.wifi.ssidHelp")}</span>
          {#if faultText("ssid") !== null}
            <span class="field-error"><Icon name="warning" />{faultText("ssid")}</span>
          {/if}
        </div>
        <div class="field field-mono">
          <label for="wifi-passphrase">{t("box.wizard.wifi.passphrase")}</label>
          <div class="field-line">
            <input
              id="wifi-passphrase"
              type="text"
              class="secret"
              readonly
              value={drafts.passphrase}
              data-secret="passphrase"
            />
            <button type="button" class="btn" onclick={() => wizard.generatePassphrase()}>
              <Icon name="retry" />{t("box.wizard.generateAgain")}
            </button>
          </div>
          <span class="field-help">{t("box.wizard.wifi.passphraseHelp")}</span>
          {#if faultText("passphrase") !== null}
            <span class="field-error"><Icon name="warning" />{faultText("passphrase")}</span>
          {/if}
        </div>
        <p class="msg msg-warn"><Icon name="warning" />{t("box.wizard.shownOnce")}</p>
        {@render actions(true)}
      </form>
    {:else if step === "uplink"}
      <!-- 4. The uplink: none, wifi (the agent's scan or a typed SSID), Ethernet, tethering, LTE. -->
      <form onsubmit={submitStep} class="step">
        <p class="msg">{t("box.wizard.uplink.intro")}</p>
        <div class="field" role="radiogroup" aria-labelledby="uplink-kind-label">
          <span class="field-label" id="uplink-kind-label">{t("box.wizard.uplink.kind")}</span>
          <div class="options">
            {#each UPLINK_KINDS as kind (kind)}
              <label class="check">
                <input
                  type="radio"
                  name="uplink-kind"
                  value={kind}
                  bind:group={drafts.uplinkKind}
                  disabled={kind === "wifi" && noWifiAdapter && drafts.uplinkKind !== "wifi"}
                />
                {t(`box.uplink.kind.${kind}`)}
              </label>
            {/each}
          </div>
          <span class="field-help">{t(`box.wizard.uplink.help.${drafts.uplinkKind}`)}</span>
          {#if faultText("uplinkKind") !== null}
            <span class="field-error" data-no-wifi-adapter>
              <Icon name="warning" />{faultText("uplinkKind")}
            </span>
          {:else if noWifiAdapter}
            <span class="field-help" data-no-wifi-adapter>{t("box.invalid.noWifiAdapter")}</span>
          {/if}
        </div>
        {#if drafts.uplinkKind === "wifi"}
          {#if scan.length > 0}
            <div class="field">
              <span class="field-label">{t("box.wizard.uplink.scan")}</span>
              <ul class="scan" data-wifi-scan>
                {#each scan as network (network.ssid)}
                  <li>
                    <button
                      type="button"
                      class="btn btn-compact"
                      class:btn-primary={network.ssid === drafts.uplinkSsid}
                      onclick={() => pickNetwork(network.ssid)}
                    >
                      {network.ssid}{#if network.signal !== null && network.signal !== undefined}
                        <span class="row-meta">{network.signal} dBm</span>{/if}
                    </button>
                  </li>
                {/each}
              </ul>
            </div>
          {:else}
            <p class="msg">{t("box.wizard.uplink.noScan")}</p>
          {/if}
          <div class="field">
            <label for="uplink-ssid">{t("box.wizard.uplink.ssid")}</label>
            <input
              id="uplink-ssid"
              type="text"
              maxlength="32"
              bind:value={drafts.uplinkSsid}
              aria-invalid={faultText("uplinkSsid") !== null}
            />
            {#if faultText("uplinkSsid") !== null}
              <span class="field-error"><Icon name="warning" />{faultText("uplinkSsid")}</span>
            {/if}
          </div>
          <div class="field">
            <label for="uplink-passphrase">{t("box.wizard.uplink.passphrase")}</label>
            <input
              id="uplink-passphrase"
              type="password"
              autocomplete="off"
              maxlength="63"
              bind:value={drafts.uplinkPassphrase}
              aria-invalid={faultText("uplinkPassphrase") !== null}
            />
            {#if faultText("uplinkPassphrase") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText("uplinkPassphrase")}
              </span>
            {/if}
          </div>
        {:else if drafts.uplinkKind === "lte"}
          <div class="field">
            <label for="uplink-apn">{t("box.wizard.uplink.apn")}</label>
            <input
              id="uplink-apn"
              type="text"
              maxlength="63"
              autocapitalize="off"
              bind:value={drafts.apn}
              aria-invalid={faultText("apn") !== null}
            />
            <span class="field-help">{t("box.wizard.uplink.apnHelp")}</span>
            {#if faultText("apn") !== null}
              <span class="field-error"><Icon name="warning" />{faultText("apn")}</span>
            {/if}
          </div>
        {/if}
        {@render actions()}
      </form>
    {:else if step === "passwords"}
      <!-- 5. The two passwords, shown once; the pairing code; the certificate. -->
      <form onsubmit={submitStep} class="step">
        <p class="msg">{t("box.wizard.passwords.intro")}</p>
        <div class="fields">
          <div class="field field-mono">
            <label for="staff-password">{t("box.wizard.passwords.staff")}</label>
            <input
              id="staff-password"
              type={showSecrets ? "text" : "password"}
              class="secret"
              readonly
              value={drafts.staffPassword}
              data-secret="staffPassword"
            />
            <span class="field-help">{t("box.wizard.passwords.staffHelp")}</span>
          </div>
          <div class="field field-mono">
            <label for="admin-password">{t("box.wizard.passwords.admin")}</label>
            <input
              id="admin-password"
              type={showSecrets ? "text" : "password"}
              class="secret"
              readonly
              value={drafts.adminPassword}
              data-secret="adminPassword"
            />
            <span class="field-help">{t("box.wizard.passwords.adminHelp")}</span>
          </div>
        </div>
        <div class="form-actions">
          <button type="button" class="btn" onclick={() => wizard.generatePasswords()}>
            <Icon name="retry" />{t("box.wizard.generateAgain")}
          </button>
          <button
            type="button"
            class="btn"
            aria-pressed={!showSecrets}
            onclick={() => (showSecrets = !showSecrets)}
          >
            {t(showSecrets ? "box.wizard.hideSecrets" : "box.wizard.showSecrets")}
          </button>
          <button type="button" class="btn" onclick={printCards}>
            <Icon name="print" />{t("box.wizard.printCards")}
          </button>
        </div>
        <p class="msg msg-warn"><Icon name="warning" />{t("box.wizard.shownOnce")}</p>

        <!-- The backup key (P5-12): made here, its public half goes to the box, its private
             half onto the admin card and nowhere else. -->
        <h3>{t("box.wizard.backupKey.title")}</h3>
        <p class="msg">{t("box.wizard.backupKey.intro")}</p>
        <div class="field field-mono">
          <label for="backup-key">{t("box.wizard.backupKey.key")}</label>
          <input
            id="backup-key"
            type={showSecrets ? "text" : "password"}
            class="secret"
            readonly
            value={wizard.backupKey()?.identity ?? ""}
            data-secret="backupKey"
          />
          <span class="field-help">{t("box.wizard.backupKey.help")}</span>
        </div>

        <h3>{t("box.wizard.pairing.title")}</h3>
        <p class="msg">{t("box.wizard.pairing.intro")}</p>
        <p class="msg" data-pair-advice="first">{t("box.wizard.pairing.association")}</p>
        <div class="fields">
          <div class="field">
            <label for="pairing-url">{t("box.wizard.pairing.url")}</label>
            <input
              id="pairing-url"
              type="url"
              bind:value={pairing.url}
              aria-invalid={faultText("pairingUrl") !== null}
            />
            {#if faultText("pairingUrl") !== null}
              <span class="field-error"><Icon name="warning" />{faultText("pairingUrl")}</span>
            {/if}
          </div>
          <div class="field field-mono">
            <label for="pairing-code">{t("box.wizard.pairing.code")}</label>
            <input
              id="pairing-code"
              type="text"
              maxlength="16"
              autocapitalize="characters"
              spellcheck="false"
              bind:value={pairing.code}
              aria-invalid={faultText("pairingCode") !== null}
            />
            <span class="field-help">{t("box.wizard.pairing.codeHelp")}</span>
            {#if faultText("pairingCode") !== null}
              <span class="field-error"><Icon name="warning" />{faultText("pairingCode")}</span>
            {/if}
          </div>
        </div>

        <h3>{t("box.wizard.certificate.title")}</h3>
        <p class="msg">{t("box.wizard.certificate.intro")}</p>
        <div class="field" role="radiogroup" aria-labelledby="cert-provider-label">
          <span class="field-label" id="cert-provider-label">
            {t("box.wizard.certificate.provider")}
          </span>
          <div class="options">
            {#each CERT_PROVIDERS as provider (provider)}
              <label class="check">
                <input
                  type="radio"
                  name="cert-provider"
                  value={provider}
                  bind:group={drafts.certProvider}
                />
                {t(`box.cert.provider.${provider}`)}
              </label>
            {/each}
          </div>
          <span class="field-help">{t(`box.wizard.certificate.help.${drafts.certProvider}`)}</span>
        </div>
        {#if drafts.certProvider !== "manual"}
          <div class="field field-mono">
            <label for="cert-token">{t("box.wizard.certificate.token")}</label>
            <input
              id="cert-token"
              type="password"
              autocomplete="off"
              maxlength="256"
              bind:value={drafts.certToken}
              aria-invalid={faultText("certToken") !== null}
            />
            <span class="field-help">{t("box.wizard.certificate.tokenHelp")}</span>
            {#if faultText("certToken") !== null}
              <span class="field-error"><Icon name="warning" />{faultText("certToken")}</span>
            {/if}
          </div>
        {/if}
        <div class="field">
          <label for="cert-email">{t("box.wizard.certificate.email")}</label>
          <input
            id="cert-email"
            type="email"
            autocomplete="off"
            maxlength="254"
            bind:value={drafts.certEmail}
            aria-invalid={faultText("certEmail") !== null}
          />
          <span class="field-help">{t("box.wizard.certificate.emailHelp")}</span>
          {#if faultText("certEmail") !== null}
            <span class="field-error"><Icon name="warning" />{faultText("certEmail")}</span>
          {/if}
        </div>
        {@render actions(false, true)}
      </form>
    {:else}
      <!-- Apply, then done: the per-item result, the pairing, the switch and the certificate. -->
      <div class="step" data-wizard-apply>
        <ApplyProgress phase={applyPhase} result={wizard.applyResult()} error={errorText} />
        {#if applyPhase === "saving" || applyPhase === "applying" || applyPhase === "reconnecting"}
          <!-- Said before the wifi goes (P5-35): which network to join, and that this page
               carries on by itself once the box answers again. -->
          <p class="msg msg-warn" role="status" data-wizard-rejoin>
            <Icon name="warning" />{t("box.wizard.apply.rejoin", { ssid: drafts.ssid })}
          </p>
        {/if}
        {#if applyPhase === "failed"}
          <div class="form-actions actions">
            <button type="button" class="btn" onclick={() => wizard.back()}>
              {t("box.wizard.back")}
            </button>
            <button type="button" class="btn btn-primary" onclick={() => void wizard.apply()}>
              {t("box.wizard.applyAgain")}
            </button>
          </div>
        {/if}
        {#if pairing.code !== "" && (applyPhase === "pairing" || step === "done")}
          <h3>{t("box.wizard.pairing.title")}</h3>
          {#if wizard.pairResult() !== null}
            <p class="msg msg-ok" role="status" data-pairing="ok">
              <Icon name="check" />{t(
                wizard.pairResult()?.associationAdopted === true
                  ? "box.peers.pairedAdopted"
                  : "box.wizard.pairing.paired",
                { name: wizard.pairResult()?.name ?? "" },
              )}
            </p>
          {:else if wizard.pairError() !== null}
            <p class="msg msg-danger" role="alert" data-pairing="failed">
              <Icon name="warning" />{wizard.pairError()?.code === "uplink_down"
                ? t("box.wizard.pairing.uplinkTimeout", {
                    seconds: wizard.pairingWaitedSeconds(),
                  })
                : boxErrorText(wizard.pairError())}
            </p>
            <div class="form-actions">
              <button
                type="button"
                class="btn"
                disabled={wizard.busy()}
                onclick={() => void wizard.retryPairing()}
              >
                <Icon name="retry" />{t("box.wizard.pairing.retry")}
              </button>
            </div>
          {:else}
            <!-- How long it has waited, and how long it waits at most. -->
            <p class="msg" role="status" data-pairing="waiting">
              <Icon name="update" />{t("box.wizard.pairing.waitingUplink", {
                waited: wizard.pairingWaitedSeconds(),
                max: wizard.pairingWaitSeconds(),
              })}
            </p>
          {/if}
        {/if}
        {#if step === "done"}
          <h3>{t("box.wizard.done.title")}</h3>
          {#if wizard.resumed() && !wizard.modeSwitched()}
            <!-- Opened here on load (P5-35): the box had applied a configuration. Setting it up
                 again is one click away. -->
            <div class="resumed" data-wizard-resumed>
              <p class="msg">{t("box.wizard.done.resumed")}</p>
              <button
                type="button"
                class="btn"
                onclick={() => wizard.setUpAgain()}
                data-wizard-again
              >
                <Icon name="retry" />{t("box.wizard.setUpAgain")}
              </button>
            </div>
          {/if}
          {#if wizard.modeSwitched()}
            <!-- The step after the certificate (P5-35): this page's address now redirects to the
                 box's own name, so the one thing left is the link there. -->
            <p class="msg msg-ok" role="status" data-wizard-done="operational">
              <Icon name="check" /><span>
                {t("box.wizard.done.operational")}
                <a href={wizard.boxUrl()} data-wizard-open>{wizard.boxUrl()}</a>
              </span>
            </p>
          {:else}
            <p class="msg msg-ok" data-wizard-done="setup">
              <Icon name="check" />{t("box.wizard.done.switching", {
                ssid: drafts.ssid,
                url: wizard.boxUrl(),
              })}
            </p>
          {/if}
          <dl class="dl">
            <dt>{t("box.wizard.done.uplink")}</dt>
            <dd data-done-uplink={wizard.uplinkUp() ? "up" : "down"}>
              {#if drafts.uplinkKind === "none"}
                {t("box.wizard.done.uplinkNone")}
              {:else if wizard.uplinkUp()}
                {t("box.wizard.done.uplinkUp")}
              {:else}
                {t("box.wizard.done.uplinkDown")}
              {/if}
            </dd>
            <dt>{t("box.wizard.done.certificate")}</dt>
            <dd data-done-cert={certState}>{t(`box.wizard.done.cert.${certState}`)}</dd>
            <dt>{t("box.wizard.done.mode")}</dt>
            <dd data-done-mode={wizard.modeSwitched() ? "operational" : "setup"}>
              {t(
                wizard.modeSwitched()
                  ? "box.wizard.done.modeOperational"
                  : "box.wizard.done.modeSetup",
              )}
            </dd>
          </dl>
          {#if record !== null}
            <!-- The manual provider (P5-25): the record the box waits for, as soon as its status
                 names it — the same field Settings → Box and the status page show. -->
            <div class="record" data-done-record>
              <p class="msg msg-warn"><Icon name="warning" />{t("box.cert.pending.help")}</p>
              <div class="field field-mono">
                <label for="record-name">{t("box.cert.pending.name")}</label>
                <div class="field-line">
                  <input
                    id="record-name"
                    type="text"
                    readonly
                    value={record.name}
                    data-record-name
                  />
                  <button
                    type="button"
                    class="btn"
                    onclick={() => void copyRecord("name", record.name)}
                    data-record-copy="name"
                  >
                    {t("box.wizard.done.record.copy")}
                  </button>
                </div>
              </div>
              <div class="field field-mono">
                <span class="field-label">{t("box.cert.pending.type")}</span>
                <code>TXT</code>
              </div>
              <div class="field field-mono">
                <label for="record-value">{t("box.cert.pending.value")}</label>
                <div class="field-line">
                  <input
                    id="record-value"
                    type="text"
                    readonly
                    value={record.value}
                    data-record-value
                  />
                  <button
                    type="button"
                    class="btn"
                    onclick={() => void copyRecord("value", record.value)}
                    data-record-copy="value"
                  >
                    {t("box.wizard.done.record.copy")}
                  </button>
                </div>
              </div>
              {#if copied !== null}
                <p class="msg msg-ok" role="status" data-record-copied={copied}>
                  <Icon name="check" />{t(`box.wizard.done.record.copied.${copied}`)}
                </p>
              {:else if copyFailed}
                <p class="msg msg-warn" role="status">
                  <Icon name="warning" />{t("box.wizard.done.record.copyFailed")}
                </p>
              {/if}
              <p class="msg">
                {t("box.cert.pending.since", { at: copyTime({ at: record.since }) })}
              </p>
            </div>
          {:else if certState === "manual"}
            <p class="msg" role="status" data-done-record="waiting">
              <Icon name="update" />{t("box.wizard.done.record.waiting")}
            </p>
          {/if}
          {#if certState !== "issued" && record === null}
            <p class="msg msg-warn"><Icon name="warning" />{t("box.wizard.done.certHelp")}</p>
          {/if}
          <!-- The contract's first-device rule: the wizard enrolled nobody. -->
          <h3>{t("box.wizard.done.firstDeviceTitle")}</h3>
          <ol class="first-device" data-first-device>
            <li>{t("box.wizard.done.firstDevice.open", { url: wizard.boxUrl() })}</li>
            <li>{t("box.wizard.done.firstDevice.enrol")}</li>
            <li>{t("box.wizard.done.firstDevice.vouch")}</li>
          </ol>
          <div class="form-actions actions">
            <button type="button" class="btn" onclick={printCards}>
              <Icon name="print" />{t("box.wizard.printCards")}
            </button>
          </div>
        {/if}
      </div>
    {/if}
  </section>
</div>

{#snippet actions(withPrint = false, apply = false)}
  {#if errorText !== null}
    <p class="msg msg-danger" role="alert" data-wizard-error={error?.code}>
      <Icon name="warning" />{errorText}
    </p>
  {/if}
  <div class="form-actions actions">
    <button type="button" class="btn" onclick={() => wizard.back()}>{t("box.wizard.back")}</button>
    {#if withPrint}
      <button type="button" class="btn" onclick={printCards}>
        <Icon name="print" />{t("box.wizard.printCards")}
      </button>
    {/if}
    <span class="toolbar-end"></span>
    <button type="submit" class="btn btn-primary" disabled={!wizard.canProceed()} data-wizard-next>
      {t(apply ? "box.wizard.apply" : "box.wizard.next")}
    </button>
  </div>
{/snippet}

<style>
  /* Layout only. */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    max-width: 44rem;
  }

  .wizard {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .wizard .card-title {
    margin-bottom: 0;
  }

  .steps {
    display: flex;
    flex-wrap: wrap;
    gap: var(--s-2);
    margin: 0;
    padding: 0;
    list-style: none;
  }

  .step {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .stick-line {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--s-2) var(--s-3);
  }

  .step h3 {
    margin: var(--s-3) 0 0;
  }

  .copies {
    display: flex;
    flex-direction: column;
    gap: var(--s-1);
  }

  .fields {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(16rem, 1fr));
    gap: var(--s-4);
    align-items: start;
  }

  .field {
    max-width: 32rem;
  }

  .options {
    display: flex;
    flex-wrap: wrap;
    gap: 0 var(--s-5);
  }

  .host {
    align-self: center;
    white-space: nowrap;
  }

  .scan {
    display: flex;
    flex-wrap: wrap;
    gap: var(--s-2);
    margin: 0;
    padding: 0;
    list-style: none;
  }

  .resumed {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--s-2) var(--s-3);
  }

  .record {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .first-device {
    display: flex;
    flex-direction: column;
    gap: var(--s-2);
    margin: 0;
    padding-left: var(--s-5);
  }

  .msg {
    margin: 0;
  }

  .actions {
    margin-top: var(--s-2);
  }
</style>
