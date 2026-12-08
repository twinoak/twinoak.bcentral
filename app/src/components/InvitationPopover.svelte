<script lang="ts">
  // "Let someone in" (P4-06, docs/security.md "vouching"): in the operator chip's popover every
  // logged-in staff device can mint a 6-digit invitation code, shown large with a 5-minute
  // countdown and "new code"; the newcomer types it into their enrol card. The code is also
  // readable on the board (P4-13) when an operator turns it on there. The hub records this
  // device as the voucher. At the hub's cap on open codes (P5-02) the refusal is a sentence with
  // the minutes to wait.
  //
  // "For this device" (P5-10): a browser that lost its key comes back under its own id only
  // with a code minted for it — the operator picks it from the devices list, the hub writes
  // both devices in the audit log, and the card says whom the code is for. A code for "a new
  // device" lets in a new device, whatever id the newcomer remembers.
  import { t } from "../i18n/index.svelte.ts";
  import { countdown, invitableDevices, pausedMinutes, spacedCode } from "../lib/invitation.ts";
  import { settings } from "../lib/settings.svelte.ts";
  import { auth, ownOrigin, sync } from "../sync/index.ts";
  import type { Invitation } from "../sync/auth.svelte.ts";
  import Icon from "./Icon.svelte";

  let invitation = $state<Invitation | null>(null);
  let busy = $state(false);
  let error: string | null = $state(null);
  let nowMs = $state(Date.now());
  // The device the next code is for; "" is a new device.
  let forDeviceId = $state("");

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  const left = $derived(invitation === null ? null : countdown(invitation.expiresAt, nowMs));
  const candidates = $derived(invitableDevices(sync.devices(), settings.deviceId));
  // The device the shown code was minted for, by the name the list has.
  const namedFor = $derived.by(() => {
    const id = invitation?.forDeviceId;
    if (id === undefined) {
      return null;
    }
    return sync.devices().find((device) => device.deviceId === id)?.name ?? id.slice(0, 8);
  });

  async function mint() {
    busy = true;
    error = null;
    try {
      // A device that left the list since it was picked (revoked meanwhile) is not asked for.
      const picked = candidates.some((device) => device.deviceId === forDeviceId)
        ? forDeviceId
        : undefined;
      invitation = await auth.createInvitation(sync.activeHub()?.origin ?? ownOrigin, picked);
    } catch (failure) {
      const minutes = pausedMinutes(failure);
      error =
        minutes === null
          ? t("invite.failed", {
              error: failure instanceof Error ? failure.message : String(failure),
            })
          : t("invite.paused", { minutes });
    } finally {
      busy = false;
    }
  }
</script>

<div class="invite" data-invitation>
  {#if invitation === null}
    <p>{t("invite.help")}</p>
  {:else}
    <p class="invite-code" data-invitation-code={invitation.code} aria-live="polite">
      {spacedCode(invitation.code)}
    </p>
    <p class="row-meta" data-invitation-countdown>
      {#if left !== null && left.expired}
        {t("invite.expired")}
      {:else if left !== null}
        {t("invite.validFor", { time: left.text })}
      {/if}
    </p>
    {#if namedFor !== null}
      <p class="msg" role="status" data-invitation-for={invitation.forDeviceId}>
        {t("invite.forDevice.named", { name: namedFor })}
      </p>
    {/if}
    <p>{t("invite.readOut")}</p>
  {/if}
  {#if candidates.length > 0}
    <div class="field">
      <label for="invite-for-device">{t("invite.forDevice")}</label>
      <select
        id="invite-for-device"
        bind:value={forDeviceId}
        disabled={busy}
        aria-describedby="invite-for-device-help"
        data-invitation-for-device
      >
        <option value="">{t("invite.forDevice.new")}</option>
        {#each candidates as device (device.deviceId)}
          <option value={device.deviceId}>{device.name}</option>
        {/each}
      </select>
      <span id="invite-for-device-help" class="field-help">{t("invite.forDevice.help")}</span>
    </div>
  {/if}
  {#if invitation === null}
    <button type="button" class="btn btn-primary" disabled={busy} onclick={mint}>
      {t("invite.action")}
    </button>
  {:else}
    <button type="button" class="btn" disabled={busy} onclick={mint}>
      <Icon name="retry" />{t("invite.newCode")}
    </button>
  {/if}
  {#if error !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}
</div>

<style>
  /* Layout only: the code large and spaced so it can be read across the table. */
  .invite {
    display: flex;
    flex-direction: column;
    gap: var(--s-2);
  }

  .invite p {
    margin: 0;
  }
</style>
