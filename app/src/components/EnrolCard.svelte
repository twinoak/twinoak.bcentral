<script lang="ts">
  // Getting in (P4-06, docs/security.md): a browser that is not a device on this hub sees one
  // card — "Ask someone at the table for a code" — with six boxes for the invitation code
  // and a device-name field that starts with the browser and the system. The code enrols and
  // logs in at once (sync/auth.svelte.ts): the app's key pair is generated here, the private
  // key never leaves the browser (lib/deviceKey.ts). A paste of the six digits fills the
  // boxes; a wrong code says so; a paused hub says when to try again. On a fallback hub that
  // does not know the device the card says why it is shown (the laptop at home, a fresh tab
  // on the internet hub's origin). iPad users are told to add the app to the home screen:
  // Safari deletes a site's storage — the key with it — after 7 days without use.
  import { tick } from "svelte";
  import { t } from "../i18n/index.svelte.ts";
  import {
    CODE_LENGTH,
    clearBack,
    codeFrom,
    defaultDeviceName,
    emptyBoxes,
    fillBoxes,
    needsHomeScreenHint,
  } from "../lib/enrolCode.ts";
  import { auth, ownOrigin } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  let boxes: string[] = $state(emptyBoxes());
  let deviceName = $state(
    typeof navigator === "undefined"
      ? ""
      : defaultDeviceName(navigator.userAgent, navigator.maxTouchPoints),
  );
  let busy = $state(false);
  let inputs: (HTMLInputElement | undefined)[] = $state([]);

  const code = $derived(codeFrom(boxes));
  const reason = $derived(auth.reason());
  const hub = $derived(auth.hub());
  const elsewhere = $derived(hub !== ownOrigin);
  const canJoin = $derived(
    code !== null && deviceName.trim() !== "" && !busy && reason !== "paused",
  );
  const homeScreenHint =
    typeof navigator !== "undefined" &&
    needsHomeScreenHint(
      navigator.userAgent,
      typeof window !== "undefined" && window.matchMedia("(display-mode: standalone)").matches,
      navigator.maxTouchPoints,
    );

  async function focusBox(index: number) {
    await tick();
    inputs[index]?.focus();
    inputs[index]?.select();
  }

  function oninput(index: number, event: Event) {
    const value = (event.currentTarget as HTMLInputElement).value;
    const next = fillBoxes(boxes, index, value);
    boxes = next.boxes;
    void focusBox(next.focus);
  }

  function onpaste(index: number, event: ClipboardEvent) {
    event.preventDefault();
    const next = fillBoxes(boxes, index, event.clipboardData?.getData("text") ?? "");
    boxes = next.boxes;
    void focusBox(next.focus);
  }

  function onkeydown(index: number, event: KeyboardEvent) {
    if (event.key === "Backspace") {
      event.preventDefault();
      const next = clearBack(boxes, index);
      boxes = next.boxes;
      void focusBox(next.focus);
    } else if (event.key === "ArrowLeft" && index > 0) {
      void focusBox(index - 1);
    } else if (event.key === "ArrowRight" && index < CODE_LENGTH - 1) {
      void focusBox(index + 1);
    }
  }

  async function join(event: SubmitEvent) {
    event.preventDefault();
    if (!canJoin || code === null) {
      return;
    }
    busy = true;
    try {
      const ok = await auth.enrol(code, deviceName.trim());
      if (ok) {
        // The browser is a device now: ask it to keep the storage — the key lives there.
        if (typeof navigator !== "undefined" && navigator.storage?.persist !== undefined) {
          void navigator.storage.persist();
        }
      } else {
        boxes = emptyBoxes();
        void focusBox(0);
      }
    } finally {
      busy = false;
    }
  }

  function reasonText(): string | null {
    switch (reason) {
      case "bad_code":
        return t("enrol.error.badCode");
      case "code_gone":
        return t("enrol.error.codeGone");
      case "paused":
      case "locked_out":
        return t("enrol.error.paused", {
          minutes: Math.max(1, Math.ceil((auth.retryAfterSeconds() ?? 60) / 60)),
        });
      case "unreachable":
        return t("enrol.error.unreachable");
      case "revoked":
        return t("enrol.error.revoked");
      case "bad_signature":
        return t("enrol.error.badSignature");
      case "other":
        return t("enrol.error.other");
      default:
        return null;
    }
  }
</script>

<section class="card enrol" aria-labelledby="enrol-title" data-enrol-card>
  <h2 class="card-title" id="enrol-title">{t("enrol.title")}</h2>
  <p class="msg intro">{t("enrol.intro")}</p>
  {#if elsewhere || reason === "not_enrolled_here"}
    <p class="msg msg-warn" data-enrol-elsewhere>
      <Icon name="warning" />{t("enrol.elsewhere", { hub })}
    </p>
  {/if}
  <form onsubmit={join}>
    <div class="fields">
      <div class="field">
        <span class="field-label" id="enrol-code-label">{t("enrol.code")}</span>
        <div class="code-boxes" role="group" aria-labelledby="enrol-code-label" data-enrol-boxes>
          {#each boxes as digit, index (index)}
            <input
              type="text"
              inputmode="numeric"
              autocomplete="one-time-code"
              maxlength="6"
              class="code-box"
              aria-label={t("enrol.digit", { n: index + 1 })}
              value={digit}
              disabled={busy}
              bind:this={inputs[index]}
              oninput={(event) => oninput(index, event)}
              onpaste={(event) => onpaste(index, event)}
              onkeydown={(event) => onkeydown(index, event)}
            />
          {/each}
        </div>
        <span class="field-help">{t("enrol.codeHelp")}</span>
      </div>
      <div class="field">
        <label for="enrol-device-name">{t("enrol.deviceName")}</label>
        <input
          id="enrol-device-name"
          type="text"
          maxlength="64"
          bind:value={deviceName}
          disabled={busy}
        />
        <span class="field-help">{t("enrol.deviceNameHelp")}</span>
      </div>
    </div>
    {#if reasonText() !== null}
      <p class="msg msg-danger" role="alert" data-enrol-error={reason}>
        <Icon name="warning" />{reasonText()}
      </p>
    {/if}
    {#if homeScreenHint}
      <p class="msg" data-enrol-homescreen><Icon name="storage" />{t("enrol.homeScreen")}</p>
    {/if}
    <div class="actions">
      <button type="submit" class="btn btn-primary" disabled={!canJoin}>{t("enrol.join")}</button>
    </div>
  </form>
</section>

<style>
  /* Layout only. */
  .intro {
    margin: 0 0 var(--s-4);
  }

  .fields {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(16rem, 1fr));
    gap: var(--s-4);
    align-items: start;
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
