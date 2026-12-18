<script lang="ts">
  // The shell (P2-02, docs/design.md §The shell): one 56 px bar on every screen, and nothing
  // below it but the page. Left to right: the wordmark, the incident (its switcher opens from
  // it; the drill chip beside it while a drill is current), the status cluster, the
  // navigation, the operator and the language. The bar's tint is the drill pair while a
  // drill is current (`[data-drill="true"]` on the root, App.svelte); components.css has the
  // `.shell*` rules. After the operation, the point filter as a chip with ✕ while the journal
  // is filtered to one point (P4-14). The ? button opens the keyboard-shortcuts card (P1-09). The operator
  // chip opens a popover (P4-06): the name, Settings, and "Let someone in" — the invitation
  // code a logged-in staff device reads out to a newcomer (docs/security.md, vouching).
  import { t } from "../i18n/index.svelte.ts";
  import { clearPointFilter, pointFilter } from "../lib/pointFilter.svelte.ts";
  import { closePopover, popoverOpen, togglePopover } from "../lib/popover.svelte.ts";
  import { hashFor, navigate, route } from "../lib/router.svelte.ts";
  import { hasOperatorName, settings } from "../lib/settings.svelte.ts";
  import { openHelp } from "../lib/shortcutHelp.svelte.ts";
  import { versionLabel } from "../lib/version.ts";
  import { auth, sync } from "../sync/index.ts";
  import Icon from "./Icon.svelte";
  import IncidentSwitcher from "./IncidentSwitcher.svelte";
  import InvitationPopover from "./InvitationPopover.svelte";
  import LanguageSelect from "./LanguageSelect.svelte";
  import Popover from "./Popover.svelte";
  import StatusChips from "./StatusChips.svelte";

  // The point the journal is filtered to (P4-14, lib/pointFilter.svelte.ts): a chip after the
  // operation with ✕ to show all again.
  const filter = $derived(pointFilter());

  // Handover and Send to all are hidden from the bar for now (2026-11-16, Thomas): the pages
  // and their routes stay and are reachable by URL; only the links and the G H chord are off.
  const NAV = ["journal", "register", "settings"] as const;
  const POPOVER = "operator";

  let operatorButton: HTMLButtonElement | undefined = $state(undefined);
  // "Let someone in" needs a session on a hub that answers.
  const canInvite = $derived(
    auth.phase() === "loggedIn" &&
      (sync.phase() === "live" || sync.phase() === "stale" || sync.phase() === "syncing"),
  );

  function toggleOperator() {
    if (!hasOperatorName()) {
      navigate("journal");
      return;
    }
    togglePopover(POPOVER);
  }

  function closeOperator() {
    closePopover(POPOVER);
    operatorButton?.focus();
  }
</script>

<!-- `no-print`: the print views print the page alone (styles/base.css). -->
<header class="shell no-print">
  <a
    class="shell-brand"
    href={hashFor("journal")}
    title={t("topbar.about", { version: versionLabel() })}
  >
    {t("app.name")}
  </a>

  <IncidentSwitcher />

  {#if filter !== null}
    <span
      class="chip chip-accent"
      data-point-filter={filter.id}
      title={t("journal.points.filterHelp")}
    >
      <span class="chip-label">{t("journal.filter.chip", { title: filter.title })}</span>
      <button
        type="button"
        class="chip-remove"
        aria-label={t("journal.filter.clear")}
        title={t("journal.filter.clear")}
        onclick={clearPointFilter}
      >
        <Icon name="close" />
      </button>
    </span>
  {/if}

  <StatusChips />

  <div class="shell-right">
    <nav class="shell-nav" aria-label={t("nav.label")}>
      {#each NAV as to (to)}
        <a class="tab" href={hashFor(to)} aria-current={route() === to ? "page" : undefined}>
          {t(`nav.${to}`)}
        </a>
      {/each}
    </nav>

    <div class="shell-end">
      <!-- The operator: the name, and its popover (the settings, Let someone in); without a
         name, the journal, where the setup card asks for it (P2-03). -->
      <div class="popover-host" data-operator>
        <button
          type="button"
          class="chip"
          class:chip-warn={!hasOperatorName()}
          title={hasOperatorName()
            ? t("topbar.operator", { name: settings.operatorName })
            : t("topbar.noOperator")}
          aria-expanded={popoverOpen() === POPOVER}
          onclick={toggleOperator}
          bind:this={operatorButton}
        >
          <span class="chip-label">
            {hasOperatorName() ? settings.operatorName : t("topbar.noOperator")}
          </span>
        </button>
        {#if popoverOpen() === POPOVER}
          <Popover
            id="popover-operator"
            title={t("topbar.operator", { name: settings.operatorName })}
            sentences={canInvite ? [] : [t("invite.needsHub")]}
            action={{
              label: t("nav.settings"),
              onclick: () => {
                closeOperator();
                navigate("settings");
              },
            }}
            onclose={closeOperator}
          >
            {#if canInvite}
              <InvitationPopover />
            {/if}
          </Popover>
        {/if}
      </div>
      <LanguageSelect id="topbar-language" class="shell-select" />
      <button
        type="button"
        class="btn btn-quiet btn-icon"
        aria-label={t("shortcuts.open")}
        title={t("shortcuts.open")}
        onclick={openHelp}
      >
        ?
      </button>
    </div>
  </div>
</header>
