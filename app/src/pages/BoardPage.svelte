<script lang="ts">
  // The board (P4-13): the projector in the staff room. One screen everyone looks up at, with
  // no shell and nothing to click — open points with who is on them (P4-14: the assigned
  // contacts as chips, a quiet radio marked as on the strip), the radio messages that have not
  // arrived, the last twelve lines (unfiltered: the wall shows the whole operation), the quiet
  // radios, and whether the radio and the box are alive — derived
  // from the journal only (store/journalView.ts, store/handoverView.ts, lib/board.ts), live over
  // the sync client's stream (sync/index.ts: every entry, register and radio event bumps a
  // revision this page reloads on; a reconnect re-pulls from the last event id by itself),
  // large (the root is 28 or 36 px while this page is shown, styles/tokens.css `data-board-size`,
  // read from `?size=l|xl`). The header carries the incident with the drill chip and tint, the
  // hub's clock (this PC's clock plus the offset off the stream's heartbeat, every 15 s on
  // whichever hub the stream is on, sync/hubTime.svelte.ts — the projector PC's clock is not
  // trusted; a warn chip says when it is all there is, as it is until the first heartbeat),
  // the radio and uplink chips as the bar reads them (lib/statusChips.ts),
  // the operator on duty off the latest handover note, and a live chip; after 30 s without a
  // word from the stream a full-width band says so — the one place a band is right, because
  // on a wall nobody watches a chip (docs/design.md "As built"). The projector's browser is let
  // in like any client: the enrol and password cards show here when the hub asks. While the
  // journal holds more than one open operation (P5-27) the board shows the one open the longest
  // and says so in one line, cut to the width. Relative times
  // tick every 10 s, the clock every second; F or the one button toggles full screen; the
  // pointer hides after 3 s at rest. No row opens, nothing tints under the pointer.
  import EnrolCard from "../components/EnrolCard.svelte";
  import Icon from "../components/Icon.svelte";
  import LoginCard from "../components/LoginCard.svelte";
  import SeveralOpenNotice from "../components/SeveralOpenNotice.svelte";
  import StatusColumnHead from "../components/StatusColumnHead.svelte";
  import StatusSlots from "../components/StatusSlots.svelte";
  import { language, t, tText } from "../i18n/index.svelte.ts";
  import {
    CURSOR_HIDE_MS,
    boardFreshness,
    boardPoints,
    boardSizeFrom,
    boardUndelivered,
    latestRows,
    operatorOnDuty,
    pickBoardIncident,
    type BoardSize,
    type BoardUndelivered,
  } from "../lib/board.ts";
  import { certChip, uplinkChip } from "../lib/boxStatus.ts";
  import { incidentRevision } from "../lib/currentIncident.svelte.ts";
  import { formatElapsed } from "../lib/elapsed.ts";
  import { chipClass, DIRECTION_GLYPH, POINT_GLYPH, type ChipTint } from "../lib/journalRows.ts";
  import { batchText, formatDateTime, formatShortTime } from "../lib/journalText.ts";
  import { inflightText } from "../lib/sendState.ts";
  import { settings } from "../lib/settings.svelte.ts";
  import { isTextFieldTarget } from "../lib/shortcuts.ts";
  import { radioChip, uplinkChipModel, type Text } from "../lib/statusChips.ts";
  import { assignmentsByPoint } from "../store/assignments.ts";
  import { quietRadios } from "../store/handoverView.ts";
  import { isDrill, type OpenOperation } from "../store/incidents.ts";
  import {
    entriesForIncident,
    lastHeardByCounterparty,
    listOpenOperations,
    listRegister,
  } from "../store/index.ts";
  import {
    buildTimeline,
    currentText,
    pointsFor,
    type MessageView,
    type PointView,
  } from "../store/journalView.ts";
  import type { JournalEntry, RegisterEntry } from "../store/types.ts";
  import { auth, boxPortal, hubRadio, hubReload, hubTime, onBox, sync } from "../sync/index.ts";

  // Every open operation with the time it has been open since (P5-27): one by the rule.
  let open = $state.raw<OpenOperation[]>([]);
  let register: RegisterEntry[] = $state([]);
  let entries: JournalEntry[] = $state([]);
  let heard: Map<string, string> = $state(new Map());
  let loadError: string | null = $state(null);
  // Two ticks: the clock and the band's 30 s rule every second, the ages every 10 s.
  let clockMs = $state(Date.now());
  let agesMs = $state(Date.now());
  let size: BoardSize = $state(boardSizeFrom(location.hash, location.search));
  let idle = $state(false);
  let fullscreen = $state(false);

  const current = $derived(pickBoardIncident(open));
  const drill = $derived(isDrill(current));
  const labels = $derived(new Map(register.map((entry) => [entry.id, entry.label])));
  const rows = $derived(buildTimeline(entries));
  const latest = $derived(latestRows(rows));
  const allPoints = $derived(pointsFor(entries));
  const points = $derived(boardPoints(allPoints, agesMs));
  const pointsByOrigin = $derived(
    new Map<string, PointView>(allPoints.map((view) => [view.point.refersTo ?? "", view])),
  );
  const undelivered = $derived(boardUndelivered(rows));
  const quiet = $derived(
    quietRadios(register, heard, {
      nowMs: agesMs,
      blindAfterMs: settings.blindAfterMinutes * 60_000,
    }),
  );
  // The quiet radios by id, and whether they were ever heard: the marking on a point's chips.
  const quietIds = $derived(new Map(quiet.map((row) => [row.entry.id, row.at === null])));
  // Who is on each point (P4-14, store/assignments.ts), as register entries.
  const registerById = $derived(new Map(register.map((entry) => [entry.id, entry])));
  const assignments = $derived(
    new Map(
      [...assignmentsByPoint(entries)].map(([pointId, contactIds]) => [
        pointId,
        contactIds
          .map((contactId) => registerById.get(contactId))
          .filter((entry): entry is RegisterEntry => entry !== undefined),
      ]),
    ),
  );
  const operator = $derived(operatorOnDuty(entries, current));
  const queue = $derived(hubRadio.queue());

  // The header's chips, as the bar's rule reads the same stores (components/StatusChips.svelte).
  const radioState = $derived(hubRadio.state());
  const radioElapsed = $derived(hubRadio.elapsedMs(agesMs));
  const radio = $derived(
    radioChip({
      availability: hubRadio.availability(),
      state: radioState?.state ?? null,
      elapsedText:
        radioElapsed === null || radioState === null || !radioState.connected
          ? null
          : formatElapsed(radioElapsed),
      reason: radioState?.reason ?? null,
      blindAfterMinutes: radioState === null ? null : Math.round(radioState.blindAfterSeconds / 60),
      radioHubUrl: hubRadio.radioHubUrl(),
    }),
  );
  const boxStatus = $derived(boxPortal.status());
  const uplink = $derived(
    uplinkChipModel({
      onBox: onBox(),
      uplink: boxStatus === null ? null : uplinkChip(boxStatus.uplink),
      cert: boxStatus === null ? null : certChip(boxStatus.cert),
    }),
  );
  const freshness = $derived(boardFreshness(sync.phase(), sync.lastHeardAt(), clockMs));
  const silentFor = $derived(formatElapsed(clockMs - (sync.lastHeardAt() ?? clockMs)));
  const liveTint = $derived<ChipTint>(
    freshness === "offline"
      ? "danger"
      : freshness === "silent" || freshness === "lost" || freshness === "loggedOut"
        ? "warn"
        : "neutral",
  );
  const authPhase = $derived(auth.phase());
  const boxTime = $derived(hubTime.now(clockMs));
  const clockText = $derived(
    new Date(boxTime).toLocaleTimeString(language(), { timeStyle: "medium" }),
  );
  const clockFromHub = $derived(hubTime.offsetMs() !== null);

  function describe(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
  }

  async function reload() {
    try {
      const list = await listOpenOperations();
      register = await listRegister();
      heard = await lastHeardByCounterparty();
      const picked = pickBoardIncident(list);
      entries = picked === null ? [] : await entriesForIncident(picked.id);
      open = list;
      loadError = null;
    } catch (failure) {
      loadError = t("journal.loadFailed", { error: describe(failure) });
    }
  }

  // The band's sentence, or null while there is nothing to say.
  function bandText(): string | null {
    switch (freshness) {
      case "silent":
        return t("board.silentBand", { elapsed: silentFor });
      case "lost":
        return t("board.lostBand");
      case "offline":
        return t("board.offlineBand");
      default:
        return null;
    }
  }

  // Every entry, register entry or radio state the stream brings in reloads the board; so does
  // the switcher's close or reopen on this browser (there is none on the wall, but the route is
  // the app's).
  $effect(() => {
    sync.revision();
    hubRadio.revision();
    incidentRevision();
    void reload();
  });

  $effect(() => {
    const clock = setInterval(() => {
      clockMs = Date.now();
    }, 1000);
    const ages = setInterval(() => {
      agesMs = Date.now();
    }, 10_000);
    return () => {
      clearInterval(clock);
      clearInterval(ages);
    };
  });

  // The hub's time needs nothing from this page (P5-01): every heartbeat of the stream carries
  // it and sync/index.ts hands it to hubTime.

  // The board loads itself again when the hub list gains a hub the page was not loaded with
  // (P5-16, lib/hubReload.svelte.ts): nobody stands at the wall to press a button, and until
  // the reload the browser refuses the page that hub. Not while a card is up — someone may be
  // typing the code or the password — and only once the hub has served the document afresh;
  // when it has not, the 10 s tick asks again.
  $effect(() => {
    void agesMs;
    if (!hubReload.needed() || authPhase === "enrol" || authPhase === "password") {
      return;
    }
    void hubReload.reloadWhenFresh();
  });

  // The size on the root while the board is shown (tokens.css), re-read when the hash changes.
  $effect(() => {
    document.documentElement.setAttribute("data-board-size", size);
    return () => document.documentElement.removeAttribute("data-board-size");
  });

  $effect(() => {
    const onHashChange = () => {
      size = boardSizeFrom(location.hash, location.search);
    };
    window.addEventListener("hashchange", onHashChange);
    return () => window.removeEventListener("hashchange", onHashChange);
  });

  async function toggleFullscreen() {
    try {
      if (document.fullscreenElement === null) {
        await document.documentElement.requestFullscreen();
      } else {
        await document.exitFullscreen();
      }
    } catch {
      // The browser refused (no gesture, an iframe): the board stays as it is.
    }
  }

  // F toggles full screen — not while a text field has the focus (the password card); the
  // app's own shortcuts are not installed on this route (App.svelte).
  $effect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (
        (event.key === "f" || event.key === "F") &&
        !event.ctrlKey &&
        !event.altKey &&
        !event.metaKey &&
        !isTextFieldTarget(event.target as { tagName?: string } | null)
      ) {
        event.preventDefault();
        void toggleFullscreen();
      }
    };
    const onFullscreenChange = () => {
      fullscreen = document.fullscreenElement !== null;
    };
    window.addEventListener("keydown", onKeyDown);
    document.addEventListener("fullscreenchange", onFullscreenChange);
    return () => {
      window.removeEventListener("keydown", onKeyDown);
      document.removeEventListener("fullscreenchange", onFullscreenChange);
    };
  });

  // The pointer hides after three seconds at rest and comes back on a move.
  $effect(() => {
    let timer = setTimeout(() => {
      idle = true;
    }, CURSOR_HIDE_MS);
    const onMove = () => {
      idle = false;
      clearTimeout(timer);
      timer = setTimeout(() => {
        idle = true;
      }, CURSOR_HIDE_MS);
    };
    window.addEventListener("mousemove", onMove);
    return () => {
      clearTimeout(timer);
      window.removeEventListener("mousemove", onMove);
    };
  });

  function say(text: Text): string {
    return tText(text);
  }

  function label(entry: JournalEntry): string {
    return labels.get(entry.counterpartyId ?? "") ?? "";
  }

  function age(timestamp: string): string {
    return formatElapsed(agesMs - Date.parse(timestamp));
  }

  // A point's assigned contact as a chip: the warn pair while the radio is quiet (the
  // strip's rule), danger when never heard, grey otherwise.
  function assignedTint(entry: RegisterEntry): string {
    const never = quietIds.get(entry.id);
    return never === undefined ? "" : never ? "chip-danger" : "chip-warn";
  }

  // The line a point was opened from, as the Points card says it.
  function originText(view: PointView): string {
    const origin = view.origin;
    if (origin === undefined) {
      return "";
    }
    const time = formatShortTime(origin.timestamp);
    if (origin.type === "message_in" || origin.type === "message_out") {
      const glyph = DIRECTION_GLYPH[origin.type === "message_in" ? "in" : "out"];
      return `${glyph} ${label(origin)} · ${time}`;
    }
    return `${origin.operator} · ${time}`;
  }

  // The status column's words while the hub holds the message (the slots' tooltips).
  function inflight(messageId: string): string | null {
    const text = inflightText(messageId, queue);
    return text === null ? null : tText(text);
  }

  // An undelivered row's state word: given up; the hub's own words while it holds the message
  // (sending, attempt 2/3); else waiting, with the latest resend attempt.
  function stateText(item: BoardUndelivered): string {
    if (item.state === "givenUp") {
      return t("journal.status.given_up");
    }
    if (item.kind === "message") {
      const held = inflight(item.id);
      if (held !== null) {
        return held;
      }
    }
    return item.attempt === null
      ? t("journal.strip.waiting")
      : t("journal.strip.waitingAttempt", { attempt: item.attempt });
  }

  function liveText(): string {
    switch (freshness) {
      case "live":
        return t("board.live");
      case "connecting":
        return t("board.connecting");
      case "silent":
        return t("board.silent", { elapsed: silentFor });
      case "lost":
        return t("board.lost");
      case "offline":
        return t("sync.offline");
      default:
        return t("sync.loggedOut");
    }
  }
</script>

<!-- The time (to the minute: the wall has no room for seconds) with the point glyph after it
     when the line has a point, as the journal's time cell; the full date in the tooltip. -->
{#snippet timeCell(entry: JournalEntry)}
  {@const point = pointsByOrigin.get(entry.id)}
  <span class="row-time" title={formatDateTime(entry.timestamp)}>
    {formatShortTime(entry.timestamp)}{#if point !== undefined}<span
        class="row-point"
        data-state={point.state}
        aria-hidden="true"
      >
        {POINT_GLYPH[point.state]}
      </span>{/if}
  </span>
{/snippet}

{#snippet whoCell(entry: JournalEntry, direction: "out" | "in", name: string)}
  <span class="row-who">
    <span class="row-dir" aria-hidden="true">{DIRECTION_GLYPH[direction]}</span><span
      class="visually-hidden"
    >
      {t(`journal.type.message_${direction}`)}
    </span>{name}
    {#if entry.transport !== undefined && entry.transport !== "mesh"}
      <span class="row-meta">· {t(`send.transport.${entry.transport}`)}</span>
    {/if}
  </span>
{/snippet}

<!-- An outgoing message: the journal's line with its two slots when it has a chain. -->
{#snippet messageLine(view: MessageView)}
  {@const entry = view.entry}
  <li data-entry-id={entry.id} data-type="message_out" data-status={view.status}>
    {@render timeCell(entry)}
    {@render whoCell(entry, "out", label(entry))}
    <span class="row-body">{currentText(entry, view.corrections)}</span>
    {#if view.status !== null}
      <StatusSlots strip={view.strip} inflightText={inflight(entry.id)} />
    {/if}
  </li>
{/snippet}

<div
  class="board"
  data-board
  data-size={size}
  data-freshness={freshness}
  data-idle={idle ? "true" : undefined}
>
  <h1 class="visually-hidden">{t("board.title")}</h1>

  <header class="board-head" data-board-head>
    <div class="board-incident">
      {#if drill}
        <span class="chip chip-drill"><Icon name="drill" />{t("drill.onAir")}</span>
      {/if}
      <span class="board-incident-name" data-board-incident={current?.id ?? ""}>
        {current === null ? t("board.noIncident") : current.name}
      </span>
    </div>
    <div class="board-chips">
      <span class="chip {chipClass(radio.tint)}" data-chip="radio" data-tint={radio.tint}>
        <span class="chip-dot" class:chip-dot-outline={radioState?.state === "connecting"}></span>
        <span class="chip-label">{say(radio.label)}</span>
        {#if radio.detail !== null}
          <span class="chip-detail">· {say(radio.detail)}</span>
        {/if}
      </span>
      {#if uplink.visible}
        <span class="chip {chipClass(uplink.tint)}" data-chip="uplink" data-tint={uplink.tint}>
          {#if uplink.icon !== "dot"}<Icon name={uplink.icon} />{/if}
          <span class="chip-label">{say(uplink.label)}</span>
          {#if uplink.detail !== null}
            <span class="chip-detail">· {say(uplink.detail)}</span>
          {/if}
        </span>
      {/if}
      {#if operator !== null}
        <span class="chip" data-board-operator={operator}>
          {t("board.operator", { name: operator })}
        </span>
      {/if}
      <span class="chip {chipClass(liveTint)}" data-board-live={freshness} data-tint={liveTint}>
        <span class="chip-dot" class:chip-dot-outline={freshness !== "live"}></span>{liveText()}
      </span>
      {#if !clockFromHub}
        <span class="chip chip-warn" data-board-clock-source="local">
          <Icon name="clock" />{t("board.clockLocal")}
        </span>
      {/if}
    </div>
    <time
      class="board-clock"
      datetime={new Date(boxTime).toISOString()}
      data-board-clock={clockFromHub ? "hub" : "local"}
    >
      {clockText}
    </time>
    <button
      type="button"
      class="btn btn-quiet btn-compact board-fullscreen"
      onclick={toggleFullscreen}
    >
      {fullscreen ? t("board.exitFullscreen") : t("board.fullscreen")}
    </button>
  </header>

  <!-- The staleness band (docs/design.md "As built", P4-13): warn after 30 s without a word
       from the stream and at once when the stream is lost, danger when no hub answers. -->
  {#if bandText() !== null}
    <p
      class="board-band"
      data-board-band={freshness}
      data-tint={freshness === "offline" ? "danger" : "warn"}
      role="status"
    >
      <Icon name="warning" />{bandText()}
    </p>
  {/if}

  <!-- The board loaded itself again for a hub and its browser still refuses it (P5-23,
       lib/hubReload.svelte.ts): one line, so the wall does not wait silently for a failover
       that cannot happen. -->
  {#if hubReload.stuck()}
    <p class="msg msg-warn" role="status" data-board-refused>
      <Icon name="warning" />{t("board.stillRefused")}
    </p>
  {/if}

  <!-- More than one open operation (P5-27): the board shows the one open the longest, and one
       line, cut to the width, names them all. No new visual. -->
  <SeveralOpenNotice {open} cut />

  <!-- Getting in (P4-06): the projector's browser is a client like any other. -->
  {#if authPhase === "enrol" || auth.newDevice() !== null}
    <div class="board-gate"><EnrolCard /></div>
  {:else if authPhase === "password"}
    <div class="board-gate"><LoginCard /></div>
  {/if}

  {#if loadError}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{loadError}</p>
  {/if}

  <div class="board-columns">
    <!-- 1. Open points: title, age, origin, oldest first; closed in the last ten minutes struck
         through at the bottom. -->
    <section class="card board-col" aria-labelledby="board-points-heading" data-board-col="points">
      <h2 id="board-points-heading" class="card-title">
        <span>
          {t("handover.points.title")}
          <span class="count">{points.filter((row) => !row.closed).length}</span>
        </span>
      </h2>
      {#if points.length === 0}
        <p class="msg">{t("handover.points.empty")}</p>
      {:else}
        <div class="rows-box">
          <ol class="rows board-points" data-board-points>
            {#each points as row (row.view.point.id)}
              <li
                data-point-id={row.view.point.id}
                data-state={row.view.state}
                data-closed={row.closed ? "true" : undefined}
              >
                <span class="row-body">{row.view.title}</span>
                <span class="row-time" title={formatDateTime(row.view.openedAt)}>
                  {#if row.closed}
                    {t("board.points.closed", {
                      time: formatShortTime(row.view.closedAt ?? row.view.point.timestamp),
                    })}
                  {:else}
                    {age(row.view.openedAt)}
                  {/if}
                </span>
                <span class="row-meta board-origin">{originText(row.view)}</span>
                <!-- Who is on the point (P4-14): chips, quiet radios marked as on the strip. -->
                {#if (assignments.get(row.view.point.id) ?? []).length > 0}
                  <span class="board-assigned" data-board-assigned={row.view.point.id}>
                    {#each assignments.get(row.view.point.id) ?? [] as entry (entry.id)}
                      <span
                        class="chip {assignedTint(entry)}"
                        data-assigned={entry.id}
                        data-quiet={quietIds.has(entry.id) ? "true" : undefined}
                      >
                        {#if quietIds.get(entry.id) === true}<span class="glyph">
                            !
                          </span>{/if}{entry.label}
                      </span>
                    {/each}
                  </span>
                {/if}
              </li>
            {/each}
          </ol>
        </div>
      {/if}
    </section>

    <!-- 2. Undelivered messages: recipient and state, the text and the age under them, oldest
         first; a running send-to-all as one row with its progress. -->
    <section
      class="card board-col"
      aria-labelledby="board-undelivered-heading"
      data-board-col="undelivered"
    >
      <h2 id="board-undelivered-heading" class="card-title">
        <span>
          {t("handover.undelivered.title")} <span class="count">{undelivered.length}</span>
        </span>
      </h2>
      {#if undelivered.length === 0}
        <p class="msg">{t("handover.undelivered.empty")}</p>
      {:else}
        <div class="rows-box">
          <ol class="rows board-undelivered" data-board-undelivered>
            {#each undelivered as item (item.id)}
              <li data-entry-id={item.id} data-kind={item.kind} data-state={item.state}>
                <span class="row-who">
                  <span class="row-dir" aria-hidden="true">
                    {DIRECTION_GLYPH.out}
                  </span>{item.kind === "batch"
                    ? t("journal.batch.toAll", { n: item.progress?.total ?? 0 })
                    : (labels.get(item.counterpartyId ?? "") ?? "")}
                </span>
                <span
                  class="row-strip chip {chipClass(item.state === 'givenUp' ? 'danger' : 'warn')}"
                  data-board-state={item.state}
                >
                  {#if item.progress !== null}
                    {t("board.undelivered.progress", {
                      delivered: item.progress.delivered,
                      total: item.progress.total,
                    })}{#if item.progress.givenUp > 0}
                      · {t("journal.batch.counter.given_up", { n: item.progress.givenUp })}{/if}
                  {:else}
                    {stateText(item)}
                  {/if}
                </span>
                <span class="row-body">
                  {item.kind === "batch" ? batchText(item.text, item.drill) : item.text}
                </span>
                <span class="row-time" title={formatDateTime(item.entry.timestamp)}>
                  {age(item.entry.timestamp)}
                </span>
              </li>
            {/each}
          </ol>
        </div>
      {/if}
    </section>

    <!-- 3. Latest: the journal's last twelve rows, newest first, exactly the journal's cells
         with the status column under its labels. -->
    <section class="card board-col" aria-labelledby="board-latest-heading" data-board-col="latest">
      <h2 id="board-latest-heading" class="card-title">
        <span>{t("board.latest.title")} <span class="count">{latest.length}</span></span>
      </h2>
      {#if latest.length === 0}
        <p class="msg">{t("journal.entries.empty")}</p>
      {:else}
        <div class="rows-box">
          <StatusColumnHead />
          <ol class="rows board-latest" data-board-latest>
            {#each latest as row (row.id)}
              {#if row.kind === "message"}
                {@render messageLine(row.message)}
              {:else if row.kind === "batch"}
                <li data-entry-id={row.id} data-type="batch">
                  {@render timeCell(row.entry)}
                  {@render whoCell(
                    row.entry,
                    "out",
                    t("journal.batch.toAll", { n: row.counters.total }),
                  )}
                  <span class="row-body">{batchText(row.body, row.drill)}</span>
                  <StatusSlots counters={row.counters} />
                </li>
              {:else}
                {@const entry = row.entry}
                <li data-entry-id={entry.id} data-type={entry.type}>
                  {@render timeCell(entry)}
                  {#if entry.type === "message_in"}
                    {@render whoCell(entry, "in", label(entry))}
                  {:else}
                    <span class="row-who">{entry.operator}</span>
                  {/if}
                  <span class="row-body">
                    {#if entry.type === "status_change"}
                      {t(`journal.status.${entry.newStatus ?? "pending"}`)}{#if entry.text}
                        · {currentText(entry, row.corrections)}{/if}
                    {:else}
                      {currentText(entry, row.corrections)}
                    {/if}
                  </span>
                </li>
              {/if}
            {/each}
          </ol>
        </div>
      {/if}
    </section>
  </div>

  <!-- The strip at the bottom: the radios not heard from within the blind time (Settings),
       quietest first, as chips. -->
  <section class="card board-quiet" aria-labelledby="board-quiet-heading" data-board-quiet>
    <h2 id="board-quiet-heading" class="card-title">
      <span>{t("handover.quiet.title")} <span class="count">{quiet.length}</span></span>
    </h2>
    {#if quiet.length === 0}
      <span class="msg">{t("handover.quiet.empty", { n: settings.blindAfterMinutes })}</span>
    {:else}
      <div class="board-quiet-chips">
        {#each quiet as row (row.entry.id)}
          <span
            class="chip {row.at === null ? 'chip-danger' : 'chip-warn'}"
            data-register-id={row.entry.id}
            data-never={row.at === null ? "true" : undefined}
          >
            {#if row.at === null}
              <span class="glyph">!</span>{t("board.quiet.never", { label: row.entry.label })}
            {:else}
              {t("board.quiet.since", { label: row.entry.label, elapsed: age(row.at) })}
            {/if}
          </span>
        {/each}
      </div>
    {/if}
  </section>
</div>

<style>
  /* Layout only: the look is components.css's `.board*`; the one card the gate shows keeps the
     journal's width. */
  .board-gate {
    max-width: 44rem;
  }
</style>
