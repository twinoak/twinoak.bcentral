<script lang="ts">
  // The MeshCore tab (P3-01; P0-05's compose form): one message over the radio, and nothing
  // else — recipient, text, Send. No transport choice: the transport is mesh, always; what
  // the operator writes in by hand is the New record tab (ManualEntryForm). Since P4-06 the
  // radio is the hub's: Send posts `/radio/send` (sync/radio.svelte.ts) and the hub writes the
  // message_out — the text as typed (text-protocol.md v2), the ØVELSE prefix in front in a
  // drill, the 160-byte rule counted there; the meta line here counts the bytes too, for
  // feedback, and Send is disabled over the limit. The hub's answer lands in the local store at
  // once and the parent reloads. With no hub reachable, on a hub without a radio (the internet
  // hub: "the radio is on the box") or without a session, the tab is disabled with the one-line
  // reason: records, points and notes keep working on the New record tab meanwhile.
  //
  // Reply from the row (P1-02): the parent calls prefill() with the sender of an incoming
  // mesh message (lib/composePrefill.ts routes a reply by its transport); the form takes the
  // recipient, focuses the text, scrolls itself into view and shows "Replying to: …" as an
  // inline message with a ✕ that drops the link. The message is then sent with refersTo =
  // the incoming entry's id. The Point select (P4-14) — none, or one of the incident's open
  // points — is the message's one tag (`pointIds`), set by the hub as the client asked; it
  // defaults to the point the operator last used in this session, and a reply to the incoming
  // message's point. Keys inside the form: Esc drops the link, Ctrl+Enter sends.
  // The N shortcut (P1-09) puts the cursor in the text from anywhere; `onreveal` lets the
  // parent show the form first (it sits under a tab in the journal's compose card, P2-03).
  //
  // One line of fields (recipient, the text that grows as it is typed, Send) and a 14 px
  // meta line under it: the compose card sits above the journal's rows, and the rows are
  // what the screen is for. The look is components.css's `.field` / `.btn` / `.msg`; this
  // file lays nothing out of its own but the line.
  import { tick } from "svelte";
  import { t } from "../i18n/index.svelte.ts";
  import type { MeshCorePrefill } from "../lib/composePrefill.ts";
  import { lastUsedPointId, noteUsedPoint } from "../lib/pointFilter.svelte.ts";
  import { hasOperatorName } from "../lib/settings.svelte.ts";
  import { onShortcut } from "../lib/shortcutDispatch.ts";
  import { chosenTags } from "../store/assignments.ts";
  import { openPoints, type PointView } from "../store/journalView.ts";
  import type { JournalEntry, RegisterEntry } from "../store/types.ts";
  import { MAX_MESSAGE_BYTES, previewText, replySnippet } from "../store/outgoing.ts";
  import { radioContacts } from "../store/register.ts";
  import { hubRadio, radioErrorText } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  interface Props {
    incidentId: string;
    // True in a drill incident (P1-05): the meta line and the byte counter carry the ØVELSE
    // prefix the hub will put in front of the text.
    drill?: boolean;
    // The register, sorted as the parent wants it shown; the form lists the contacts with a
    // radio.
    register: readonly RegisterEntry[];
    // The incident's points (P4-14): the Point select offers the open ones; the message is
    // tagged with the chosen one.
    points?: readonly PointView[];
    // Called with the message_out the hub wrote; the parent reloads its list.
    onsent: (message: JournalEntry) => void;
    // Called before the form takes the focus (N, a reply): the parent brings it into view —
    // the journal switches to its tab.
    onreveal?: () => void;
  }
  let { incidentId, drill = false, register, points = [], onsent, onreveal }: Props = $props();

  const recipients = $derived(radioContacts(register));
  const open = $derived(openPoints(points));
  const openIds = $derived(new Set(open.map((view) => view.point.id)));

  let counterpartyId = $state("");
  // The point the message is tagged with (P4-14), "" for none: the Point select.
  let pointId = $state("");
  let body = $state("");
  let busy = $state(false);
  let error: string | null = $state(null);
  // The incoming message the next send answers, or null when it answers nothing.
  let replying: JournalEntry | null = $state(null);

  let form: HTMLFormElement | undefined = $state(undefined);
  let textField: HTMLTextAreaElement | undefined = $state(undefined);

  // The text as it will go out: the drill prefix and the byte count (store/outgoing.ts).
  const preview = $derived(previewText(body, drill));
  // Why the tab is disabled, or null while the hub with the radio answers (P4-06).
  const availability = $derived(hubRadio.availability());
  const disabledReason = $derived(
    availability === "offline"
      ? t("send.offline")
      : availability === "noRadioHere"
        ? t("send.radioElsewhere")
        : availability === "loggedOut"
          ? t("send.loggedOut")
          : null,
  );
  const canSend = $derived(
    hasOperatorName() &&
      counterpartyId !== "" &&
      !preview.empty &&
      !preview.tooLong &&
      disabledReason === null &&
      !busy,
  );

  async function focusText() {
    onreveal?.();
    await tick();
    form?.scrollIntoView({ block: "nearest", behavior: "smooth" });
    textField?.focus();
  }

  // N: the cursor goes to the message text, from anywhere on the screen.
  $effect(() =>
    onShortcut("newMessage", () => {
      void focusText();
      return true;
    }),
  );

  // The Point select follows the point the operator last used in this session
  // (lib/pointFilter.svelte.ts: stood in, chose, sent or recorded with); a point that has
  // closed since reads as none. Choosing in the select is a use too, so the two compose
  // forms and the filter agree.
  $effect(() => {
    const last = lastUsedPointId();
    pointId = last !== null && openIds.has(last) ? last : "";
  });

  function choosePoint(event: Event) {
    noteUsedPoint((event.currentTarget as HTMLSelectElement).value);
  }

  // Answer an incoming mesh message: its sender becomes the recipient, the text field gets
  // the cursor and the form comes into view; the reply defaults to the incoming message's
  // point when it has one that is open. The sender's register entry is in the register the
  // form shows: the hub creates one for every sender.
  export async function prefill(intent: MeshCorePrefill): Promise<void> {
    counterpartyId = intent.counterpartyId;
    replying = intent.replyTo;
    if (intent.pointId !== null && openIds.has(intent.pointId)) {
      noteUsedPoint(intent.pointId);
    }
    error = null;
    await focusText();
  }

  function dropReply() {
    replying = null;
  }

  async function send() {
    if (!canSend) {
      return;
    }
    busy = true;
    error = null;
    try {
      const tags = chosenTags(pointId);
      const message = await hubRadio.send({
        incidentId,
        counterpartyId,
        text: body.trim(),
        ...(replying === null ? {} : { refersTo: replying.id }),
        ...(tags === undefined ? {} : { pointIds: tags }),
      });
      body = "";
      replying = null;
      noteUsedPoint(pointId);
      onsent(message);
    } catch (failure) {
      error = t("send.composeFailed", { error: radioErrorText(failure) });
    } finally {
      busy = false;
    }
  }

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    await send();
  }

  // Esc drops the reply link (and nothing else: the fields keep what they have); Ctrl+Enter
  // sends. Both only while the focus is inside this form. preventDefault tells the window
  // listener (lib/shortcutDispatch.ts) the key was taken.
  function onkeydown(event: KeyboardEvent) {
    if (event.key === "Escape" && replying !== null) {
      event.preventDefault();
      dropReply();
      return;
    }
    if (event.key === "Enter" && event.ctrlKey && !event.altKey && !event.metaKey) {
      event.preventDefault();
      void send();
    }
  }
</script>

<!-- The keys are the form's, not one field's: Esc drops the reply link and Ctrl+Enter sends
     wherever in the form the focus is (the text, the recipient, the ✕). -->
<!-- svelte-ignore a11y_no_noninteractive_element_interactions -->
<form class="compose" bind:this={form} onsubmit={submit} {onkeydown} data-radio={availability}>
  {#if !hasOperatorName()}
    <p class="msg msg-warn" role="alert"><Icon name="warning" />{t("send.noOperator")}</p>
  {/if}

  {#if replying !== null}
    <p class="msg replying" role="status" data-replying-to={replying.id}>
      <Icon name="reply" />
      <span class="replying-text">
        {t("send.replyingTo", { text: replySnippet(replying.text ?? "") })}
      </span>
      <button
        type="button"
        class="btn btn-quiet btn-icon drop"
        aria-label={t("send.dropReply")}
        title={t("send.dropReply")}
        onclick={dropReply}
      >
        <Icon name="close" />
      </button>
    </p>
  {/if}

  <div class="line">
    <div class="field recipient">
      <label for="send-recipient">{t("send.recipient")}</label>
      <select
        id="send-recipient"
        bind:value={counterpartyId}
        disabled={recipients.length === 0 || disabledReason !== null}
      >
        <option value="">{t("send.recipient.choose")}</option>
        {#each recipients as entry (entry.id)}
          <option value={entry.id}>{entry.label}</option>
        {/each}
      </select>
    </div>

    <!-- The point the message is tagged with (P4-14): none, or one of the open points. -->
    <div class="field point">
      <label for="send-point">{t("journal.point.select")}</label>
      <select
        id="send-point"
        bind:value={pointId}
        onchange={choosePoint}
        disabled={disabledReason !== null}
        data-point-select
      >
        <option value="">{t("journal.point.none")}</option>
        {#each open as view (view.point.id)}
          <option value={view.point.id}>{view.title}</option>
        {/each}
      </select>
    </div>

    <div class="field field-grow text">
      <label for="send-text">{t("send.text")}</label>
      <textarea
        id="send-text"
        rows="1"
        bind:this={textField}
        bind:value={body}
        disabled={disabledReason !== null}
        aria-invalid={preview.tooLong}
        aria-describedby="send-meta"></textarea>
    </div>

    <button type="submit" class="btn btn-primary" disabled={!canSend}>
      <Icon name="send" />{t("send.send")}
    </button>
  </div>

  <!-- The meta line: how the text goes out (as typed, or with the drill prefix), the byte
       counter, the key. -->
  <div class="meta field-help" id="send-meta">
    <span>
      {preview.prefix === ""
        ? t("send.textHelp")
        : t("send.textHelpPrefix", { prefix: preview.prefix })}
    </span>
    <span class="counter" class:field-error={preview.tooLong} role="status">
      {t("send.bytes", { n: preview.bytes, max: MAX_MESSAGE_BYTES })}
    </span>
    <span>{t("send.shortcut")}</span>
  </div>

  {#if preview.tooLong}
    <p class="field-error" role="alert">
      <Icon name="warning" />{t("send.tooLong", { n: preview.bytes, max: MAX_MESSAGE_BYTES })}
    </p>
  {/if}
  {#if recipients.length === 0}
    <p class="msg msg-warn"><Icon name="warning" />{t("send.recipient.noRadio")}</p>
  {/if}
  <!-- The one-line reason the tab is disabled (P4-06): not connected to the box, the radio is
       on the box, or not logged in. -->
  {#if disabledReason !== null}
    <p class="msg msg-danger" role="status" data-send-disabled={availability}>
      <Icon name="warning" />{disabledReason}
    </p>
  {/if}
  {#if error}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}
</form>

<style>
  /* Layout only. */
  .compose {
    display: flex;
    flex-direction: column;
    gap: var(--s-1);
  }

  .line {
    display: flex;
    flex-wrap: wrap;
    align-items: flex-end;
    gap: var(--s-3);
  }

  .recipient {
    flex: 0 1 14rem;
  }

  .point {
    flex: 0 1 14rem;
  }

  .text {
    flex: 1 1 18rem;
  }

  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: var(--s-1) var(--s-4);
    margin: 0;
  }

  .counter {
    margin-left: auto;
    font-variant-numeric: tabular-nums;
  }

  .replying {
    align-items: center;
  }

  .replying-text {
    flex: 1;
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }

  .drop {
    width: 1.75rem;
    min-height: 1.75rem;
  }

  p {
    margin: 0;
  }
</style>
