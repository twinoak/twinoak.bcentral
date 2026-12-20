<script lang="ts">
  // Settings → Box (P4-10, `#/box`, operational mode, admin): the wizard's sections as cards
  // with the current values from `/box/config` and `/box/status`, Apply per card — each Apply
  // saves the whole configuration with that card's fields changed (PUT /box/config) and asks the
  // agent to apply it (POST /box/apply), the per-item result under the card — and the rest of
  // the portal: the status page first, the versions and Download status, the certificate's
  // facts, the devices with the password changes (components/DevicesCard.svelte), the peers with
  // pairing and Sync now, SSH with a pasted public key, reboot, and the factory reset with the
  // typed confirmation, the presence window (contract: 403 presence_required without the
  // button) and a fresh export or the typed "uden eksport" (P5-03, lib/boxGuards.svelte.ts, as
  // is "Renew now" asking twice with many days left). The rules are lib/boxConfig.ts's; the
  // refusals read through boxErrorText.
  import { untrack } from "svelte";
  import { t, language } from "../i18n/index.svelte.ts";
  import {
    CERT_PROVIDERS,
    DISPLAY_LANGUAGES,
    DISPLAY_MODELS,
    DISPLAY_ROTATIONS,
    UPS_LOSS_GPIO,
    customGpio,
    upsChoice,
    withUps,
    UPLINK_KINDS,
    boxUrl,
    checkAssociation,
    checkCertificate,
    checkPairingCode,
    checkPairingUrl,
    checkSystem,
    checkUplink,
    checkWifi,
    DEFAULT_DOMAIN,
    draftsFrom,
    emptyDrafts,
    hasFaults,
    internetHubUrl,
    toBoxConfig,
    type ConfigDrafts,
    type Faults,
    type UpsChoice,
  } from "../lib/boxConfig.ts";
  import {
    RENEW_AGAIN_MS,
    RESET_PHRASE,
    WITHOUT_EXPORT_PHRASE,
    exportIsFresh,
    lastExportAt,
    renewalAllowed,
    resetAllowed,
  } from "../lib/boxGuards.svelte.ts";
  import { certChip, formatAt, peerOutcomeText, takeoverSentenceKey } from "../lib/boxStatus.ts";
  import { generateBackupKey } from "../lib/backupKey.ts";
  import { generateSecret } from "../lib/generate.ts";
  import { cardDate, setCards } from "../lib/cards.svelte.ts";
  import { hashFor } from "../lib/router.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import type { ApplyPhase } from "../lib/wizard.svelte.ts";
  import { exportJournal } from "../store/index.ts";
  import {
    pairingAdvice,
    type ApplyResult,
    type HubVersion,
    type PairPreview,
    type Peer,
  } from "../sync/boxTypes.ts";
  import { boxErrorText, boxPortal, isAdmin, onBox, sync } from "../sync/index.ts";
  import ApplyProgress from "../components/ApplyProgress.svelte";
  import BackupsCard from "../components/BackupsCard.svelte";
  import BoxUpdatesCard from "../components/BoxUpdatesCard.svelte";
  import DevicesCard from "../components/DevicesCard.svelte";
  import Icon from "../components/Icon.svelte";

  type CardName =
    "association" | "wifi" | "uplink" | "certificate" | "system" | "display" | "power";

  // How long the typed address rests before the box is asked to read that hub's identity.
  const PREVIEW_DELAY_MS = 500;

  const drafts: ConfigDrafts = $state(emptyDrafts());
  let loaded = $state(false);
  let configMissing = $state(false);
  let loadError: string | null = $state(null);
  let domain = $state(DEFAULT_DOMAIN);
  let version: HubVersion | null = $state.raw(null);
  let peers: Peer[] | null = $state.raw(null);
  let peersError: string | null = $state(null);
  // The card whose Apply runs or ran last, its phase and result.
  let applying: CardName | null = $state(null);
  let applyPhase: ApplyPhase = $state("idle");
  let applyResult: ApplyResult | null = $state.raw(null);
  let applyError: string | null = $state(null);
  let busy = $state(false);
  // Pairing, reboot and factory reset.
  let pairUrl = $state("");
  // The address field is filled in once with the internet hub's address under the box's domain,
  // and drawn only after that (P5-38): the page never writes into a field somebody may already
  // be typing in. Before, the form was there while the domain was still being read, and an
  // address typed in that moment got the prefill in front of it
  // ("https://hub.bcentral.dkhttps://…", an address no pairing accepts). True once the load has
  // read the domain or failed; a later load leaves the field alone.
  let pairReady = $state(false);
  let pairCode = $state("");
  let pairError: string | null = $state(null);
  // What a pairing with the typed hub would do to this box's association id (P5-15): asked of
  // the box (POST /peers/pair/preview) once the address is one, and again when it changes.
  let pairPreview: PairPreview | null = $state.raw(null);
  let pairPreviewError: string | null = $state(null);
  let actionError: string | null = $state(null);
  let rebootAsked = $state(false);
  let resetConfirm = $state("");
  let resetWithoutExport = $state("");
  let resetDone = $state(false);
  let exportError: string | null = $state(null);
  // "Renew now" (P4-18): the refusal's sentence, and the time the box took the request.
  let renewError: string | null = $state(null);
  let renewStartedAt: string | null = $state(null);
  // The first press with more than sixty days left (ms); a second within a minute goes through.
  let renewAskedAt: number | null = $state(null);
  // Ticks once a second: the export and the first press expire on screen.
  let nowMs = $state(Date.now());

  const status = $derived(boxPortal.status());
  const admin = $derived(isAdmin());
  const here = $derived(onBox());
  const cert = $derived(status === null ? null : certChip(status.cert));
  const presenceOpen = $derived(status?.presence.open ?? false);
  // No adapter in the UPLINK port (P5-32): wifi is not offered as the uplink.
  const noWifiAdapter = $derived(status?.uplink?.wifiAdapter === false);
  const daysLeft = $derived(status?.cert?.daysLeft ?? null);
  const renewAsked = $derived(renewAskedAt !== null && nowMs - renewAskedAt <= RENEW_AGAIN_MS);
  const exportFresh = $derived(exportIsFresh(lastExportAt(), nowMs));
  const faults = $derived({
    association: checkAssociation(drafts),
    wifi: checkWifi(drafts),
    uplink: checkUplink(drafts, status?.uplink?.wifiAdapter),
    certificate: checkCertificate(drafts, true),
    system: checkSystem(drafts),
    display: {},
    power: {},
  });
  // The UPS (P5-20): the choice as the drafts hold it, and a pin set by hand as it was read —
  // shown as a third line and put back when it is chosen again.
  let readCustom: number | null = $state(null);
  const ups = $derived(upsChoice(drafts.kept.power));
  function chooseUps(choice: UpsChoice) {
    drafts.kept = { ...drafts.kept, power: withUps(drafts.kept.power, choice, readCustom) };
  }
  // The takeover this box did (P5-12, P5-19): the hub's block, and the copy from the agent's.
  const takeover = $derived(status?.takeover ?? null);
  const takeoverCopy = $derived(status?.backup?.takeover?.copy ?? null);
  const pairFaults = $derived({
    url: pairUrl === "" ? null : checkPairingUrl(pairUrl),
    code: pairCode === "" ? null : checkPairingCode(pairCode),
  });
  const advice = $derived(pairPreview === null ? null : pairingAdvice(pairPreview));
  // A box with a journal cannot join another association: the pairing would be refused.
  const canPair = $derived(
    pairUrl !== "" &&
      pairCode !== "" &&
      pairFaults.url === null &&
      pairFaults.code === null &&
      advice !== "cannot" &&
      !busy,
  );

  async function previewPairing(url: string) {
    try {
      const preview = await boxPortal.previewPairing(url);
      if (pairUrl === url) {
        pairPreview = preview;
        pairPreviewError = null;
      }
    } catch (failure) {
      if (pairUrl === url) {
        pairPreview = null;
        pairPreviewError = boxErrorText(failure);
      }
    }
  }

  // The pairing card is drawn whether or not the configuration above it has been read, so its
  // advice does not wait for that either (P5-38): a load that failed or is still under way
  // (GET /box/config, the identity, /version) must not leave a typed address without its answer.
  $effect(() => {
    const url = pairUrl;
    if (!admin || url === "" || checkPairingUrl(url) !== null) {
      pairPreview = null;
      pairPreviewError = null;
      return;
    }
    const timer = setTimeout(() => void previewPairing(url), PREVIEW_DELAY_MS);
    return () => clearTimeout(timer);
  });

  function faultText(faultsOf: Faults, field: keyof ConfigDrafts): string | null {
    const fault = faultsOf[field];
    return fault === undefined ? null : t(`box.invalid.${fault}`);
  }

  function formatInstant(iso: string | null | undefined): string {
    if (iso === null || iso === undefined) {
      return t("box.status.none");
    }
    return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
  }

  async function load() {
    loadError = null;
    try {
      const config = await boxPortal.getConfig();
      if (config === null) {
        configMissing = true;
      } else {
        Object.assign(drafts, draftsFrom(config));
        readCustom = customGpio(config.power);
      }
      const identity = await boxPortal.identity();
      if (typeof identity.domain === "string" && identity.domain !== "") {
        domain = identity.domain;
      }
      if (!pairReady) {
        pairUrl = internetHubUrl(domain);
      }
      // From here the address field is drawn and is the admin's alone (below).
      pairReady = true;
      version = await boxPortal.version();
      loaded = true;
    } catch (failure) {
      loadError = boxErrorText(failure);
    } finally {
      pairReady = true;
    }
    await loadPeers();
    void boxPortal.refreshStatus();
  }

  async function loadPeers() {
    peersError = null;
    try {
      peers = await boxPortal.listPeers();
    } catch (failure) {
      peersError = boxErrorText(failure);
    }
  }

  // The page may be opened before the first round has made the box the active hub (a direct
  // load of #/box): the configuration is read as soon as a box answers, and again after a
  // failure when the connection comes back.
  let loading = false;
  $effect(() => {
    const active = sync.activeHub();
    const client = sync.activeClient();
    if (
      active === null ||
      active.role !== "box" ||
      client === null ||
      untrack(() => loaded || loading)
    ) {
      return;
    }
    loading = true;
    void load().finally(() => {
      loading = false;
    });
  });

  $effect(() => {
    boxPortal.listRevision();
    if (sync.activeClient() !== null) {
      void loadPeers();
    }
  });

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  // One card's Apply: the whole configuration with this card's fields as typed, then the agent.
  async function applyCard(card: CardName) {
    if (hasFaults(faults[card]) || busy) {
      return;
    }
    busy = true;
    applying = card;
    applyError = null;
    applyResult = null;
    try {
      applyPhase = "saving";
      await boxPortal.putConfig(toBoxConfig(drafts));
      applyPhase = "applying";
      applyResult = await boxPortal.apply();
      applyPhase = "watching";
      configMissing = false;
      drafts.certToken = "";
      showToast(t("box.card.applied"));
    } catch (failure) {
      applyPhase = "failed";
      applyError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  // The cards as far as this page knows them: the passwords and the backup key were shown
  // once, in the wizard (or when a new backup key was made), and are blanks here.
  function printCards() {
    setCards({
      associationName: drafts.associationName,
      boxName: drafts.boxName,
      boxUrl: boxUrl(drafts.boxName, domain),
      ssid: drafts.ssid,
      passphrase: drafts.passphrase === "" ? null : drafts.passphrase,
      staffPassword: null,
      setupPassword: null,
      adminPassword: null,
      backupKey: madeBackupKey,
      printedOn: cardDate(Date.now()),
    });
    location.hash = hashFor("cards");
  }

  // A new backup key (P5-12), for a box set up before the key existed or one whose admin card
  // is lost: made in this browser, its public half saved and applied — the configuration as
  // the box has it, not as the cards on this page are typed — and its private half kept on
  // this page only, for the admin card, until the page is left. Copies written before it stay
  // readable with the old card alone.
  let madeBackupKey: string | null = $state(null);
  let keyBusy = $state(false);
  let keyError: string | null = $state(null);

  async function newBackupKey() {
    if (keyBusy || busy) {
      return;
    }
    keyBusy = true;
    keyError = null;
    try {
      const config = await boxPortal.getConfig();
      if (config === null) {
        keyError = t("box.backups.noConfig");
        return;
      }
      const key = await generateBackupKey();
      const backups = { ...config.backups, recipient: key.recipient };
      await boxPortal.putConfig({ ...config, backups });
      await boxPortal.apply();
      drafts.kept = { ...drafts.kept, backups };
      madeBackupKey = key.identity;
      showToast(t("box.backups.keySaved"));
    } catch (failure) {
      keyError = boxErrorText(failure);
    } finally {
      keyBusy = false;
    }
  }

  async function pair() {
    if (!canPair) {
      return;
    }
    busy = true;
    pairError = null;
    try {
      const peer = await boxPortal.pair(pairUrl, pairCode);
      pairCode = "";
      showToast(
        t(peer.associationAdopted === true ? "box.peers.pairedAdopted" : "box.peers.paired", {
          name: peer.name,
        }),
      );
      await loadPeers();
      // The box may have taken the internet hub's association id: this device reads the box
      // again (sync client), and the card what a pairing would do now.
      void sync.syncNow();
      void previewPairing(pairUrl);
    } catch (failure) {
      pairError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  // The line beside "Renew now": the days left, and Let's Encrypt's limit.
  function renewText(): string {
    const limit = t("box.cert.renewLimit");
    return daysLeft === null || daysLeft < 0
      ? limit
      : `${t("box.cert.renewDays", { n: daysLeft })} ${limit}`;
  }

  // POST /box/certificate/renew: the agent runs lego now; the card's rows move when it is done.
  // With more than sixty days left the first press only asks.
  async function renewNow() {
    const pressedAt = Date.now();
    if (!renewalAllowed(daysLeft, renewAskedAt, pressedAt)) {
      renewAskedAt = pressedAt;
      return;
    }
    renewAskedAt = null;
    busy = true;
    renewError = null;
    try {
      await boxPortal.renewCertificate();
      renewStartedAt = new Date().toISOString();
      showToast(t("box.cert.renewStarted"));
    } catch (failure) {
      renewError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  async function syncNow(peer: Peer) {
    busy = true;
    peersError = null;
    try {
      await boxPortal.syncPeerNow(peer.id);
      showToast(t("box.peers.syncStarted", { name: peer.name }));
      await loadPeers();
    } catch (failure) {
      peersError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  async function reboot() {
    busy = true;
    actionError = null;
    try {
      await boxPortal.reboot();
      rebootAsked = false;
      showToast(t("box.reboot.asked"));
    } catch (failure) {
      actionError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  function canReset(atMs: number): boolean {
    return resetAllowed({
      confirm: resetConfirm,
      presenceOpen,
      exportedAt: lastExportAt(),
      withoutExport: resetWithoutExport,
      nowMs: atMs,
    });
  }

  // Everything this browser holds, real operations and drills: the box is about to lose it.
  async function exportAll() {
    busy = true;
    exportError = null;
    try {
      const filename = await exportJournal();
      nowMs = Date.now();
      showToast(t("journal.exported", { filename }));
    } catch (failure) {
      exportError = t("journal.exportFailed", {
        error: failure instanceof Error ? failure.message : String(failure),
      });
    } finally {
      busy = false;
    }
  }

  async function factoryReset(event: SubmitEvent) {
    event.preventDefault();
    if (!canReset(Date.now())) {
      return;
    }
    busy = true;
    actionError = null;
    try {
      await boxPortal.factoryReset(resetConfirm);
      resetDone = true;
    } catch (failure) {
      actionError = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }
</script>

<h1 class="visually-hidden">{t("box.title")}</h1>

<div class="column">
  {#if !here}
    <section class="card" aria-labelledby="box-away-heading" data-box-unavailable="notBox">
      <h2 id="box-away-heading" class="card-title">{t("box.title")}</h2>
      <p class="msg msg-warn"><Icon name="warning" />{t("box.notOnBox")}</p>
    </section>
  {:else if !admin}
    <section class="card" aria-labelledby="box-admin-heading" data-box-unavailable="notAdmin">
      <h2 id="box-admin-heading" class="card-title">{t("box.title")}</h2>
      <p class="msg msg-warn"><Icon name="warning" />{t("box.adminRequired")}</p>
      <p class="msg"><a href={hashFor("boxStatus")}>{t("box.status.title")}</a></p>
    </section>
  {:else}
    <!-- The status page first, then the versions and the download. -->
    <section class="card" aria-labelledby="box-overview-heading" data-box-overview>
      <h2 id="box-overview-heading" class="card-title">
        <span>{t("box.title")}</span>
        <span class="count">{sync.activeHub()?.name ?? ""}</span>
      </h2>
      <div class="form-actions">
        <a class="btn btn-primary" href={hashFor("boxStatus")}>
          <Icon name="storage" />{t("box.status.title")}
        </a>
        <a
          class="btn"
          href={hashFor("cards")}
          onclick={(event) => {
            event.preventDefault();
            printCards();
          }}
        >
          <Icon name="print" />{t("box.wizard.printCards")}
        </a>
      </div>
      <dl class="dl">
        <dt>{t("box.versions.image")}</dt>
        <dd>{status?.system?.imageVersion ?? version?.imageVersion ?? t("box.status.none")}</dd>
        <dt>{t("box.versions.hub")}</dt>
        <dd>{status?.system?.hubVersion ?? version?.hubVersion ?? t("box.status.none")}</dd>
        <dt>{t("box.versions.app")}</dt>
        <dd>{version?.appVersion ?? t("box.status.none")}</dd>
        <dt>{t("box.status.updated")}</dt>
        <dd>{status === null ? t("box.status.noStatus") : formatAt(status.at)}</dd>
      </dl>
      {#if takeover !== null}
        <!-- This box took over from a backup (P5-12): from which box — by name, from the copy's
             manifest, once the agent has said it (P5-25) and when it is not this box's own name
             (P5-28) — when, from which copy; the old box's warning when it has been seen since
             (P5-19). -->
        <p class="msg" role="status" data-box-takeover>
          <Icon name="storage" />{t(takeoverSentenceKey(takeover.previousBoxName, drafts.boxName), {
            name: takeover.previousBoxName ?? "",
            previous: takeover.previousHubId,
            at: formatInstant(takeover.at),
            backupAt: formatInstant(takeover.backupAt),
            copy: takeoverCopy ?? t("box.status.none"),
          })}
        </p>
        {#if takeover.oldBoxSeenAt !== null}
          <p class="msg msg-danger" role="alert" data-box-takeover-old-box>
            <Icon name="warning" />{t(
              takeover.oldBoxBssid === null || takeover.oldBoxBssid === undefined
                ? "box.takeover.oldBoxSeen"
                : "box.takeover.oldBoxSeenOnWifi",
              {
                at: formatInstant(takeover.oldBoxSeenAt),
                bssid: takeover.oldBoxBssid ?? "",
              },
            )}
          </p>
        {/if}
      {/if}
      {#if loadError !== null}
        <p class="msg msg-danger" role="alert"><Icon name="warning" />{loadError}</p>
      {:else if configMissing}
        <p class="msg msg-warn" role="status"><Icon name="warning" />{t("box.configMissing")}</p>
      {/if}
    </section>

    {#if loaded}
      <!-- Association -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("association");
        }}
        aria-labelledby="box-association-heading"
        data-box-card="association"
      >
        <h2 id="box-association-heading" class="card-title">{t("box.card.association")}</h2>
        <div class="field">
          <label for="box-association-name">{t("box.wizard.association.name")}</label>
          <input
            id="box-association-name"
            type="text"
            maxlength="64"
            required
            bind:value={drafts.associationName}
            aria-invalid={faultText(faults.association, "associationName") !== null}
          />
          {#if faultText(faults.association, "associationName") !== null}
            <span class="field-error">
              <Icon name="warning" />{faultText(faults.association, "associationName")}
            </span>
          {/if}
        </div>
        <div class="field">
          <label for="box-box-name">{t("box.wizard.association.boxName")}</label>
          <input id="box-box-name" type="text" readonly value={drafts.boxName} />
          <span class="field-help">
            {t("box.card.boxNameFixed", { url: boxUrl(drafts.boxName, domain) })}
          </span>
        </div>
        {@render applyActions("association")}
      </form>

      <!-- Staff wifi -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("wifi");
        }}
        aria-labelledby="box-wifi-heading"
        data-box-card="wifi"
      >
        <h2 id="box-wifi-heading" class="card-title">{t("box.card.wifi")}</h2>
        <div class="field">
          <label for="box-wifi-ssid">{t("box.wizard.wifi.ssid")}</label>
          <input
            id="box-wifi-ssid"
            type="text"
            maxlength="32"
            required
            bind:value={drafts.ssid}
            aria-invalid={faultText(faults.wifi, "ssid") !== null}
          />
          {#if faultText(faults.wifi, "ssid") !== null}
            <span class="field-error"><Icon name="warning" />{faultText(faults.wifi, "ssid")}</span>
          {/if}
        </div>
        <div class="field field-mono">
          <label for="box-wifi-passphrase">{t("box.wizard.wifi.passphrase")}</label>
          <div class="field-line">
            <input id="box-wifi-passphrase" type="text" readonly value={drafts.passphrase} />
            <button
              type="button"
              class="btn"
              onclick={() => (drafts.passphrase = generateSecret())}
            >
              <Icon name="retry" />{t("box.card.newPassphrase")}
            </button>
          </div>
          <span class="field-help">{t("box.card.passphraseHelp")}</span>
          {#if faultText(faults.wifi, "passphrase") !== null}
            <span class="field-error">
              <Icon name="warning" />{faultText(faults.wifi, "passphrase")}
            </span>
          {/if}
        </div>
        {@render applyActions("wifi")}
      </form>

      <!-- Uplink -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("uplink");
        }}
        aria-labelledby="box-uplink-heading"
        data-box-card="uplink"
      >
        <h2 id="box-uplink-heading" class="card-title">
          <span>{t("box.card.uplink")}</span>
          {#if status?.uplink !== undefined}
            <span
              class="chip"
              class:chip-warn={!status.uplink.up && status.uplink.kind !== "none"}
              role="status"
            >
              {status.uplink.kind === "none"
                ? t("box.uplink.none")
                : status.uplink.up
                  ? t("box.uplink.title")
                  : t("box.uplink.down")}
            </span>
          {/if}
        </h2>
        <div class="field" role="radiogroup" aria-labelledby="box-uplink-kind-label">
          <span class="field-label" id="box-uplink-kind-label">{t("box.wizard.uplink.kind")}</span>
          <div class="options">
            {#each UPLINK_KINDS as kind (kind)}
              <label class="check">
                <input
                  type="radio"
                  name="box-uplink-kind"
                  value={kind}
                  bind:group={drafts.uplinkKind}
                  disabled={kind === "wifi" && noWifiAdapter && drafts.uplinkKind !== "wifi"}
                />
                {t(`box.uplink.kind.${kind}`)}
              </label>
            {/each}
          </div>
          {#if faultText(faults.uplink, "uplinkKind") !== null}
            <span class="field-error" data-no-wifi-adapter>
              <Icon name="warning" />{faultText(faults.uplink, "uplinkKind")}
            </span>
          {:else if noWifiAdapter}
            <span class="field-help" data-no-wifi-adapter>{t("box.invalid.noWifiAdapter")}</span>
          {/if}
        </div>
        {#if drafts.uplinkKind === "wifi"}
          <div class="field">
            <label for="box-uplink-ssid">{t("box.wizard.uplink.ssid")}</label>
            <input
              id="box-uplink-ssid"
              type="text"
              maxlength="32"
              bind:value={drafts.uplinkSsid}
              aria-invalid={faultText(faults.uplink, "uplinkSsid") !== null}
            />
            {#if faultText(faults.uplink, "uplinkSsid") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText(faults.uplink, "uplinkSsid")}
              </span>
            {/if}
          </div>
          <div class="field">
            <label for="box-uplink-passphrase">{t("box.wizard.uplink.passphrase")}</label>
            <input
              id="box-uplink-passphrase"
              type="password"
              autocomplete="off"
              maxlength="63"
              bind:value={drafts.uplinkPassphrase}
              aria-invalid={faultText(faults.uplink, "uplinkPassphrase") !== null}
            />
            {#if faultText(faults.uplink, "uplinkPassphrase") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText(faults.uplink, "uplinkPassphrase")}
              </span>
            {/if}
          </div>
        {:else if drafts.uplinkKind === "lte"}
          <div class="field">
            <label for="box-uplink-apn">{t("box.wizard.uplink.apn")}</label>
            <input
              id="box-uplink-apn"
              type="text"
              maxlength="63"
              bind:value={drafts.apn}
              aria-invalid={faultText(faults.uplink, "apn") !== null}
            />
            {#if faultText(faults.uplink, "apn") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText(faults.uplink, "apn")}
              </span>
            {/if}
          </div>
        {/if}
        {#if status?.uplink !== undefined && status.uplink.reason}
          <p class="msg msg-warn"><Icon name="warning" />{status.uplink.reason}</p>
        {/if}
        {@render applyActions("uplink")}
      </form>

      <!-- Certificate -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("certificate");
        }}
        aria-labelledby="box-cert-heading"
        data-box-card="certificate"
      >
        <h2 id="box-cert-heading" class="card-title">
          <span>{t("box.card.certificate")}</span>
          {#if cert !== null}
            <span
              class="chip"
              class:chip-warn={cert.state === "warn"}
              class:chip-danger={cert.state === "danger"}
              role="status"
              data-cert-state={cert.state}
            >
              {#if cert.state === "fine" || cert.state === "warn"}
                {t("box.cert.daysLeft", { n: cert.daysLeft ?? 0 })}
              {:else}
                {t(cert.daysLeft === null ? "box.cert.absent" : "box.cert.expired")}
              {/if}
            </span>
          {/if}
        </h2>
        {#if status?.cert !== undefined}
          <dl class="dl">
            <dt>{t("box.status.row.certName")}</dt>
            <dd>{status.cert.name}</dd>
            <dt>{t("box.status.row.certNotAfter")}</dt>
            <dd>{formatInstant(status.cert.notAfter)}</dd>
            <dt>{t("box.status.row.certRenewalAt")}</dt>
            <dd>
              {formatInstant(status.cert.lastRenewalAt)}{status.cert.lastRenewalResult
                ? ` · ${status.cert.lastRenewalResult}`
                : ""}
            </dd>
          </dl>
          <!-- Renew now (P4-18): lego runs on the box; the rows above follow the status. -->
          <div class="form-actions">
            <button
              type="button"
              class="btn"
              disabled={busy}
              onclick={() => void renewNow()}
              data-cert-renew
            >
              <Icon name="retry" />{t("box.cert.renewNow")}
            </button>
          </div>
          <p class="msg" data-cert-renew-limit>{renewText()}</p>
          {#if renewAsked}
            <p class="msg msg-warn" role="status" data-cert-renew-again>
              <Icon name="warning" />{t("box.cert.renewAgain", { n: daysLeft ?? 0 })}
            </p>
          {/if}
          {#if renewError !== null}
            <p class="msg msg-danger" role="alert" data-cert-renew-error>
              <Icon name="warning" />{renewError}
            </p>
          {:else if renewStartedAt !== null}
            <p class="msg" role="status" data-cert-renew-started>
              <Icon name="update" />{t("box.cert.renewRunning", {
                at: formatInstant(renewStartedAt),
              })}
            </p>
          {/if}
          {#if status.cert.pendingChallenge}
            <!-- The manual provider (P4-11): the box waits for this record at the DNS provider. -->
            <div class="msg msg-warn" data-cert-pending>
              <p><Icon name="warning" />{t("box.cert.pending.help")}</p>
              <dl class="dl">
                <dt>{t("box.cert.pending.name")}</dt>
                <dd><code>{status.cert.pendingChallenge.name}</code></dd>
                <dt>{t("box.cert.pending.type")}</dt>
                <dd><code>TXT</code></dd>
                <dt>{t("box.cert.pending.value")}</dt>
                <dd><code>{status.cert.pendingChallenge.value}</code></dd>
              </dl>
              <p>
                {t("box.cert.pending.since", {
                  at: formatInstant(status.cert.pendingChallenge.since),
                })}
              </p>
            </div>
          {/if}
        {/if}
        <p class="msg">{t("box.card.certificateHelp")}</p>
        <div class="field" role="radiogroup" aria-labelledby="box-cert-provider-label">
          <span class="field-label" id="box-cert-provider-label">
            {t("box.wizard.certificate.provider")}
          </span>
          <div class="options">
            {#each CERT_PROVIDERS as provider (provider)}
              <label class="check">
                <input
                  type="radio"
                  name="box-cert-provider"
                  value={provider}
                  bind:group={drafts.certProvider}
                />
                {t(`box.cert.provider.${provider}`)}
              </label>
            {/each}
          </div>
        </div>
        {#if drafts.certProvider !== "manual"}
          <div class="field field-mono">
            <label for="box-cert-token">{t("box.wizard.certificate.token")}</label>
            <input
              id="box-cert-token"
              type="password"
              autocomplete="off"
              maxlength="256"
              bind:value={drafts.certToken}
              aria-invalid={faultText(faults.certificate, "certToken") !== null}
            />
            <span class="field-help">{t("box.card.tokenHelp")}</span>
            {#if faultText(faults.certificate, "certToken") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText(faults.certificate, "certToken")}
              </span>
            {/if}
          </div>
        {/if}
        <div class="field">
          <label for="box-cert-email">{t("box.wizard.certificate.email")}</label>
          <input
            id="box-cert-email"
            type="email"
            autocomplete="off"
            maxlength="254"
            bind:value={drafts.certEmail}
            aria-invalid={faultText(faults.certificate, "certEmail") !== null}
          />
          <span class="field-help">{t("box.wizard.certificate.emailHelp")}</span>
          {#if faultText(faults.certificate, "certEmail") !== null}
            <span class="field-error">
              <Icon name="warning" />{faultText(faults.certificate, "certEmail")}
            </span>
          {/if}
        </div>
        {@render applyActions("certificate")}
      </form>

      <!-- Time zone and SSH -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("system");
        }}
        aria-labelledby="box-system-heading"
        data-box-card="system"
      >
        <h2 id="box-system-heading" class="card-title">{t("box.card.system")}</h2>
        <div class="field">
          <label for="box-timezone">{t("box.card.timezone")}</label>
          <input
            id="box-timezone"
            type="text"
            required
            bind:value={drafts.timezone}
            aria-invalid={faultText(faults.system, "timezone") !== null}
          />
          <span class="field-help">{t("box.card.timezoneHelp")}</span>
          {#if faultText(faults.system, "timezone") !== null}
            <span class="field-error">
              <Icon name="warning" />{faultText(faults.system, "timezone")}
            </span>
          {/if}
        </div>
        <div class="field">
          <label class="check">
            <input type="checkbox" bind:checked={drafts.sshEnabled} />
            {t("box.card.ssh")}
          </label>
          <span class="field-help">{t("box.card.sshHelp")}</span>
        </div>
        {#if drafts.sshEnabled}
          <div class="field field-mono">
            <label for="box-ssh-key">{t("box.card.sshKey")}</label>
            <textarea
              id="box-ssh-key"
              rows="3"
              spellcheck="false"
              bind:value={drafts.sshKey}
              aria-invalid={faultText(faults.system, "sshKey") !== null}></textarea>
            <span class="field-help">{t("box.card.sshKeyHelp")}</span>
            {#if faultText(faults.system, "sshKey") !== null}
              <span class="field-error">
                <Icon name="warning" />{faultText(faults.system, "sshKey")}
              </span>
            {/if}
          </div>
        {/if}
        {@render applyActions("system")}
      </form>

      <!-- Display (P5-13, P5-20, P5-21): the panel fitted, the QR switch, which way up it sits
           and the language of its screens. -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("display");
        }}
        aria-labelledby="box-display-heading"
        data-box-card="display"
      >
        <h2 id="box-display-heading" class="card-title">{t("box.card.displayTitle")}</h2>
        <div class="field">
          <label for="box-display-model">{t("box.card.display")}</label>
          <select id="box-display-model" bind:value={drafts.displayModel}>
            {#each DISPLAY_MODELS as model (model)}
              <option value={model}>{t(`box.display.model.${model}`)}</option>
            {/each}
          </select>
          <span class="field-help">{t("box.card.displayHelp")}</span>
        </div>
        {#if drafts.displayModel !== "none"}
          <div class="field">
            <label class="check">
              <input type="checkbox" bind:checked={drafts.displayShowWifiQr} />
              {t("box.card.displayQr")}
            </label>
            <span class="field-help">{t("box.card.displayQrHelp")}</span>
          </div>
          <div class="field" role="radiogroup" aria-labelledby="box-display-rotation-label">
            <span class="field-label" id="box-display-rotation-label">
              {t("box.card.displayRotationLabel")}
            </span>
            <div class="options">
              {#each DISPLAY_ROTATIONS as rotation (rotation)}
                <label class="check">
                  <input
                    type="radio"
                    name="box-display-rotation"
                    value={rotation}
                    bind:group={drafts.displayRotation}
                    data-display-rotation={rotation}
                  />
                  {t(`box.card.displayRotation.${rotation}`)}
                </label>
              {/each}
            </div>
            <span class="field-help">{t("box.card.displayRotationHelp")}</span>
          </div>
          <!-- The language of the screens (P5-21): each named in its own language. -->
          <div class="field" role="radiogroup" aria-labelledby="box-display-language-label">
            <span class="field-label" id="box-display-language-label">
              {t("box.card.displayLanguageLabel")}
            </span>
            <div class="options">
              {#each DISPLAY_LANGUAGES as displayLanguage (displayLanguage)}
                <label class="check">
                  <input
                    type="radio"
                    name="box-display-language"
                    value={displayLanguage}
                    bind:group={drafts.displayLanguage}
                    data-display-language={displayLanguage}
                  />
                  {t(`language.${displayLanguage}`)}
                </label>
              {/each}
            </div>
            <span class="field-help">{t("box.card.displayLanguageHelp")}</span>
          </div>
        {/if}
        {@render applyActions("display")}
      </form>

      <!-- Power (P5-13, P5-20): which UPS is fitted, as one choice; no pin number to type. -->
      <form
        class="card section"
        onsubmit={(event) => {
          event.preventDefault();
          void applyCard("power");
        }}
        aria-labelledby="box-power-card-heading"
        data-box-card="power"
      >
        <h2 id="box-power-card-heading" class="card-title">{t("box.card.power")}</h2>
        <div class="field" role="radiogroup" aria-labelledby="box-ups-label">
          <span class="field-label" id="box-ups-label">{t("box.card.upsLabel")}</span>
          <label class="check">
            <input
              type="radio"
              name="box-ups"
              checked={ups === "signal"}
              onchange={() => chooseUps("signal")}
              data-ups="signal"
            />
            {t("box.card.ups.signal", { pin: UPS_LOSS_GPIO })}
          </label>
          <label class="check">
            <input
              type="radio"
              name="box-ups"
              checked={ups === "none"}
              onchange={() => chooseUps("none")}
              data-ups="none"
            />
            {t("box.card.ups.none")}
          </label>
          {#if readCustom !== null}
            <!-- A pin set by hand in box.json: shown, never typed here, kept on save. -->
            <label class="check">
              <input
                type="radio"
                name="box-ups"
                checked={ups === "custom"}
                onchange={() => chooseUps("custom")}
                data-ups="custom"
              />
              {t("box.card.ups.custom", { pin: readCustom })}
            </label>
          {/if}
          <span class="field-help">{t("box.card.upsHelp")}</span>
        </div>
        {@render applyActions("power")}
      </form>
    {/if}

    <DevicesCard />

    <!-- Peers -->
    <section class="card section" aria-labelledby="box-peers-heading" data-box-peers>
      <h2 id="box-peers-heading" class="card-title">
        <span>
          {t("box.peers.title")}
          {#if peers !== null}<span class="count">{peers.length}</span>{/if}
        </span>
      </h2>
      <p class="msg">{t("box.peers.intro")}</p>
      {#if peersError !== null}
        <p class="msg msg-danger" role="alert"><Icon name="warning" />{peersError}</p>
      {/if}
      {#if peers !== null && peers.length > 0}
        <div class="table-box">
          <table class="table" data-peers-table>
            <thead>
              <tr>
                <th scope="col">{t("box.status.column.peerName")}</th>
                <th scope="col">{t("box.status.column.peerUrl")}</th>
                <th scope="col">{t("box.status.column.peerLastSync")}</th>
                <th scope="col">{t("box.status.column.peerOutcome")}</th>
                <th scope="col" class="wide-only">{t("box.devices.column.actions")}</th>
              </tr>
            </thead>
            <tbody>
              {#each peers as peer (peer.id)}
                <tr data-peer={peer.id}>
                  <td class="label">{peer.name}</td>
                  <td><code>{peer.url}</code></td>
                  <td>{formatInstant(peer.lastAttempt?.at)}</td>
                  <td>{peerOutcomeText(peer)}</td>
                  <td class="actions">
                    <button
                      type="button"
                      class="btn btn-compact"
                      disabled={busy || peer.syncing}
                      onclick={() => syncNow(peer)}
                    >
                      <Icon name="update" />{t("box.peers.syncNow")}
                    </button>
                  </td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {:else if peers !== null}
        <p class="msg">{t("box.peers.empty")}</p>
      {/if}
      <!-- Drawn once the address has had its prefill (P5-38): never written under the typist. -->
      {#if pairReady}
        <form
          class="pair"
          data-box-pair
          onsubmit={(event) => {
            event.preventDefault();
            void pair();
          }}
        >
          <div class="fields">
            <div class="field">
              <label for="box-pair-url">{t("box.wizard.pairing.url")}</label>
              <input
                id="box-pair-url"
                type="url"
                bind:value={pairUrl}
                aria-invalid={pairFaults.url !== null}
              />
              {#if pairFaults.url !== null}
                <span class="field-error">
                  <Icon name="warning" />{t(`box.invalid.${pairFaults.url}`)}
                </span>
              {/if}
            </div>
            <div class="field field-mono">
              <label for="box-pair-code">{t("box.wizard.pairing.code")}</label>
              <input
                id="box-pair-code"
                type="text"
                maxlength="16"
                autocapitalize="characters"
                spellcheck="false"
                bind:value={pairCode}
                aria-invalid={pairFaults.code !== null}
              />
              <span class="field-help">{t("box.wizard.pairing.codeHelp")}</span>
              {#if pairFaults.code !== null}
                <span class="field-error">
                  <Icon name="warning" />{t(`box.invalid.${pairFaults.code}`)}
                </span>
              {/if}
            </div>
          </div>
          <!-- The association id travels with the pairing (P5-15): said before Pair. -->
          {#if peers !== null && peers.length === 0}
            <p class="msg" data-pair-advice="first">{t("box.peers.pairFirst")}</p>
          {/if}
          {#if pairPreview !== null && advice === "willJoin"}
            <p class="msg msg-warn" role="status" data-pair-advice="willJoin">
              <Icon name="warning" />{t("box.peers.association.willJoin", {
                name: pairPreview.name,
                ours: pairPreview.ours,
                theirs: pairPreview.theirs,
              })}
            </p>
          {:else if pairPreview !== null && advice === "cannot"}
            <p class="msg msg-danger" role="alert" data-pair-advice="cannot">
              <Icon name="warning" />{t("box.peers.association.cannot", {
                name: pairPreview.name,
                ours: pairPreview.ours,
                theirs: pairPreview.theirs,
              })}
            </p>
          {:else if pairPreviewError !== null}
            <p class="msg" data-pair-advice="unknown">
              {t("box.peers.association.unknown", { error: pairPreviewError })}
            </p>
          {/if}
          {#if pairError !== null}
            <p class="msg msg-danger" role="alert"><Icon name="warning" />{pairError}</p>
          {/if}
          <div class="form-actions">
            <button type="submit" class="btn btn-primary" disabled={!canPair}>
              {t("box.peers.pair")}
            </button>
          </div>
        </form>
      {/if}
    </section>

    <!-- The box's own updates (P5-11) -->
    <BoxUpdatesCard />

    <!-- Backups to the USB stick (P5-12) -->
    <BackupsCard
      madeKey={madeBackupKey}
      {keyBusy}
      {keyError}
      onnewkey={() => void newBackupKey()}
      onprint={printCards}
    />

    <!-- Reboot and factory reset -->
    <section class="card section" aria-labelledby="box-power-heading" data-box-actions>
      <h2 id="box-power-heading" class="card-title">{t("box.actions.title")}</h2>
      {#if actionError !== null}
        <p class="msg msg-danger" role="alert"><Icon name="warning" />{actionError}</p>
      {/if}
      <p class="msg">{t("box.reboot.help")}</p>
      <div class="form-actions">
        {#if rebootAsked}
          <button
            type="button"
            class="btn btn-danger"
            disabled={busy}
            onclick={reboot}
            data-reboot-confirm
          >
            {t("box.reboot.confirm")}
          </button>
          <button type="button" class="btn" onclick={() => (rebootAsked = false)}>
            {t("journal.action.cancel")}
          </button>
        {:else}
          <button
            type="button"
            class="btn"
            disabled={busy}
            onclick={() => (rebootAsked = true)}
            data-reboot
          >
            {t("box.reboot.action")}
          </button>
        {/if}
      </div>

      <h3>{t("box.reset.title")}</h3>
      <p class="msg">{t("box.reset.help")}</p>
      {#if resetDone}
        <p class="msg msg-warn" role="status" data-reset-done>
          <Icon name="warning" />{t("box.reset.done")}
        </p>
      {:else}
        <form onsubmit={factoryReset} class="reset">
          <p
            class="msg"
            class:msg-ok={presenceOpen}
            class:msg-warn={!presenceOpen}
            role="status"
            data-presence={presenceOpen ? "open" : "closed"}
          >
            <Icon name={presenceOpen ? "check" : "warning"} />{t(
              presenceOpen ? "box.reset.presenceOpen" : "box.reset.presenceClosed",
            )}
          </p>
          <!-- The journal goes with the box: a fresh export, or the phrase that says no (P5-03). -->
          <p
            class="msg"
            class:msg-ok={exportFresh}
            class:msg-warn={!exportFresh}
            role="status"
            data-reset-export={exportFresh ? "fresh" : "missing"}
          >
            <Icon name={exportFresh ? "check" : "warning"} />{t(
              exportFresh ? "box.reset.exportFresh" : "box.reset.exportMissing",
            )}
          </p>
          {#if exportError !== null}
            <p class="msg msg-danger" role="alert"><Icon name="warning" />{exportError}</p>
          {/if}
          <div class="form-actions">
            <button
              type="button"
              class="btn"
              disabled={busy}
              onclick={exportAll}
              data-reset-export-now
            >
              <Icon name="export" />{t("journal.export")}
            </button>
          </div>
          {#if !exportFresh}
            <div class="field">
              <label for="box-reset-without-export">{t("box.reset.withoutExportLabel")}</label>
              <input
                id="box-reset-without-export"
                type="text"
                autocomplete="off"
                bind:value={resetWithoutExport}
                placeholder={WITHOUT_EXPORT_PHRASE}
              />
              <span class="field-help">{t("box.reset.withoutExportHelp")}</span>
            </div>
          {/if}
          <div class="field">
            <label for="box-reset-confirm">{t("box.reset.confirmLabel")}</label>
            <input
              id="box-reset-confirm"
              type="text"
              autocomplete="off"
              bind:value={resetConfirm}
              placeholder={RESET_PHRASE}
            />
            <span class="field-help">{t("box.reset.confirmHelp")}</span>
          </div>
          <div class="form-actions">
            <button
              type="submit"
              class="btn btn-danger"
              disabled={busy || !canReset(nowMs)}
              data-factory-reset
            >
              {t("box.reset.action")}
            </button>
          </div>
        </form>
      {/if}
    </section>
  {/if}
</div>

{#snippet applyActions(card: CardName)}
  {#if applying === card}
    <ApplyProgress phase={applyPhase} result={applyResult} error={applyError} />
  {/if}
  <div class="form-actions">
    <button
      type="submit"
      class="btn btn-primary"
      disabled={busy || hasFaults(faults[card])}
      data-apply={card}
    >
      {t("box.card.apply")}
    </button>
  </div>
{/snippet}

<style>
  /* Layout only (docs/design.md §Screens → Settings): one column of cards at the left. */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    max-width: 44rem;
  }

  /* From 1440 px the devices table shows every column (P5-20): the column is wider there. */
  @media (min-width: 90rem) {
    .column {
      max-width: 60rem;
    }
  }

  .card,
  .section {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .card .card-title {
    margin-bottom: 0;
  }

  .section h3 {
    margin: var(--s-3) 0 0;
  }

  .field {
    max-width: 32rem;
  }

  .fields {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(16rem, 1fr));
    gap: var(--s-4);
    align-items: start;
  }

  .options {
    display: flex;
    flex-wrap: wrap;
    gap: 0 var(--s-5);
  }

  .msg {
    margin: 0;
  }

  .pair,
  .reset {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .table-box {
    max-height: 16rem;
  }

  /* The Hubs table fits its card (P5-25), as the devices table does (P5-20): at 1440 px and up
     every column; below, the row is a grid of the four that say something, the address wraps,
     and Sync now sits on a line of its own under the row — no sideways scroll. */
  @media (max-width: 89.99rem) {
    table[data-peers-table],
    table[data-peers-table] thead,
    table[data-peers-table] tbody {
      display: block;
    }

    table[data-peers-table] tr {
      display: grid;
      grid-template-columns: minmax(0, 0.8fr) minmax(0, 1.6fr) minmax(0, 1fr) minmax(0, 1.2fr);
    }

    table[data-peers-table] .wide-only {
      display: none;
    }

    table[data-peers-table] .label {
      white-space: normal;
    }

    table[data-peers-table] td {
      overflow-wrap: anywhere;
    }

    table[data-peers-table] tbody td:not(.actions) {
      border-bottom-width: 0;
    }

    table[data-peers-table] td.actions {
      grid-column: 1 / -1;
      padding-top: 0;
    }
  }
</style>
