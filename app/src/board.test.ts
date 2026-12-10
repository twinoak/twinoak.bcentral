// The board (P4-13) on the sources, since there is no component test harness: the route, the
// page without the shell and without interaction (one button, no link, no row that opens, no
// hover tint), the two sizes on the root at 28 and 36 px with nothing under 20 px, the band in
// the component sheet, the Settings link, the catalogs, and the 1920 × 1080 capture in the
// screenshot set. The rules themselves are lib/board.test.ts and sync/hubTime.test.ts.

import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

const srcDir = fileURLToPath(new URL(".", import.meta.url));
const appDir = join(srcDir, "..");

function read(file: string): string {
  return readFileSync(join(srcDir, file), "utf8");
}

function styleBlock(text: string): string {
  const match = /<style[^>]*>([\s\S]*?)<\/style>/.exec(text);
  return match?.[1] ?? "";
}

function markup(text: string): string {
  return text.replace(/<style[^>]*>[\s\S]*?<\/style>/, "").replace(/<!--[\s\S]*?-->/g, "");
}

const NOT_LAYOUT =
  /^\s*(color|background[\w-]*|border(-[\w-]+)?-color|border|box-shadow|outline|font-size|font-weight|opacity)\s*:/m;

describe("the board (P4-13)", () => {
  const page = read("pages/BoardPage.svelte");

  it("is a route of its own, shown without the shell, the toast and the shortcuts", () => {
    const router = read("lib/router.svelte.ts");
    expect(router).toContain('| "board"');
    expect(router).toContain('const BOARD_HASH = "#/board"');
    expect(router).toContain("hash.startsWith(`${BOARD_HASH}?`)");
    const app = read("App.svelte");
    expect(app).toContain('route() === "board"');
    expect(app).toContain('{#if shown === "board"}\n  <!--');
    expect(app).toContain("<BoardPage />\n{:else}\n  <TopBar />");
    expect(app).toContain('if (shown === "board") {\n      return;\n    }');
    // The toast and the overlay are inside the else branch: nothing floats on the wall.
    expect(app.indexOf("<Toast />")).toBeGreaterThan(app.indexOf("{:else}\n  <TopBar />"));
  });

  it("has no interaction beyond full screen: one button, no link, no row that opens, no hover", () => {
    const text = markup(page);
    const buttons = [...text.matchAll(/<button\b[^>]*>/g)].map((match) => match[0]);
    expect(buttons).toHaveLength(1);
    expect(buttons[0]).toContain("board-fullscreen");
    expect(buttons[0]).toMatch(/class="[^"]*\bbtn\b/);
    expect(text).not.toMatch(/<a\b/);
    expect(text).not.toContain("<Row");
    expect(text).not.toContain('role="button"');
    expect(text).not.toContain("onclick={() =>");
    expect(text).not.toContain("<input");
    expect(styleBlock(page)).not.toMatch(NOT_LAYOUT);
    expect(styleBlock(page)).not.toContain(":hover");
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.board \.rows > :hover \{\s*background: transparent;\s*\}/m);
    expect(page).toContain('event.key === "f" || event.key === "F"');
    expect(page).toContain("requestFullscreen()");
    expect(page).toContain("CURSOR_HIDE_MS");
    expect(css).toMatch(/^\.board\[data-idle="true"\] \{\s*cursor: none;\s*\}/m);
  });

  it("reads the journal through the screens' own derivations and reloads on the stream", () => {
    expect(page).toContain("buildTimeline(entries)");
    expect(page).toContain("pointsFor(entries)");
    expect(page).toContain("boardUndelivered(rows)");
    expect(page).toContain("quietRadios(register, heard, {");
    expect(page).toContain("operatorOnDuty(entries, current)");
    expect(page).toContain("sync.revision();");
    // The open operation, not this browser's selection (P5-03).
    expect(page).toContain("const current = $derived(pickBoardIncident(open));");
    expect(page).toContain("const list = await listOpenOperations();");
    expect(page).not.toContain("currentIncidentId");
    expect(page).toContain("hubRadio.revision();");
    expect(page).toContain("radioChip({");
    expect(page).toContain("uplinkChipModel({");
    expect(page).toContain("<StatusColumnHead />");
    expect(page).toContain("<StatusSlots strip={view.strip} inflightText={inflight(entry.id)} />");
    expect(page).toContain("<StatusSlots counters={row.counters} />");
    // No polling: the only timers are the two ticks and the cursor (the clock's re-read went
    // with P5-01: the heartbeat brings the hub's time).
    expect(page.match(/setInterval\(/g)).toHaveLength(2);
    expect(page).not.toContain("refreshStatus");
    expect(page).not.toContain("syncNow");
  });

  it("the clock is the hub's off the stream's heartbeat, and says when it is the PC's (P5-01)", () => {
    const index = read("sync/index.ts");
    expect(index).toContain("export const hubTime = createHubTime({");
    expect(index).toContain("hubTime.heartbeat(hub.origin, at, receivedAt);");
    expect(read("sync/syncClient.svelte.ts")).toContain(
      "deps.onHeartbeat?.(hub, beat.at, heardAt);",
    );
    // The page asks for nothing: no Date-header read, no request of its own.
    expect(page).not.toContain("calibrate");
    expect(page).not.toContain("CLOCK_RECALIBRATE_MS");
    expect(page).toContain("hubTime.now(clockMs)");
    expect(page).toContain('data-board-clock-source="local"');
    // The journal's clock keeps the contract's Date header, on an instance of its own.
    expect(index).toContain("hubTime: journalHubTime,");
  });

  it("says when the stream has been silent for 30 s with the one band of the design", () => {
    expect(read("lib/board.ts")).toContain("export const BOARD_STALE_AFTER_MS = 30_000;");
    expect(page).toContain("{#if bandText() !== null}");
    expect(page).toContain('t("board.lostBand")');
    expect(page).toContain('class="board-band"');
    expect(page).toContain("data-board-band={freshness}");
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.board-band\[data-tint="warn"\] \{\s*background: var\(--warn-bg\);/m);
    expect(css).toMatch(
      /^\.board-band\[data-tint="danger"\] \{\s*background: var\(--danger-bg\);/m,
    );
    expect(read("../../docs/design.md")).toContain("P4-13");
  });

  it("is large: the root at 28 or 36 px while shown, nothing on the scale under 20 px, light", () => {
    const tokens = read("styles/tokens.css");
    expect(tokens).toMatch(/^:root\[data-board-size="l"\] \{\s*font-size: 28px;\s*\}/m);
    expect(tokens).toMatch(/^:root\[data-board-size="xl"\] \{\s*font-size: 36px;\s*\}/m);
    // The board's sizes come after the text-size roots, so they win over the setting.
    expect(tokens.indexOf('data-board-size="l"')).toBeGreaterThan(
      tokens.indexOf('data-font-size="largest"'),
    );
    // The smallest type token × the smaller root is above the floor.
    const sizes = [...tokens.matchAll(/--fs-\d+: ([\d.]+)rem;/g)].map((match) => Number(match[1]));
    expect(sizes.length).toBeGreaterThan(0);
    expect(Math.min(...sizes) * 28).toBeGreaterThanOrEqual(20);
    expect(tokens).toContain("--fs-40: 2.5rem;");
    expect(page).toContain('document.documentElement.setAttribute("data-board-size", size)');
    expect(page).toContain("boardSizeFrom(location.hash, location.search)");
    // High contrast is the root's attribute (lib/appearance.ts) and the board inherits it; the
    // page sets no colour of its own and the band keeps an edge in high contrast.
    expect(read("styles/components.css")).toContain(':root[data-contrast="high"] .board-band');
    expect(read("styles/components.css")).toMatch(/^\.board \{[^}]*background: var\(--bg\);/m);
  });

  it("is linked from Settings and in both catalogs", () => {
    const settings = read("pages/SettingsPage.svelte");
    expect(settings).toContain("data-settings-board");
    expect(settings).toContain('<a class="btn" href={hashFor("board")}>{t("board.open")}</a>');
    expect(settings).toContain("?size=xl");
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    for (const key of [
      "board.title",
      "board.open",
      "board.openXl",
      "board.fullscreen",
      "board.noIncident",
      "board.operator",
      "board.live",
      "board.silentBand",
      "board.lost",
      "board.lostBand",
      "board.offlineBand",
      "board.clockLocal",
      "board.undelivered.progress",
      "board.latest.title",
    ]) {
      expect(en[key], key).toBeDefined();
      expect(da[key], key).toBeDefined();
    }
    // The task's Danish titles are the handover's, reused.
    expect(da["handover.points.title"]).toBe("Åbne punkter");
    expect(da["handover.undelivered.title"]).toBe("Ikke leverede beskeder");
    expect(da["handover.quiet.title"]).toBe("Stille radioer");
    expect(da["board.latest.title"]).toBe("Seneste");
    expect(en["board.undelivered.progress"]).toBe("{delivered}/{total} delivered");
  });

  it("shows who is on each open point as chips, the quiet ones marked, and keeps the latest column unfiltered (P4-14)", () => {
    expect(page).toContain("assignmentsByPoint(entries)");
    expect(page).toContain("data-board-assigned={row.view.point.id}");
    expect(page).toContain("data-assigned={entry.id}");
    expect(page).toContain('data-quiet={quietIds.has(entry.id) ? "true" : undefined}');
    expect(page).toContain(
      'return never === undefined ? "" : never ? "chip-danger" : "chip-warn";',
    );
    // The board reads nothing of the journal's point filter: the wall shows the operation.
    expect(page).not.toContain("pointFilter");
    expect(page).not.toContain("entriesForPoint");
    expect(page).toContain("const rows = $derived(buildTimeline(entries));");
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.board-assigned \{\s*grid-column: 1 \/ -1;/m);
    const script = readFileSync(join(appDir, "scripts", "screenshots.mjs"), "utf8");
    expect(script).toContain('"[data-board-assigned]"');
  });

  it("is in the screenshot set at 1920 × 1080, at both sizes", () => {
    const script = readFileSync(join(appDir, "scripts", "screenshots.mjs"), "utf8");
    expect(script).toContain("[1920, 1080]");
    expect(script).toContain('"#/board"');
    expect(script).toContain('"#/board?size=xl"');
    expect(script).toContain('shot("board")');
    expect(script).toContain('shot("board-xl")');
    expect(script).toContain('"[data-board]"');
  });
});
