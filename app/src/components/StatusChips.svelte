<script lang="ts">
  // The status cluster (P2-02, docs/design.md §The shell): five chips in the top bar — sync,
  // radio, clock, storage, update — each a button that opens its popover with the sentence
  // and the one action. What each says is lib/statusChips.ts's rule over the stores' states;
  // this file only reads the stores, formats the times and runs the actions. Since P4-06 the
  // radio is the hub's (sync/radio.svelte.ts) and the "Last synced" chip says which hub the
  // app talks to — "via box" / "via internet hub" — ok while live, warn when stale, danger
  // when no hub is reachable ("Not connected to the box"). The clock popover carries the
  // confirm checkbox itself (no trip to settings); storage is hidden while the browser keeps
  // the storage; update is hidden until a new build waits.
  import { language, t, tText } from "../i18n/index.svelte.ts";
  import { clockTrust, setClockConfirmed } from "../lib/clock.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { persistence } from "../lib/persistence.svelte.ts";
  import {
    closePopover,
    isPopoverOpen,
    popoverOpen,
    togglePopover,
  } from "../lib/popover.svelte.ts";
  import { navigate } from "../lib/router.svelte.ts";
  import {
    statusChips,
    type ChipAction,
    type ChipId,
    type PeerLineInput,
    type Text,
  } from "../lib/statusChips.ts";
  import { updater } from "../lib/updates.svelte.ts";
  import { backupWarning, certChip, uplinkChip } from "../lib/boxStatus.ts";
  import { formatDateTime } from "../lib/journalText.ts";
  import { firstCharacters, rejectKindKey, rejectReasonKey } from "../lib/rejections.ts";
  import { boxPortal, hubRadio, hubReload, onBox, sync } from "../sync/index.ts";
  import Icon from "./Icon.svelte";
  import Popover from "./Popover.svelte";

  // The PC's clock as the clock popover shows it; ticks while that popover is open.
  function formatClock(date: Date): string {
    return date.toLocaleTimeString(language(), { timeStyle: "medium" });
  }
  let clockNow = $state(formatClock(new Date()));
  $effect(() => {
    if (!isPopoverOpen("clock")) {
      return;
    }
    clockNow = formatClock(new Date());
    const timer = setInterval(() => {
      clockNow = formatClock(new Date());
    }, 1000);
    return () => clearInterval(timer);
  });

  // The elapsed times and the stale flip run on this tick.
  let nowMs = $state(Date.now());
  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  const radioState = $derived(hubRadio.state());
  const radioElapsed = $derived(hubRadio.elapsedMs(nowMs));
  const activeHub = $derived(sync.activeHub());
  const syncPhase = $derived(sync.freshness(nowMs));
  const since = $derived(sync.lastHeardAt() ?? sync.lastSyncedAt());
  const nextAttempt = $derived(sync.nextAttemptAt());
  // The box's status (P4-10): the uplink and the certificate chips read it on a box.
  const boxStatus = $derived(boxPortal.status());
  // The box's round with the internet hub (P4-12): the peer row the box keeps and the uplink
  // as the agent reports it, for the sync popover's peer line; nothing off a box.
  const peerLine = $derived.by((): PeerLineInput | null => {
    if (!onBox()) {
      return null;
    }
    const internet = boxPortal.peers()?.find((peer) => peer.role === "internet") ?? null;
    if (internet === null) {
      return null;
    }
    const lastSuccess = internet.lastSuccessAt === null ? null : Date.parse(internet.lastSuccessAt);
    return {
      uplinkUp: boxStatus?.uplink?.up ?? false,
      sinceText: lastSuccess === null ? null : formatElapsed(nowMs - lastSuccess),
      lastError:
        internet.lastAttempt !== null && !internet.lastAttempt.ok
          ? (internet.lastAttempt.error ?? "error")
          : null,
      syncing: internet.syncing,
    };
  });
  const chips = $derived(
    statusChips({
      sync: {
        phase: syncPhase,
        hubRole: syncPhase === "unreachable" ? null : (activeHub?.role ?? null),
        hubName: activeHub?.name ?? null,
        sinceText: since === null ? null : formatElapsed(nowMs - since),
        nextAttemptInSeconds:
          nextAttempt === null ? null : Math.max(0, Math.ceil((nextAttempt - nowMs) / 1000)),
        stats: sync.stats(),
        peer: peerLine,
        reloadForHub: hubReload.needed(),
        boxSwitched: boxPortal.switched(),
      },
      radio: {
        availability: hubRadio.availability(),
        state: radioState?.state ?? null,
        elapsedText:
          radioElapsed === null || radioState === null || !radioState.connected
            ? null
            : formatElapsed(radioElapsed),
        reason: radioState?.reason ?? null,
        blindAfterMinutes:
          radioState === null ? null : Math.round(radioState.blindAfterSeconds / 60),
        radioHubUrl: hubRadio.radioHubUrl(),
      },
      box: {
        onBox: onBox(),
        uplink: boxStatus === null ? null : uplinkChip(boxStatus.uplink),
        cert: boxStatus === null ? null : certChip(boxStatus.cert),
        backup: backupWarning(boxStatus, nowMs),
      },
      clock: { trust: clockTrust(), timeText: clockNow },
      storage: { persisted: persistence.persisted() },
      update: { available: updater.updateAvailable() },
    }),
  );

  // What the hub refused (P5-16): the list is folded until its number is pressed, and folds
  // again when the popover closes.
  const rejections = $derived(sync.rejections());
  let rejectionsOpen = $state(false);
  // "Try again" on a refused entry (P5-24), incident or register entry (P5-28): one at a time,
  // the buttons wait for the round.
  let retrying: string | null = $state(null);
  async function retry(id: string) {
    retrying = id;
    try {
      await sync.retry(id);
    } finally {
      retrying = null;
    }
  }
  $effect(() => {
    if (!isPopoverOpen("sync")) {
      rejectionsOpen = false;
    }
  });

  function say(text: Text): string {
    return tText(text);
  }

  // The chip buttons, so a closed popover hands the focus back to its chip.
  const buttons: Partial<Record<ChipId, HTMLButtonElement>> = $state({});
  let busy = $state(false);

  function toggle(id: ChipId) {
    togglePopover(id);
  }

  function close(id: ChipId) {
    closePopover(id);
    buttons[id]?.focus();
  }

  // The one action of a popover: the navigations and Sync now close the popover first; the
  // update's reload swaps the page (lib/updates.svelte.ts).
  async function act(id: ChipId, action: ChipAction) {
    if (
      action.kind === "openRadio" ||
      action.kind === "openSettings" ||
      action.kind === "openBoxStatus"
    ) {
      close(id);
      navigate(
        action.kind === "openRadio"
          ? "radio"
          : action.kind === "openBoxStatus"
            ? "boxStatus"
            : "settings",
      );
      return;
    }
    if (action.kind === "syncNow" || action.kind === "login") {
      close(id);
      void sync.syncNow();
      return;
    }
    busy = true;
    try {
      await updater.reload();
      close(id);
    } finally {
      busy = false;
    }
  }
</script>

<div class="shell-chips" role="group" aria-label={t("chips.label")}>
  {#each chips as chip (chip.id)}
    {#if chip.visible}
      {@const action = chip.action}
      <div class="popover-host" data-chip={chip.id} data-tint={chip.tint}>
        <button
          type="button"
          class="chip"
          class:chip-ok={chip.tint === "ok"}
          class:chip-warn={chip.tint === "warn"}
          class:chip-danger={chip.tint === "danger"}
          aria-expanded={popoverOpen() === chip.id}
          onclick={() => toggle(chip.id)}
          bind:this={buttons[chip.id]}
        >
          {#if chip.icon === "dot"}
            <span class="chip-dot" class:chip-dot-outline={radioState?.state === "connecting"}
            ></span>
          {:else}
            <Icon name={chip.icon} />
          {/if}
          <span class="chip-label">{say(chip.label)}</span>
          {#if chip.detail !== null}
            <span class="chip-detail">· {say(chip.detail)}</span>
          {/if}
        </button>
        {#if popoverOpen() === chip.id}
          <Popover
            id="popover-{chip.id}"
            title={say(chip.title)}
            sentences={chip.sentences.map(say)}
            action={action === null
              ? null
              : { label: say(action.label), onclick: () => act(chip.id, action), disabled: busy }}
            onclose={() => close(chip.id)}
          >
            {#if chip.id === "sync" && rejections.length > 0}
              <!-- What the hub refused (P5-16): the number opens the list, newest first — the
                   kind, the object's own time, its first 60 characters, the hub's reason. -->
              <button
                type="button"
                class="btn btn-quiet"
                aria-expanded={rejectionsOpen}
                aria-controls="sync-rejections"
                data-rejected-open
                onclick={() => (rejectionsOpen = !rejectionsOpen)}
              >
                <Icon name="chevron" />{t("sync.rejected", { n: rejections.length })}
              </button>
              {#if rejectionsOpen}
                <p>{t("sync.rejected.kept")}</p>
                <ul class="reject-list" id="sync-rejections" data-rejected-list>
                  {#each rejections as rejection, index (index)}
                    <li data-rejected-reason={rejection.reason}>
                      <span class="reject-what">
                        <span class="reject-kind">{t(rejectKindKey(rejection.kind))}</span>
                        {#if rejection.at !== null}
                          <span data-rejected-time>{formatDateTime(rejection.at)}</span>
                        {/if}
                        <span class="reject-text">{firstCharacters(rejection.text)}</span>
                      </span>
                      <span class="reject-why">{t(rejectReasonKey(rejection.reason))}</span>
                      <span class="reject-why" data-rejected-at>
                        {#if rejection.hub === undefined}
                          {t("sync.rejected.refusedAt", {
                            time: formatDateTime(rejection.refusedAt),
                          })}
                        {:else}
                          <!-- Which hub refused it (P5-28), by the name its row in the list of
                               hubs carries; a row written before that says nothing. -->
                          <span data-rejected-hub={rejection.hub}
                            >{t("sync.rejected.refusedAtBy", {
                              hub: rejection.hub,
                              time: formatDateTime(rejection.refusedAt),
                            })}</span
                          >
                        {/if}
                      </span>
                      {#if rejection.kind !== "device" && rejection.id !== ""}
                        <!-- That one object, offered once more (P5-24 entries, P5-28 incidents
                             and register entries); nothing else sends it. -->
                        <button
                          type="button"
                          class="btn btn-quiet reject-retry"
                          data-rejected-retry={rejection.id}
                          disabled={retrying !== null}
                          onclick={() => retry(rejection.id)}
                        >
                          {t("sync.rejected.retry")}
                        </button>
                      {/if}
                    </li>
                  {/each}
                </ul>
              {/if}
            {/if}
            {#if chip.id === "clock"}
              <!-- Session state (lib/clock.svelte.ts): ticking it stamps every entry from now
                   on as confirmed by hand; a clock synced against a source is not downgraded. -->
              <label class="check">
                <input
                  type="checkbox"
                  checked={clockTrust() !== "unknown"}
                  disabled={clockTrust() === "ntp"}
                  onchange={(event) => setClockConfirmed(event.currentTarget.checked)}
                />
                {t("settings.clockConfirm")}
              </label>
            {/if}
          </Popover>
        {/if}
      </div>
    {/if}
  {/each}
</div>
