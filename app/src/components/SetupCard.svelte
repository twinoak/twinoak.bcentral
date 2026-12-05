<script lang="ts">
  // First run (P2-03, docs/design.md §The shell): the card at the top of the journal while
  // no operator name is set — the name and the clock confirm, one Start button. The name is
  // the one thing that has to be there (every entry carries it); the clock can wait and has
  // its chip in the top bar. The radio is the box's since P4-06 (the radio chip shows it;
  // nothing to connect here). Saving the name is what makes the card go: JournalPage shows
  // it while hasOperatorName() is false.
  import { language, t } from "../i18n/index.svelte.ts";
  import { clockTrust, setClockConfirmed } from "../lib/clock.svelte.ts";
  import { updateSettings } from "../lib/settings.svelte.ts";
  import { showToast } from "../lib/toast.svelte.ts";

  let name = $state("");

  // The PC's clock, shown so the operator can judge it before ticking the box; ticks once a
  // second while the card is on the screen.
  function formatClock(date: Date): string {
    return date.toLocaleTimeString(language(), { timeStyle: "medium" });
  }
  let clockNow = $state(formatClock(new Date()));
  $effect(() => {
    const timer = setInterval(() => {
      clockNow = formatClock(new Date());
    }, 1000);
    return () => clearInterval(timer);
  });

  function start(event: SubmitEvent) {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === "") {
      return;
    }
    updateSettings({ operatorName: trimmed });
    showToast(t("settings.saved"));
  }
</script>

<section class="card setup" aria-labelledby="setup-title" data-setup-card>
  <h2 class="card-title" id="setup-title">{t("setup.title")}</h2>
  <p class="msg intro">{t("setup.intro")}</p>
  <form onsubmit={start}>
    <div class="fields">
      <div class="field">
        <label for="setup-name">{t("settings.operatorName")}</label>
        <input id="setup-name" type="text" autocomplete="name" required bind:value={name} />
        <span class="field-help">{t("settings.operatorNameHelp")}</span>
      </div>

      <!-- Session state (lib/clock.svelte.ts), the same box as the clock chip's popover. -->
      <div class="field">
        <span class="field-label">{t("settings.clock")}</span>
        <label class="check">
          <input
            type="checkbox"
            checked={clockTrust() !== "unknown"}
            disabled={clockTrust() === "ntp"}
            onchange={(event) => setClockConfirmed(event.currentTarget.checked)}
          />
          {t("settings.clockConfirm")}
        </label>
        <span class="field-help">{t("settings.clockNow", { time: clockNow })}</span>
      </div>
    </div>

    <div class="actions">
      <button type="submit" class="btn btn-primary" disabled={name.trim() === ""}>
        {t("setup.start")}
      </button>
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

  .actions {
    display: flex;
    justify-content: flex-end;
    margin-top: var(--s-4);
  }
</style>
