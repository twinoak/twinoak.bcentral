<script lang="ts">
  // The hub's radio (P0-04, P1-07; on the design language in P2-04; the hub's since P4-06):
  // a state card — the state as a chip in the title, why there is no radio, how long since
  // the last frame, the hub's blind time, the companion's clock drift, this radio's self info
  // as a definition list, the contact table's fill — then the companion's contacts as a table,
  // read from `/radio/contacts` with the register entry each key is bound to. The hub owns the
  // link: connecting, reconnecting and the log are its (P4-05 exposes no log endpoint, so the
  // page is the state only). On a hub without a radio (the internet hub) the card says the
  // radio is on the box. Reached from the radio chip's popover and from Settings → Radio; not
  // in the navigation.
  import { t, language } from "../i18n/index.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { chipClass } from "../lib/journalRows.ts";
  import { listRegister } from "../store/index.ts";
  import type { RegisterEntry } from "../store/types.ts";
  import { hubRadio, radioErrorText, sync } from "../sync/index.ts";
  import { ADV_TYPE_NONE, ADV_TYPE_SENSOR, type CompanionContact } from "../sync/radioTypes.ts";
  import Icon from "../components/Icon.svelte";

  // A companion clock further than this from the hub's is shown as a warning.
  const CLOCK_DRIFT_LIMIT_S = 60;

  let busy = $state(false);
  let error: string | null = $state(null);
  let contacts: CompanionContact[] | null = $state(null);
  let register: RegisterEntry[] = $state([]);
  let nowMs = $state(Date.now());

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  const availability = $derived(hubRadio.availability());
  const radio = $derived(hubRadio.state());
  const radioState = $derived(availability === "ok" && radio !== null ? radio.state : null);
  const selfInfo = $derived(radio?.selfInfo ?? null);
  const elapsed = $derived(hubRadio.elapsedMs(nowMs));
  const reason = $derived(radioState === "disconnected" ? (radio?.reason ?? null) : null);
  const clockDrift = $derived(radio?.clockDriftSeconds ?? null);
  const heldMessages = $derived(availability === "ok" ? (radio?.heldMessages ?? 0) : 0);
  const driftTooLarge = $derived(clockDrift !== null && Math.abs(clockDrift) > CLOCK_DRIFT_LIMIT_S);
  const connected = $derived(radioState === "connected" || radioState === "blind");
  const labels = $derived(new Map(register.map((entry) => [entry.id, entry.label])));
  // The state chip's tint, as the bar's chip (lib/statusChips.ts): connected grey, connecting
  // warn, blind, disconnected and no radio danger.
  const tint = $derived(
    radioState === "connected" ? "neutral" : radioState === "connecting" ? "warn" : "danger",
  );
  const hubName = $derived(sync.activeHub()?.name ?? "");

  async function refresh() {
    error = null;
    busy = true;
    try {
      await hubRadio.refresh();
      if (hubRadio.availability() === "ok") {
        contacts = await hubRadio.contacts();
      }
      register = await listRegister();
    } catch (failure) {
      error = t("radio.contacts.refreshFailed", { error: radioErrorText(failure) });
    } finally {
      busy = false;
    }
  }

  $effect(() => {
    sync.revision();
    void refresh();
  });

  function formatAdvert(iso: string | null): string {
    if (iso === null) {
      return t("radio.contacts.never");
    }
    return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
  }

  function typeName(type: number): string {
    return type >= ADV_TYPE_NONE && type <= ADV_TYPE_SENSOR
      ? t(`radio.contactType.${type}`)
      : String(type);
  }
</script>

<!-- The page heading is for assistive technology; the state card's title names the screen. -->
<h1 class="visually-hidden">{t("radio.title")}</h1>

<div class="column">
  <section class="card state" aria-labelledby="radio-state-heading" data-radio-state>
    <h2 id="radio-state-heading" class="card-title">
      <span>{t("topbar.radio")}</span>
      <span class="chip {chipClass(tint)}" role="status" data-state={radioState ?? availability}>
        <Icon name="radio" />
        {#if radioState === null}
          {t(
            availability === "noRadioHere"
              ? "radio.status.elsewhere"
              : availability === "unknown"
                ? "radio.status.unknown"
                : "radio.status.disconnected",
          )}
        {:else}
          {t(`radio.status.${radioState}`)}{#if reason !== null}
            · {t(`radio.reason.${reason}`)}{/if}
        {/if}
      </span>
    </h2>
    <p class="msg">{t("radio.intro", { hub: hubName })}</p>

    {#if availability === "offline"}
      <p class="msg msg-danger" role="alert"><Icon name="warning" />{t("popover.radio.offline")}</p>
    {:else if availability === "noRadioHere"}
      <p class="msg msg-danger" role="alert">
        <Icon name="warning" />{t("popover.radio.elsewhere")}
      </p>
    {:else if availability === "loggedOut"}
      <p class="msg msg-warn" role="alert"><Icon name="warning" />{t("popover.radio.loggedOut")}</p>
    {:else if radioState === "disconnected"}
      <p class="msg msg-warn" role="status">
        <Icon name="retry" />{t("popover.radio.hubReconnects")}
      </p>
    {/if}

    <!-- What the radio heard and the hub's store has not yet taken (P5-30): held by the hub and
         tried again; one line while there is any. -->
    {#if heldMessages > 0}
      <p class="msg msg-warn" role="alert" data-radio-held>
        <Icon name="warning" />{t("radio.heldMessages", { n: heldMessages })}
      </p>
    {/if}
    {#if elapsed !== null && connected}
      <p class="msg">{t("radio.heard", { elapsed: formatElapsed(elapsed) })}</p>
    {/if}
    {#if radio !== null}
      <p class="msg">
        {t("radio.blindHelp", { n: Math.round(radio.blindAfterSeconds / 60) })}
      </p>
    {/if}
    {#if error}
      <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
    {/if}
    {#if clockDrift !== null && driftTooLarge}
      <p class="msg msg-warn" role="alert">
        <Icon name="clock" />{t(
          clockDrift > 0 ? "radio.clockDrift.ahead" : "radio.clockDrift.behind",
          { elapsed: formatElapsed(Math.abs(clockDrift) * 1000) },
        )}
      </p>
    {/if}
    {#if radio?.contacts}
      <p class="msg" data-radio-contacts-loaded>
        {t("radio.contacts.loaded", {
          known: radio.contacts.known,
          n: radio.contacts.registered,
          max: radio.contacts.max,
        })}
      </p>
    {/if}

    {#if selfInfo}
      <h3 class="self-heading">{t("radio.self.title")}</h3>
      <dl class="dl">
        <dt>{t("radio.self.name")}</dt>
        <dd>{selfInfo.name}</dd>
        <dt>{t("radio.self.publicKey")}</dt>
        <dd><code>{selfInfo.publicKey}</code></dd>
        <dt>{t("radio.self.firmware")}</dt>
        <dd>{selfInfo.firmwareVersion || t("radio.self.unknown")}</dd>
        <dt>{t("radio.self.model")}</dt>
        <dd>{selfInfo.manufacturerModel || t("radio.self.unknown")}</dd>
        {#if selfInfo.radioFreqKhz !== undefined && selfInfo.radioBwHz !== undefined}
          <dt>{t("radio.self.radio")}</dt>
          <dd>
            {t("radio.self.radioParams", {
              mhz: (selfInfo.radioFreqKhz / 1000).toFixed(3),
              khz: (selfInfo.radioBwHz / 1000).toFixed(0),
              sf: selfInfo.radioSf ?? 0,
              cr: selfInfo.radioCr ?? 0,
              dbm: selfInfo.txPower ?? 0,
            })}
          </dd>
        {/if}
      </dl>
    {/if}
    <p class="msg field-help">{t("radio.log.onHub")}</p>
  </section>

  {#if connected && contacts !== null}
    <section class="card" aria-labelledby="contacts-heading" data-radio-contacts>
      <h2 id="contacts-heading" class="card-title">
        <span>{t("radio.contacts.title")} <span class="count">{contacts.length}</span></span>
        <button type="button" class="btn btn-compact" disabled={busy} onclick={refresh}>
          <Icon name="retry" />{t("radio.contacts.refresh")}
        </button>
      </h2>
      {#if contacts.length === 0}
        <p class="msg">{t("radio.contacts.empty")}</p>
      {:else}
        <div class="table-box contacts">
          <table class="table">
            <thead>
              <tr>
                <th scope="col">{t("radio.contacts.name")}</th>
                <th scope="col">{t("radio.contacts.publicKey")}</th>
                <th scope="col">{t("radio.contacts.register")}</th>
                <th scope="col">{t("radio.contacts.lastAdvert")}</th>
                <th scope="col">{t("radio.contacts.type")}</th>
              </tr>
            </thead>
            <tbody>
              {#each contacts as contact (contact.publicKey)}
                <tr data-register-entry={contact.registerEntryId ?? undefined}>
                  <td class="label">{contact.name}</td>
                  <td><code title={contact.publicKey}>{contact.publicKey.slice(0, 12)}…</code></td>
                  <td>
                    {#if contact.registerEntryId !== null}
                      {labels.get(contact.registerEntryId) ?? contact.registerEntryId}
                    {:else}
                      <span class="row-meta">{t("radio.contacts.unbound")}</span>
                    {/if}
                  </td>
                  <td class="advert">{formatAdvert(contact.lastAdvertAt)}</td>
                  <td>{typeName(contact.type)}</td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {/if}
    </section>
  {/if}
</div>

<style>
  /* Layout only: one column of cards; the contacts scroll in their box. */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
  }

  .state {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .state .card-title {
    margin-bottom: 0;
  }

  .self-heading {
    margin: var(--s-2) 0 0;
  }

  .msg {
    margin: 0;
  }

  .advert {
    white-space: nowrap;
  }

  .contacts {
    max-height: 24rem;
  }
</style>
