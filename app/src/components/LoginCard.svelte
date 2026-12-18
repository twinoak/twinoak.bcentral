<script lang="ts">
  // The staff-password card (P4-06, contract/sync-protocol.md "Login is challenge-response"):
  // shown only when the hub asks for the password — the first time this device meets a hub,
  // and whenever its session expired. The device has already proved its key; the password is
  // the association's, the same on every hub. Says which hub asks when it is not the one the
  // app was loaded from (a fallback hub, the laptop taken home).
  import { t } from "../i18n/index.svelte.ts";
  import { auth, ownOrigin } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  let password = $state("");
  let busy = $state(false);

  const reason = $derived(auth.reason());
  const hub = $derived(auth.hub());
  const elsewhere = $derived(hub !== ownOrigin);
  const canLogin = $derived(password.length >= 8 && !busy && reason !== "locked_out");

  async function login(event: SubmitEvent) {
    event.preventDefault();
    if (!canLogin) {
      return;
    }
    busy = true;
    try {
      const ok = await auth.loginWithPassword(password);
      if (ok) {
        password = "";
      }
    } finally {
      busy = false;
    }
  }

  function reasonText(): string | null {
    switch (reason) {
      case "bad_password":
        return t("login.error.badPassword");
      case "locked_out":
        return t("login.error.lockedOut", {
          minutes: Math.max(1, Math.ceil((auth.retryAfterSeconds() ?? 60) / 60)),
        });
      case "session_expired":
        return t("login.sessionExpired");
      case "stale_time":
        return t("login.error.staleTime");
      case "unreachable":
        return t("login.error.unreachable");
      case "other":
        return t("login.error.other");
      default:
        return null;
    }
  }
</script>

<section class="card login" aria-labelledby="login-title" data-login-card>
  <h2 class="card-title" id="login-title">{t("login.title")}</h2>
  <p class="msg intro">{elsewhere ? t("login.introElsewhere", { hub }) : t("login.intro")}</p>
  <form onsubmit={login}>
    <div class="field">
      <label for="login-password">{t("login.password")}</label>
      <input
        id="login-password"
        type="password"
        autocomplete="current-password"
        minlength="8"
        bind:value={password}
        disabled={busy}
      />
      <span class="field-help">{t("login.passwordHelp")}</span>
    </div>
    {#if reasonText() !== null}
      <p
        class="msg"
        class:msg-danger={reason !== "session_expired"}
        class:msg-warn={reason === "session_expired"}
        role="alert"
        data-login-error={reason}
      >
        <Icon name="warning" />{reasonText()}
      </p>
    {/if}
    <div class="actions">
      <button type="submit" class="btn btn-primary" disabled={!canLogin}>
        {t("login.action")}
      </button>
    </div>
  </form>
</section>

<style>
  /* Layout only. */
  .intro {
    margin: 0 0 var(--s-4);
  }

  .field {
    max-width: 28rem;
  }

  .msg {
    margin: var(--s-3) 0 0;
  }

  .actions {
    display: flex;
    justify-content: flex-end;
    margin-top: var(--s-4);
  }
</style>
