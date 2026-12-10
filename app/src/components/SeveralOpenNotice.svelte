<script lang="ts">
  // The one warning line while a journal holds more than one open operation (P5-27,
  // lib/openOperations.ts): each open operation with the time it has been open since, and that
  // the one that should not be open is to be closed. Shown in the switcher, at the top of the
  // journal page and on the board; nothing while one or none is open. A plain `.msg msg-warn`
  // paragraph, no new visual; `cut` keeps it to one line with an ellipsis (the board, where a
  // second line would push the columns down).
  import { severalOpenText } from "../lib/openOperations.ts";
  import type { OpenOperation } from "../store/incidents.ts";
  import Icon from "./Icon.svelte";

  let { open, cut = false }: { open: readonly OpenOperation[]; cut?: boolean } = $props();

  const text = $derived(severalOpenText(open));
</script>

{#if text !== null}
  <p
    class="msg msg-warn"
    role="status"
    data-several-open={open.length}
    data-cut={cut ? "true" : undefined}
  >
    <Icon name="warning" /><span class="several-open-text">{text}</span>
  </p>
{/if}

<style>
  /* Layout only: the look is `.msg msg-warn` (components.css). */
  p[data-cut="true"] {
    flex-wrap: nowrap;
  }

  p[data-cut="true"] .several-open-text {
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
</style>
