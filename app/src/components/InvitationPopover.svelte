<script lang="ts">
  // "Let someone in" (P4-06, docs/security.md "vouching"): in the operator chip's popover every
  // logged-in staff device can mint a 6-digit invitation code, shown large with a 5-minute
  // countdown and "new code"; the newcomer types it into their enrol card. The code is also
  // readable on the board (P4-13) when an operator turns it on there. The hub records this
  // device as the voucher. At the hub's cap on open codes (P5-02) the refusal is a sentence with
  // the minutes to wait.
  import { t } from "../i18n/index.svelte.ts";
  import { countdown, pausedMinutes, spacedCode } from "../lib/invitation.ts";
  import { auth, ownOrigin, sync } from "../sync/index.ts";
  import type { Invitation } from "../sync/auth.svelte.ts";
  import Icon from "./Icon.svelte";

  let invitation = $state<Invitation | null>(null);
  let busy = $state(false);
  let error: string | null = $state(null);
  let nowMs = $state(Date.now());

  $effect(() => {
    const timer = setInterval(() => {
      nowMs = Date.now();
    }, 1000);
    return () => clearInterval(timer);
  });

  const left = $derived(invitation === null ? null : countdown(invitation.expiresAt, nowMs));

  async function mint() {
    busy = true;
    error = null;
    try {
      invitation = await auth.createInvitation(sync.activeHub()?.origin ?? ownOrigin);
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
    <button type="button" class="btn btn-primary" disabled={busy} onclick={mint}>
      {t("invite.action")}
    </button>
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
    <p>{t("invite.readOut")}</p>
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
