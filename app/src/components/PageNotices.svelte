<script lang="ts">
  // The notices across the page's width (P5-16): the two things only a reload — or a closed tab
  // — puts right, said where nobody misses them.
  //
  //   the database  another tab holds back an upgrade of the browser's database ("blocked"), or
  //                 this tab is the old one and has let go of it ("superseded": the Reload
  //                 button is all that is left to do here) — lib/dbNotice.svelte.ts.
  //   the hub list  the box named an internet hub after this page was loaded; the page's own
  //                 Content-Security-Policy refuses it until the page is loaded again
  //                 (lib/hubReload.svelte.ts). The board shows no such notice: it reloads
  //                 itself (`hubNotice` false).
  //
  // Nothing here reloads by itself: someone may be typing below.
  import { t } from "../i18n/index.svelte.ts";
  import { dbNotice } from "../lib/dbNotice.svelte.ts";
  import { hubReload } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  interface Props {
    hubNotice?: boolean;
  }
  let { hubNotice = true }: Props = $props();

  const database = $derived(dbNotice.notice());
  const hub = $derived(hubNotice && hubReload.needed());
  let busy = $state(false);

  async function reloadForHub() {
    busy = true;
    try {
      await hubReload.reload();
    } finally {
      busy = false;
    }
  }
</script>

{#if database !== null}
  <div class="notice-band" role="alert" data-db-notice={database}>
    <p class="msg"><Icon name="warning" />{t("db.blocked")}</p>
    {#if database === "superseded"}
      <button type="button" class="btn btn-compact" onclick={() => location.reload()}>
        {t("update.reload")}
      </button>
    {/if}
  </div>
{/if}
{#if hub}
  <div class="notice-band" role="status" data-reload-notice>
    <p class="msg"><Icon name="warning" />{t("sync.reloadForHub")}</p>
    <button type="button" class="btn btn-compact" disabled={busy} onclick={reloadForHub}>
      {t("update.reload")}
    </button>
  </div>
{/if}
