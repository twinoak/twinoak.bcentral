<script lang="ts">
  // Setup mode (P4-06, contract/sync-protocol.md "Box lifecycle"): when `/auth/me` says the
  // box is in setup mode the app shows the portal routes and nothing else — no journal, no
  // sync, no radio. The wizard itself is P4-10's; this is its place, with what the box is
  // and what comes next.
  import { t } from "../i18n/index.svelte.ts";
  import Icon from "../components/Icon.svelte";
</script>

<h1 class="visually-hidden">{t("portal.title")}</h1>

<div class="column">
  <section class="card" aria-labelledby="portal-heading" data-portal>
    <h2 id="portal-heading" class="card-title">{t("portal.title")}</h2>
    <p class="msg msg-warn"><Icon name="warning" />{t("portal.setupMode")}</p>
    <p class="msg">{t("portal.pending")}</p>
  </section>
</div>

<style>
  /* Layout only. */
  .column {
    display: flex;
    flex-direction: column;
    gap: var(--s-4);
    max-width: 44rem;
  }

  .msg {
    margin: 0;
  }
</style>
