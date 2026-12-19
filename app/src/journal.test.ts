// The journal screen on the design language (P2-03, docs/design.md §Screens → Journal).
// Checked on the sources, since there is no component test harness: the six files of the
// screen lay out and nothing else (no colour, no size, no transition alias in their style
// blocks), the timeline is a row list with quiet row actions and chip counters on the batch
// row, the compose card's tabs key on aria-selected — New record first and on load,
// MeshCore second, one job each (P3-01) — the setup card is shown while no operator name
// is set and the gate sends every route there.

import { existsSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

const srcDir = fileURLToPath(new URL(".", import.meta.url));

// Every source file under src/: .ts, .svelte, .json (the catalogs), .css.
function sourceFiles(dir: string): string[] {
  const files: string[] = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      files.push(...sourceFiles(path));
    } else if (/\.(ts|svelte|json|css)$/.test(entry.name)) {
      files.push(path);
    }
  }
  return files;
}

const JOURNAL_FILES = [
  "pages/JournalPage.svelte",
  "components/Timeline.svelte",
  "components/ComposeForm.svelte",
  "components/ManualEntryForm.svelte",
  "components/UndeliveredPanel.svelte",
  "components/PointsPanel.svelte",
  "components/PointAssignments.svelte",
  "components/LastHeardPanel.svelte",
  "components/SetupCard.svelte",
];

function read(file: string): string {
  return readFileSync(join(srcDir, file), "utf8");
}

function styleBlock(text: string): string {
  const match = /<style[^>]*>([\s\S]*?)<\/style>/.exec(text);
  return match?.[1] ?? "";
}

// What a component's <style> may not say (docs/design.md §Components: "a component <style>
// block may only lay out"). Padding, gaps and widths in tokens are layout.
const NOT_LAYOUT =
  /^\s*(color|background[\w-]*|border(-[\w-]+)?-color|border|box-shadow|outline|font-size|font-weight|opacity)\s*:/m;

describe("the journal screen", () => {
  it("its components carry no colour or size of their own", () => {
    for (const file of JOURNAL_FILES) {
      const style = styleBlock(read(file));
      expect(style, file).not.toMatch(NOT_LAYOUT);
      expect(style, file).not.toMatch(/#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(/i);
    }
  });

  it("uses none of the P1-09 transition aliases", () => {
    for (const file of JOURNAL_FILES) {
      expect(read(file), file).not.toMatch(
        /--navy|--light\b|--muted|--line\b|--error\b|--surface-in|--surface-given-up|--dot-/,
      );
    }
  });

  it("the timeline is a row list with quiet row actions and the status column", () => {
    const timeline = read("components/Timeline.svelte");
    expect(timeline).toContain('<ol class="rows">');
    expect(timeline).not.toContain("<table");
    expect(timeline).toContain('class="row-actions"');
    expect(timeline).toContain('class="btn btn-quiet"');
    expect(timeline).not.toMatch(/class="(secondary|small|link|pill)"/);
    expect(timeline).toContain("<StatusColumnHead>");
    expect(read("components/RowHistory.svelte")).toContain('class="row-detail"');
    expect(timeline).toContain("DIRECTION_GLYPH[direction]");
    expect(read("components/StatusColumnHead.svelte")).toContain('class="rows-top"');
  });

  // The words text protocol v1 left behind: none in any source under src/ but the one archived
  // comment in store/types.ts that says they were removed (the task's grep).
  it("roger, the numbering, the unconfirmed list, the message close and the journal folder are gone from the sources (P4-00)", () => {
    const gone =
      /roger|seqNo|#n |unconfirmed|mirror|journal folder|closeByHand|isClosable|lateRoger|closeMessage|journalFolder|showDirectoryPicker|FileSystemDirectoryHandle|applyIncoming|parseRoger|chooseFolder/i;
    for (const file of sourceFiles(srcDir)) {
      // This test carries the words; statusChips.test.ts names the clock chip's "unconfirmed"
      // case (the operator's clock, not a message's roger); db.test.ts tests the migration that
      // deletes the old keys, which names them (P5-03).
      if (/[\\/](journal|statusChips|db)\.test\.ts$/.test(file)) {
        continue;
      }
      const lines = readFileSync(file, "utf8").split("\n");
      for (const [index, line] of lines.entries()) {
        if (file.endsWith("types.ts") && index < 40 && line.startsWith("//")) {
          continue;
        }
        // The two keys the version 3 migration deletes (P5-03).
        if (file.endsWith("db.ts") && line.startsWith("const DROPPED_")) {
          continue;
        }
        if (file.endsWith("db.ts") && line.includes("key === DROPPED_")) {
          continue;
        }
        expect(line, `${file}:${index + 1}`).not.toMatch(gone);
      }
    }
    for (const missing of [
      "store/incoming.ts",
      "store/incoming.test.ts",
      "store/mirror.svelte.ts",
      "store/mirrorFile.ts",
      "lib/file-system-access.d.ts",
      "test-support/fakeDirectory.ts",
    ]) {
      expect(existsSync(join(srcDir, missing)), missing).toBe(false);
    }
    // The archived comment is there, once.
    const types = read("store/types.ts");
    expect(types).toMatch(/Text protocol v1's roger/);
    expect(types.match(/roger/g)).toHaveLength(1);
    // The status type is the chain and the incident's and the points' two states.
    expect(types).toContain(
      'export type Status = "pending" | "sent" | "delivered" | "given_up" | "closed" | "reopened";',
    );
  });

  // Every rule of components.css as [selector, declarations]; the rules inside a @media
  // block come out on their own, the block's own line is skipped.
  function cssRules(css: string): [string, string][] {
    return [...css.replace(/\/\*[\s\S]*?\*\//g, "").matchAll(/([^{}]+)\{([^{}]*)\}/g)].map(
      (match) => [(match[1] ?? "").trim(), match[2] ?? ""],
    );
  }

  // What a hover rule may change: the colours and the pointer, never a box property.
  const HOVER_MAY_CHANGE = new Set([
    "background",
    "background-color",
    "color",
    "border-color",
    "box-shadow",
    "cursor",
    "text-decoration",
  ]);

  it("a row is one line at rest and nothing appears or grows on hover (P3-04)", () => {
    const css = read("styles/components.css");
    const hoverRules = cssRules(css).filter(([selector]) => selector.includes(":hover"));
    expect(hoverRules.length).toBeGreaterThan(0);
    for (const [selector, declarations] of hoverRules) {
      for (const declaration of declarations.split(";")) {
        const property = declaration.split(":")[0]?.trim() ?? "";
        if (property !== "") {
          expect(HOVER_MAY_CHANGE.has(property), `${selector} { ${property} }`).toBe(true);
        }
      }
    }
    // The hover reveal of P2-03 is gone: the action row is never hidden, nothing keys on
    // focus-within or on "always", and the row's hover rule tints only.
    expect(css).not.toMatch(/\.row-actions \{[^}]*display: none/);
    expect(css).not.toContain(":focus-within");
    expect(css).not.toContain("rows-actions-always");
    expect(css).not.toContain("data-expanded");
    expect(css).toMatch(
      /^\.rows > :hover,\s*\.rows > \[data-open="true"\],\s*\.rows > \[data-nested="true"\] \{\s*background: var\(--surface-2\);\s*\}/m,
    );
    // The line is a subgrid of the row with no padding of its own; the area spans the
    // columns under it.
    expect(css).toMatch(/^\.row-line \{\s*display: grid;\s*grid-template-columns: subgrid;/m);
    expect(css).toMatch(/^\.row-area \{\s*grid-column: 1 \/ -1;/m);
    expect(css).not.toMatch(/^\.row-line \{[^}]*padding/m);
    // No "History" / "Hide history" / "Recipients" toggle anywhere, nor its keys.
    for (const file of [
      "components/Timeline.svelte",
      "components/Row.svelte",
      "components/RowHistory.svelte",
      "pages/HandoverPage.svelte",
    ]) {
      expect(read(file), file).not.toMatch(/action\.history|hideHistory|batch\.(expand|collapse)/);
      expect(read(file), file).not.toContain("rows-actions-always");
      expect(read(file), file).not.toContain("data-expanded");
    }
    for (const catalog of ["i18n/en.json", "i18n/da.json"]) {
      expect(read(catalog), catalog).not.toMatch(
        /journal\.action\.history|journal\.action\.hideHistory|journal\.batch\.expand|journal\.batch\.collapse/,
      );
    }
  });

  it("the row is one button: click, Enter or Space toggles it, a link or a selection does not (P3-04)", () => {
    const row = read("components/Row.svelte");
    expect(row).toContain('<div\n    class="row-line"\n    role="button"');
    expect(row).toContain("aria-expanded={openable ? open : undefined}");
    expect(row).toContain("aria-controls={showArea ? areaId : undefined}");
    expect(row).toContain('<div class="row-area" id={areaId}>');
    expect(row).toContain("clickToggles(target, window.getSelection(), lineElement)");
    expect(row).toContain('event.key === "Enter" || event.key === " "');
    expect(row).toContain("event.preventDefault();");
    expect(row).not.toContain("onmouseenter");
    expect(row).not.toContain("onmouseover");
    // The timeline keeps one row open through the pure rule; Esc closes a form, then the
    // open row; J / K walk the lines.
    const timeline = read("components/Timeline.svelte");
    expect(timeline).toContain("opened = toggleRow(opened, id, place)");
    expect(timeline).toContain("opened = closeOne(opened)");
    expect(timeline).toContain("opened = revealRow(row, id)");
    expect(timeline).toContain('onShortcut("cancel", closeCurrent)');
    expect(timeline).not.toContain('onShortcut("expandRow"');
    expect(timeline).toContain('querySelectorAll<HTMLElement>(".row-line[data-row]")');
    expect(timeline.match(/<Row\n/g)).toHaveLength(3);
    // The overlay says Enter or Space.
    expect(read("lib/shortcuts.ts")).toContain(
      '{ action: "expandRow", keys: ["Enter", "Space"], inTextField: false }',
    );
    expect(read("components/ShortcutHelp.svelte")).toContain('t("shortcuts.or")');
  });

  it("the open row lists its history with times and exactly the actions of its kind (P3-04)", () => {
    const timeline = read("components/Timeline.svelte");
    // Three areas: a message (history, the answered message, the form or the actions), a
    // batch (Retry all given up), an entry (the versions, the answers, Reply / Correct).
    expect(timeline.match(/\{#snippet area\(\)\}/g)).toHaveLength(3);
    expect(timeline.match(/<RowHistory /g)).toHaveLength(2);
    expect(timeline).toContain(
      "<RowHistory {entry} history={view.history} corrections={view.corrections} />",
    );
    expect(timeline).toContain("<RowHistory {entry} corrections={row.corrections} />");
    expect(timeline).toContain("messageActions({");
    expect(timeline).toContain("entryActions(entry.type)");
    expect(timeline).toContain("batchActions(canRetryAll.length)");
    expect(timeline).toContain('actions.includes("retry") || actions.includes("send")');
    expect(timeline).toContain('{#if actions.includes("mark")}');
    expect(timeline).toContain('{#if actions.includes("reply")}');
    expect(timeline).toContain('{#if actions.includes("correct")}');
    expect(timeline).toContain('t("queue.retryAll", { n: canRetryAll.length })');
    // The forms replace the action row while they are open (the two point forms of P3-05
    // after the Give up and Correct forms).
    expect(timeline).toMatch(
      /\{#if changingStatus === entry\.id\}\s*\{@render statusForm\(entry\)\}\s*\{:else if correcting === entry\.id\}\s*\{@render correctionForm\(\)\}\s*\{:else if pointing === entry\.id\}\s*\{@render pointForm\(entry\)\}\s*\{:else if closingPoint === entry\.id && point !== undefined\}\s*\{@render closePointForm\(point\)\}\s*\{:else\}\s*<div class="row-actions">/,
    );
    // The reply links sit in the area, not on the line.
    expect(timeline.match(/<p class="row-links">/g)).toHaveLength(2);
    expect(timeline).not.toMatch(/<div class="row-body">[^]*?btn-link[^]*?<\/div>\s*<StatusSlots/);
    // The history with times and operators; nothing in it is a jump (P4-00: no incoming
    // message is tied to a status).
    const history = read("components/RowHistory.svelte");
    expect(history).toContain("{formatTime(item.entry.timestamp)}");
    expect(history).toContain("{historyDetail(item.entry)}");
    expect(history).toContain('<span class="row-meta">{item.entry.operator}</span>');
    expect(history).toContain("{#each versions as version, index (version.id)}");
    expect(history).not.toContain("onjump");
    expect(history).not.toContain("byId");
    // The handover's three entry lists and the undelivered card share the behaviour: the
    // same Row with its history, one row open at a time on the page; an undelivered item
    // jumps to its row, which opens.
    const handover = read("pages/HandoverPage.svelte");
    // The three entry lists and the points list (P3-05); a point has no history.
    expect(handover.match(/<Row\n/g)).toHaveLength(4);
    expect(handover.match(/<RowHistory/g)).toHaveLength(3);
    expect(handover).toContain("openRow = openRow === id ? null : id");
    expect(handover).toContain('onShortcut("cancel"');
    expect(read("components/UndeliveredPanel.svelte")).toContain("onselect(item.message.id)");
    expect(read("pages/JournalPage.svelte")).toContain("timeline?.scrollToEntry(id)");
  });

  it("a point can be opened from any line, closed with a reason and reopened; the line shows a glyph (P3-05)", () => {
    const timeline = read("components/Timeline.svelte");
    // The glyph after the time, with the title as its tooltip; two shapes by state.
    expect(timeline).toContain('class="row-point"');
    expect(timeline).toContain("{POINT_GLYPH[point.state]}");
    expect(timeline).toContain("title={glyphText(point)}");
    expect(read("lib/journalRows.ts")).toContain('{ open: "◆", closed: "◇" }');
    // The point action first on the action line, from the pure rule; the form for opening
    // (prefilled off the text, lib/pointTitle.ts) and for closing (a reason) in place of the
    // action row; reopening writes at once.
    expect(timeline).toContain("pointAction(points.get(origin.id)?.state)");
    expect(timeline.match(/\{@render pointButton\(/g)).toHaveLength(3);
    expect(timeline).toMatch(
      /<div class="row-actions">\s*\{#if !nested\}\s*\{@render pointButton\(entry\)\}/,
    );
    expect(timeline).toMatch(/<div class="row-actions">\s*\{@render pointButton\(row\.entry\)\}/);
    expect(timeline).toMatch(
      /<div class="row-actions">\s*\{#if pointable\}\s*\{@render pointButton\(entry\)\}/,
    );
    expect(timeline).toContain("suggestedTitle(");
    expect(timeline).toContain('data-point-form="open"');
    expect(timeline).toContain('data-point-form="close"');
    expect(timeline).toContain("onreopenpoint(point.point)");
    expect(timeline.match(/\{@render pointLine\(point\)\}/g)).toHaveLength(3);
    // P on the current row runs the same action, opening the row first.
    expect(timeline).toContain('onShortcut("point", pointCurrent)');
    expect(read("lib/shortcuts.ts")).toContain(
      '{ action: "point", keys: ["P"], inTextField: false }',
    );
    // The incident's own status rows and an orphan correction carry no point.
    expect(timeline).toContain(
      'entry.type === "note" || entry.type === "message_in" || entry.type === "message_out"',
    );
    // The journal page derives the points once and hands them to the row list and the card.
    const page = read("pages/JournalPage.svelte");
    expect(page).toContain("pointsFor(entries)");
    expect(page).toContain("points={pointsByOrigin}");
    expect(page).toMatch(
      /<PointsPanel\s+\{points\}\s+\{labels\}\s+register=\{sortedRegister\}\s+\{assignments\}\s+filter=\{filter\?\.id \?\? null\}\s+onfilter=\{filterTo\}\s+onselect=\{showEntry\}\s+onclose=\{closePointWith\}/,
    );
    expect(page.indexOf("<PointsPanel")).toBeLessThan(page.indexOf("<UndeliveredPanel"));
    // The Points card: a jump button per open point with the age and the origin, Close with
    // the reason in place, the closed ones behind a toggle.
    const panel = read("components/PointsPanel.svelte");
    expect(panel).toContain('{t("journal.points.openCount", { n: open.length })}');
    expect(panel).toContain("openPoints(points)");
    expect(panel).toContain("closedPoints(points)");
    expect(panel).toContain('class="row-button"');
    expect(panel).toContain("onselect(view.point.refersTo)");
    expect(panel).toContain("{age(view.openedAt)}");
    expect(panel).toContain("{originText(view)}");
    expect(panel).toContain('class="row-form no-print"');
    expect(panel).toContain("aria-pressed={showClosed}");
    expect(panel).toContain("data-closed-points");
    expect(panel).toContain('t("journal.points.closedAt"');
    // The handover's first list is the open points with Close; the print page ends with the
    // points block.
    const handover = read("pages/HandoverPage.svelte");
    expect(handover.indexOf('data-list="points"')).toBeLessThan(
      handover.indexOf('data-list="undelivered"'),
    );
    expect(handover).toContain("lists.points");
    expect(handover).toContain("closePointRow(view, event)");
    expect(handover).toContain("grid-column: 1 / -1;");
    const print = read("pages/PrintPage.svelte");
    expect(print).toContain("printPoints(entries, since)");
    expect(print).toContain('data-point-state="open"');
    expect(print).toContain('data-point-state="closed"');
    expect(print.indexOf("data-points")).toBeGreaterThan(print.indexOf("</table>"));
    // The sheet: the glyph's two tints, ink in high contrast and on paper; no hover rule.
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.row-point \{[^}]*color: var\(--ink-2\);/m);
    expect(css).toMatch(/^\.row-point\[data-state="open"\] \{\s*color: var\(--accent\);/m);
    expect(css).toMatch(/^:root\[data-contrast="high"\] \.row-point \{\s*color: var\(--ink\);/m);
    expect(css.slice(css.lastIndexOf("@media print"))).toMatch(
      /\.row-point \{\s*color: var\(--ink\);/,
    );
    // Every string in both catalogs, the Danish words of the task.
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    expect(da["journal.point.open"]).toBe("Åbn punkt");
    expect(da["journal.point.reopen"]).toBe("Genåbn punkt");
    expect(da["journal.point.close"]).toBe("Luk punkt");
    expect(da["journal.points.title"]).toBe("Punkter");
    expect(da["journal.points.openCount.other"]).toBe("{n} åbne");
  });

  // P4-14: one operation open at a time, radios assigned to points, every message tagged by
  // rule, the point view as a filter — on the sources.
  it("one operation is open at a time; points carry assignments; messages are tagged by rule; a point is a filter (P4-14)", () => {
    // The store: the rule and the refusal, in one place; the tagging rule shared with the hub.
    const incidents = read("store/incidents.ts");
    expect(incidents).toContain("export class OneOpenOperationError extends IncidentStateError");
    expect(incidents).toContain("close the current operation first");
    expect(incidents).toMatch(
      /export async function createIncident\([\s\S]*?OneOpenOperationError/,
    );
    expect(incidents).toMatch(
      /export async function reopenIncident\([\s\S]*?OneOpenOperationError/,
    );
    expect(read("store/index.ts")).toContain("createWithStore(store, {");
    const assignments = read("store/assignments.ts");
    expect(assignments).toContain("export function currentAssignments(");
    expect(assignments).toContain("export function incomingTags(");
    expect(assignments).toContain("export function chosenTags(");
    expect(assignments).toContain("export async function assignContact(");
    expect(assignments).toContain("export async function releaseContact(");
    expect(assignments).toContain('type: "assignment"');
    expect(read("store/manual.ts")).toContain(
      "pointIds: incomingTags(assignments, input.counterpartyId)",
    );
    expect(read("store/manual.ts")).toContain("pointIds: chosenTags(input.pointId)");
    expect(read("store/outgoing.ts")).toContain("pointIds: chosenTags(input.pointId)");
    expect(read("store/types.ts")).toContain('| "assignment";');
    expect(read("store/types.ts")).toContain("pointIds?: string[];");
    // Nothing moves a tag afterwards: no write path takes pointIds on a stored entry.
    for (const file of ["store/journalStore.ts", "store/manual.ts", "store/points.ts"]) {
      expect(read(file), file).not.toMatch(/pointIds\s*=|\.pointIds\.push|pointIds:\s*\[\.\.\./);
    }
    // The filter: a pure function, the page's rows and undelivered card read it, the top bar
    // shows the chip with ✕, Esc clears it last of all.
    const view = read("store/journalView.ts");
    expect(view).toContain("export function entriesForPoint(");
    expect(view).toMatch(
      /const FOLLOWS_TARGET: readonly JournalEntry\["type"\]\[\] = \[\s*"status_change",\s*"correction",\s*"assignment",?\s*\];/,
    );
    const page = read("pages/JournalPage.svelte");
    expect(page).toContain("entriesForPoint(entries, filter.id)");
    expect(page).toContain("const rows = $derived(buildTimeline(shown));");
    expect(page).toContain("const undelivered = $derived(undeliveredItems(shown));");
    expect(page).toContain("const points = $derived(pointsFor(entries));");
    expect(page).toContain(
      "setPointFilter(view === null ? null : { id: view.point.id, title: view.title })",
    );
    expect(page).toContain('onShortcut(\n      "cancel"');
    expect(page).toContain("{ fallback: true }");
    expect(page).toContain("readOnly={readOnly || !incidentOpen}");
    expect(page).toContain("data-incident-closed");
    const bar = read("components/TopBar.svelte");
    expect(bar).toContain("data-point-filter={filter.id}");
    expect(bar).toContain("onclick={clearPointFilter}");
    expect(bar).toContain('class="chip-remove"');
    const lib = read("lib/pointFilter.svelte.ts");
    expect(lib).toContain("export function setPointFilter(");
    expect(lib).toContain("export function lastUsedPointId(");
    expect(lib).toContain("onCurrentIncidentChange(() => {");
    // The Points card: Show only / All per row, All in the title while filtered, the
    // assignments under each row.
    const panel = read("components/PointsPanel.svelte");
    expect(panel).toContain("data-point-filter={view.point.id}");
    expect(panel).toContain("aria-pressed={filter === view.point.id}");
    expect(panel).toContain("data-points-all");
    expect(panel.match(/<PointAssignments/g)).toHaveLength(2);
    // The assignments component: chips with ✕, Assign with the register select, both writes.
    const assign = read("components/PointAssignments.svelte");
    expect(assign).toContain('class="row-chips" data-assignments={point.point.id}');
    expect(assign).toContain("data-assigned={entry.id}");
    expect(assign).toContain('class="chip-remove"');
    expect(assign).toContain("onrelease(point.point, entry.id)");
    expect(assign).toContain("onassign(point.point, registerEntryId)");
    expect(assign).toContain("data-assign-form onsubmit={assign}");
    expect(assign).toContain('const canAssign = $derived(!readOnly && point.state === "open");');
    expect(assign).not.toContain("<fieldset");
    // The origin row's open area and the handover's points list carry it too; the board shows
    // the chips alone, the quiet ones marked.
    expect(read("components/Timeline.svelte").match(/<PointAssignments/g)).toHaveLength(1);
    const handover = read("pages/HandoverPage.svelte");
    expect(handover.match(/<PointAssignments/g)).toHaveLength(1);
    expect(handover).toContain("data-point-status-request={view.point.id}");
    expect(handover).toContain("pointIds: [view.point.id],");
    expect(handover).toContain("hubRadio.sendAll({");
    expect(handover).toContain("return { ...filtered, points: everything.points };");
    const board = read("pages/BoardPage.svelte");
    expect(board).toContain("data-board-assigned={row.view.point.id}");
    expect(board).toContain("assignedTint(entry)");
    expect(board).toContain("const rows = $derived(buildTimeline(entries));");
    expect(board).not.toContain("PointAssignments");
    // The compose forms: the Point select, the tag on the send and the record, the reply's
    // default; an incoming record is tagged by the rule, not by the form.
    const compose = read("components/ComposeForm.svelte");
    expect(compose).toContain('id="send-point"');
    expect(compose).toContain("data-point-select");
    expect(compose).toContain("...(tags === undefined ? {} : { pointIds: tags })");
    expect(compose).toContain("noteUsedPoint(pointId);");
    expect(compose).toContain("intent.pointId !== null && openIds.has(intent.pointId)");
    const record = read("components/ManualEntryForm.svelte");
    expect(record).toContain('id="manual-point"');
    expect(record).toContain('{#if kind !== "message_in"}');
    expect(record).toContain("data-incoming-tagged");
    expect(record).toContain("pointId: chosenPoint,");
    expect(read("lib/composePrefill.ts")).toContain("pointId: firstPoint(entry),");
    // The register: the Assigned to column and the edit view's list.
    const register = read("pages/RegisterPage.svelte");
    expect(register).toContain('t("register.field.assignedTo")');
    expect(register).toContain("assignmentsByContact(incidentEntries)");
    expect(register).toContain(
      "assignedPoints={editing === undefined ? [] : (assignedTo.get(editing.id) ?? [])}",
    );
    expect(read("components/RegisterForm.svelte")).toContain("data-register-assigned");
    // The switcher: the open one, the closed ones for reading, the sentence instead of a form.
    const switcher = read("components/IncidentSwitcher.svelte");
    expect(switcher).toContain('t("journal.incident.group.open")');
    expect(switcher).toContain('t("journal.incident.group.closed")');
    expect(switcher).toContain("data-one-open={openOne.id}");
    expect(switcher).toContain("data-one-open={blockedBy.id}");
    expect(switcher).toContain("listOpenOperations()");
    // The chips' ✕ and the chip line in the sheet; the hover rule changes colour only.
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.row-chips \{[\s\S]*?grid-column: 1 \/ -1;/m);
    expect(css).toMatch(/^\.chip-remove \{[\s\S]*?border-radius: 50%;/m);
    expect(css).toMatch(/^\.board-assigned \{[\s\S]*?overflow: hidden;/m);
    // The words, in both catalogs: the operation, the point select, the assignment words of the
    // task (Indsats, Tilknyt, Løsn, Tilknyttet, Punkt), the filter.
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    expect(da["journal.incident.label"]).toBe("Indsats");
    expect(en["journal.incident.label"]).toBe("Operation");
    expect(da["switcher.current"]).toBe("Aktuel indsats");
    expect(da["journal.assign.action"]).toBe("Tilknyt");
    expect(da["journal.assign.release"]).toBe("Løsn {label}");
    expect(da["register.field.assignedTo"]).toBe("Tilknyttet");
    expect(da["journal.point.select"]).toBe("Punkt");
    expect(da["journal.points.filter"]).toBe("Vis kun");
    expect(da["journal.points.all"]).toBe("Alle");
    expect(en["journal.incident.oneOpen"]).toBe(
      "One operation is open at a time: close “{name}” first.",
    );
    expect(en["shortcuts.cancel"]).toContain("point filter");
    for (const key of [
      "journal.incident.group.open",
      "journal.incident.group.closed",
      "journal.incident.oneOpen",
      "journal.point.none",
      "journal.point.incomingTagged",
      "journal.points.filterHelp",
      "journal.filter.chip",
      "journal.filter.clear",
      "journal.filter.empty",
      "journal.assign.title",
      "journal.assign.none",
      "journal.assign.pick",
      "journal.assign.help",
      "journal.assign.failed",
      "register.assignedTo.empty",
      "register.assignedTo.help",
      "handover.points.statusRequestHelp",
      "handover.points.noRadios",
      "handover.points.statusRequested.other",
    ]) {
      expect(en[key], key).toBeDefined();
      expect(da[key], key).toBeDefined();
    }
    // The word in the UI is operation / indsats; incident stays in code and contract (the keys).
    for (const [key, value] of Object.entries(en)) {
      if (key.startsWith("box.") || key.startsWith("enrol.") || key === "settings.deviceIdHelp") {
        continue;
      }
      // The `{incident}` placeholder of the print titles is a key's name, not a word shown.
      expect(value.replace(/\{incident\}/g, ""), key).not.toMatch(/\bincidents?\b/i);
      expect(da[key], key).not.toMatch(/hændelse/i);
    }
    expect(en["journal.incident.group.real"]).toBeUndefined();
    expect(en["journal.incident.group.drill"]).toBeUndefined();
    // The contract's example carries the assignment and the tagged message.
    const walkthrough = JSON.parse(
      readFileSync(join(srcDir, "..", "..", "contract", "examples", "walkthrough.json"), "utf8"),
    ) as { entries: { type: string; pointIds?: string[] }[] };
    expect(walkthrough.entries.filter((entry) => entry.type === "assignment")).toHaveLength(1);
    expect(walkthrough.entries.filter((entry) => entry.pointIds !== undefined)).toHaveLength(1);
  });

  it("the status is a fixed column of two symbol slots, no time in the list (P3-03; two since P4-00)", () => {
    const timeline = read("components/Timeline.svelte");
    // A radio message row and a batch row carry the column; the strip of chips is gone. A
    // message by phone, courier or verbal has no status and leaves the column empty (P3-07).
    expect(timeline).toMatch(
      /\{#if view\.status !== null\}\s*<StatusSlots strip=\{view\.strip\} \{inflightText\} \/>\s*\{\/if\}/,
    );
    expect(timeline).toContain("<StatusSlots counters={row.counters} />");
    expect(timeline).not.toContain("stripChip");
    expect(timeline).not.toContain("stripText");
    expect(timeline).not.toContain("counterChips");
    expect(timeline).not.toContain('class="row-strip strip"');
    // An incoming row, a note and a correction render nothing in the column; the "answered"
    // marks sit in the open row's area (P3-04), never in the column.
    expect(timeline.match(/<StatusSlots /g)).toHaveLength(2);
    expect(timeline).toMatch(
      /<p class="row-links">\s*\{#each row\.answeredBy as reply \(reply\.id\)\}[\s\S]*?<\/p>/,
    );
    // The header's labels are stuck to the top of the box, the "N new" chip at their left.
    expect(timeline).toMatch(
      /<StatusColumnHead>\s*\{#if newCount > 0\}\s*<button type="button" class="chip chip-accent"/,
    );
    const head = read("components/StatusColumnHead.svelte");
    expect(head).toContain('<div class="rows-head">');
    expect(head).toContain("{#each SLOT_NAMES as name (name)}");
    expect(head).toContain("{t(`journal.slot.${name}`)}");
    const css = read("styles/components.css");
    expect(css).toMatch(/^\.rows-head \{\s*position: sticky;\s*top: 0;/m);
    expect(css).toMatch(
      /grid-template-columns: max-content max-content minmax\(0, 1fr\) calc\(2 \* var\(--slot-w\)\);/,
    );
    expect(css).toMatch(/grid-template-columns: repeat\(2, var\(--slot-w, 4rem\)\);/);
    expect(css).toMatch(/^\.rows \{\s*--slot-w: 4rem;/m);
    expect(css).toMatch(/^\.rows-3 \{\s*--slot-w: 1\.5rem;/m);
    expect(css).not.toContain(".strip {");
    // The slots: the rule, the symbol per slot, the words in title and aria-label only.
    const slots = read("components/StatusSlots.svelte");
    expect(slots).toContain("statusSlots(strip)");
    expect(slots).toContain("countSlots(counters)");
    expect(slots).toContain('<span class="row-strip slots" data-slots="message">');
    expect(slots).toContain('<span class="row-strip slots slots-counts" data-slots="counts">');
    expect(slots).toContain("<SlotSymbol shape={slot.shape} />");
    expect(slots).toContain("{#if counters.givenUp > 0}");
    expect(slots).toContain('<SlotSymbol shape="cross" />{counters.givenUp}');
    expect(slots).not.toMatch(/formatTime|formatShortTime|formatDateTime/);
    for (const use of slots.matchAll(/\b(slotText|countSlotText)\(/g)) {
      expect(slots.slice(Math.max(0, use.index - 24), use.index)).toMatch(/\{@const text = $/);
    }
    expect(slots.match(/title=\{text\}\s*aria-label=\{text\}/g)).toHaveLength(3);
    expect(slots).not.toContain("tabindex");
    // Four shapes, drawn, not tinted apart: a hollow and a filled circle, the clock, the
    // cross (P4-00: no check and no dash, nothing is confirmed or closed).
    const symbol = read("components/SlotSymbol.svelte");
    for (const shape of ["hollow", "filled", "clock", "cross"]) {
      expect(symbol).toContain(`"${shape}"`);
    }
    expect(symbol).not.toMatch(/"check"|"dash"|slot-cutout/);
    expect(read("lib/statusSlots.ts")).toContain(
      'export const SLOT_NAMES = ["sent", "delivered"] as const;',
    );
    expect(read("lib/statusSlots.ts")).toContain(
      'export type SlotShape = "hollow" | "filled" | "clock" | "cross";',
    );
    expect(css).not.toMatch(/data-tint="muted"|slot-cutout|slot-closed/);
    expect(symbol).toContain('aria-hidden="true"');
    expect(css).toMatch(/^:root\[data-contrast="high"\] \.slot,[\s\S]*?color: var\(--ink\);/m);
    // High contrast keeps the shapes and drops the tints; the print block does the same.
    expect(css.slice(css.lastIndexOf("@media print"))).toMatch(
      /\.slot,[\s\S]*?color: var\(--ink\);/,
    );
  });

  it("Correct is one box with the current text under the row, its text hidden; the row reads the corrected text with a chip (P3-02)", () => {
    const timeline = read("components/Timeline.svelte");
    // The form: prefilled off the row's corrections, the target the row's own entry, Save on
    // the pure rule, the stored text with the fixed prefix put back.
    expect(timeline).toContain("buildCorrectionForm(entry, corrections)");
    expect(timeline).toContain("canSaveCorrection(correction, correctionBody)");
    expect(timeline).toContain("oncorrect(form.target, correctedText(form, correctionBody))");
    expect(timeline).toContain("field.setSelectionRange(field.value.length, field.value.length)");
    expect(timeline).toContain('<textarea\n          id="correction-text"');
    expect(timeline).toContain(
      '<label class="row-meta" for="correction-text">{t("journal.correction.text")}</label>',
    );
    expect(timeline).toContain("<span data-prefix>{correction.prefix.trimEnd()}</span>");
    expect(timeline).not.toContain('placeholder={t("journal.correction.text")}');
    // The row's own text is hidden while the form is open in the row's area (P3-04): one
    // copy on screen.
    expect(
      timeline.match(/<div class="row-body">\s*\{#if correcting !== entry\.id\}/g),
    ).toHaveLength(2);
    expect(
      timeline.match(/if correcting === entry\.id\}\s*\{@render correctionForm\(\)\}/g),
    ).toHaveLength(2);
    expect(timeline).toContain("{currentText(entry, view.corrections)}");
    expect(timeline).toContain("{currentText(entry, row.corrections)}");
    expect(timeline).not.toContain('{entry.text ?? ""}');
    // The chip after the time, the versions in the history, the 14 px line gone.
    expect(timeline).toContain("data-corrected={latest.id}");
    expect(timeline).toContain('<Icon name="edit" />{t("journal.correction.corrected")}');
    const history = read("components/RowHistory.svelte");
    expect(history).toContain("textVersions(entry, corrections)");
    expect(history).toContain('data-version={index === 0 ? "original" : "correction"}');
    expect(timeline).not.toContain("row-note");
    expect(read("styles/components.css")).not.toContain(".row-note");
    // Esc cancels through the shortcut dispatcher, like every row form.
    expect(timeline).toContain('onShortcut("cancel"');
    // Only a note, an incoming and an outgoing message are correctable (lib/rowActions.ts).
    const actions = read("lib/rowActions.ts");
    expect(actions).toContain('case "message_in":\n      return ["reply", "correct"];');
    expect(actions).toContain('case "note":\n      return ["correct"];');
    expect(actions).toContain('actions.push("correct");');
  });

  it("every screen reads a text through currentText (P3-02)", () => {
    expect(read("components/UndeliveredPanel.svelte")).toContain("{item.text}");
    expect(read("components/UndeliveredPanel.svelte")).not.toContain("item.message.text");
    const handover = read("pages/HandoverPage.svelte");
    expect(handover.match(/currentText\(view\.entry, view\.corrections\)/g)).toHaveLength(2);
    expect(handover).toContain("correctionsByTarget(entries)");
    expect(handover).toContain('<span class="row-body">{text(entry)}</span>');
    expect(handover).not.toContain('entry.text ?? ""}</span>');
  });

  it("the handover's 'open for' counts from the latest reopening, as the top bar does (P5-37)", () => {
    const handover = read("pages/HandoverPage.svelte");
    expect(handover).toContain("openSinceOf(current, entries) ?? current.createdAt");
    expect(handover).toContain("formatElapsed(nowMs - Date.parse(openSince ?? current.createdAt))");
    expect(handover).not.toContain("formatElapsed(nowMs - Date.parse(current.createdAt))");
    const bar = read("components/IncidentSwitcher.svelte");
    expect(bar).toContain("?.openSince ??");
  });

  it("the handover lists and the open-items card use the same column component (P3-03)", () => {
    const handover = read("pages/HandoverPage.svelte");
    expect(handover).toContain("<StatusSlots");
    expect(handover).toContain("inflightText={inflight(view.entry.id)}");
    expect(handover).not.toContain("stripChip");
    expect(handover).not.toContain("stripText");
    // The header labels on both lists of outgoing messages; the age after the time.
    expect(handover.match(/<StatusColumnHead \/>/g)).toHaveLength(2);
    expect(handover).toContain('<span class="row-meta age" title={t("handover.column.age")}');
    expect(handover).not.toContain('class="row-strip strip"');
    const open = read("components/UndeliveredPanel.svelte");
    expect(open).toContain("<StatusSlots strip={item.strip} />");
    expect(open).not.toContain("statusChip");
    // The queue's table keeps its chip, with the column's symbol in it instead of the dot
    // (the counter chips in the card's title keep theirs: nothing more changes there).
    const queue = read("pages/QueuePage.svelte");
    expect(queue).toContain("<SlotSymbol shape={queueRowShape(row.status)} />");
    expect(queue).not.toMatch(/<td class="state">[\s\S]*?chip-dot[\s\S]*?<\/td>/);
    // Print keeps the strip's words with their times.
    const print = read("pages/PrintPage.svelte");
    expect(print).toContain("stripText(item, null)");
    expect(print).not.toContain("StatusSlots");
  });

  it("the compose card is one card with two tabs keyed on aria-selected", () => {
    const page = read("pages/JournalPage.svelte");
    expect(page).toContain('class="tabs" role="tablist"');
    expect(page.match(/aria-selected=\{tab === "/g)).toHaveLength(2);
    expect(page).toContain("<ComposeForm");
    expect(page).toContain("<ManualEntryForm");
    expect(page).toContain("grid-template-columns: minmax(0, 1fr) 320px");
    expect(page).toContain("@media (max-width: 60rem)");
  });

  it("New record is the first tab and the one shown on load; MeshCore is the second (P3-01)", () => {
    const page = read("pages/JournalPage.svelte");
    expect(page).toContain('let tab: "record" | "meshcore" = $state("record");');
    const record = page.indexOf('id="tab-record"');
    const meshcore = page.indexOf('id="tab-meshcore"');
    expect(record).toBeGreaterThan(-1);
    expect(meshcore).toBeGreaterThan(record);
    expect(page.slice(record, meshcore)).toContain('t("journal.add.title")');
    expect(page.slice(meshcore)).toContain('t("journal.compose.title")');
    // A opens New record, N opens MeshCore: each form reveals its own tab.
    expect(page).toContain('onreveal={() => (tab = "record")}');
    expect(page).toContain('onreveal={() => (tab = "meshcore")}');
    expect(read("components/ManualEntryForm.svelte")).toContain('onShortcut("addNote"');
    expect(read("components/ComposeForm.svelte")).toContain('onShortcut("newMessage"');
    // Reply goes to the tab the incoming message's transport decides.
    expect(page).toContain("replyPrefill(entry)");
  });

  it("MeshCore has no Via control and always sends; New record offers phone, courier, verbal for the two message types (P3-01)", () => {
    const meshcore = read("components/ComposeForm.svelte");
    expect(meshcore).not.toContain("send.transport");
    expect(meshcore).not.toContain("TRANSPORTS");
    expect(meshcore).toContain("hubRadio.send({");
    expect(meshcore).toContain('{t("send.send")}');
    expect(meshcore).not.toContain("journal.add.save");
    expect(meshcore).toContain('t("send.bytes"');

    const record = read("components/ManualEntryForm.svelte");
    expect(record).toContain("{#each RECORD_TYPES as option (option)}");
    expect(record).toContain("{#each NON_MESH_TRANSPORTS as option (option)}");
    expect(record).not.toContain("send.transport.mesh");
    expect(record).toContain('{t("journal.add.save")}');
    expect(record).not.toContain("send.bytes");
    // From on an incoming message, To on an outgoing one; both and Via only for messages.
    expect(record).toContain(
      'kind === "message_in" ? t("journal.add.counterparty") : t("journal.add.recipient")',
    );
    expect(record).toContain("{#if isMessage}");
    expect(record).toMatch(
      /resendByHand\(replaces, \{\s*transport,\s*body: text,\s*pointId: chosenPoint,?\s*\}\)/,
    );
  });

  // P4-06: the browser owns no radio. The MeshCore tab and send to all post to the hub and
  // are disabled with a one-line reason while no hub with a radio can be asked; the login
  // gate shows the enrol card to a browser that is not a device and the password card when
  // the hub asks; logged out, the journal is read-only; the device key is touched in one file.
  it("the radio is the hub's: the forms post to it and say why they are disabled; the login gate and the read-only journal exist (P4-06)", () => {
    for (const gone of [
      "radio/index.ts",
      "radio/serial.ts",
      "radio/radioStore.svelte.ts",
      "radio/outbox.svelte.ts",
      "radio/sendQueue.svelte.ts",
      "radio/sendActions.ts",
      "radio/capability.ts",
      "radio/contactSource.ts",
      "test-support/fakeWebSerial.ts",
      "test-support/fakeWebBluetooth.ts",
    ]) {
      expect(existsSync(join(srcDir, gone)), gone).toBe(false);
    }
    // No capability check, no Web Serial / Bluetooth, no outbox or send queue in the sources.
    const words =
      /navigator\.serial|navigator\.bluetooth|Web Serial|Web Bluetooth|capabilityOf|ContactSource|createOutbox|createSendQueue|sendActions\./;
    for (const file of sourceFiles(srcDir)) {
      if (file.endsWith("journal.test.ts")) {
        continue;
      }
      expect(readFileSync(file, "utf8"), file).not.toMatch(words);
    }
    // The compose forms: the hub's radio, the one-line reason, the byte counter as feedback.
    for (const file of ["components/ComposeForm.svelte", "components/BatchComposeForm.svelte"]) {
      const text = read(file);
      expect(text, file).toContain("hubRadio.availability()");
      expect(text, file).toContain('t("send.offline")');
      expect(text, file).toContain('t("send.radioElsewhere")');
      expect(text, file).toContain("data-send-disabled={availability}");
      expect(text, file).toContain("disabledReason === null");
      expect(text, file).toContain("previewText(body, drill)");
    }
    expect(read("components/BatchComposeForm.svelte")).toContain("hubRadio.sendAll({");
    // The pages: retry, give up and the status request go to the hub; the state is the hub's queue.
    for (const page of ["pages/JournalPage.svelte", "pages/HandoverPage.svelte"]) {
      const text = read(page);
      expect(text, page).toContain("hubRadio.retry(message.id)");
      expect(text, page).toContain("sendStateOf(messageId, queue)");
      expect(text, page).toContain("inflightText(messageId, queue)");
      expect(text, page).toContain("sync.revision();");
      expect(text, page).toContain("hubRadio.revision();");
    }
    expect(read("pages/JournalPage.svelte")).toContain("hubRadio.giveUp(message.id, reason)");
    expect(read("pages/HandoverPage.svelte")).toContain("text: STATUS_REQUEST_BODY");
    expect(read("pages/QueuePage.svelte")).toContain("hubRadio.queue()");
    expect(read("pages/QueuePage.svelte")).toContain("hubRadio.retry(id)");
    // The login gate in App.svelte, the two cards, the read-only journal.
    const app = read("App.svelte");
    expect(app).toContain('{#if authPhase === "enrol" || newDevice}');
    expect(app).toContain("<EnrolCard />");
    expect(app).toContain("<LoginCard />");
    expect(app).toContain('authPhase === "setup"');
    expect(read("components/EnrolCard.svelte")).toContain('class="code-boxes"');
    expect(read("components/EnrolCard.svelte")).toContain("auth.enrol(code, deviceName.trim())");
    expect(read("components/EnrolCard.svelte")).toContain(
      "fillBoxes(boxes, index, event.clipboardData",
    );
    expect(read("components/LoginCard.svelte")).toContain("auth.loginWithPassword(password)");
    expect(read("components/TopBar.svelte")).toContain("<InvitationPopover />");
    expect(read("components/InvitationPopover.svelte")).toContain(
      "countdown(invitation.expiresAt, nowMs)",
    );
    const journal = read("pages/JournalPage.svelte");
    expect(journal).toContain("{#if readOnly}");
    expect(journal).toContain('{t("journal.readOnly")}');
    // Since P4-14 a closed operation is read-only too.
    expect(journal).toContain("readOnly={readOnly || !incidentOpen}");
    expect(read("components/Timeline.svelte")).toContain("readOnly = false,");
    // P5-01: neither the compose card nor "closed" before the incident's entries are in; the
    // switcher re-reads on every synced change; the cards call no sync themselves (the one
    // path is auth's onLoggedIn); the radio actions flush; Settings lists the devices.
    expect(journal).toContain("{:else if loading}");
    expect(journal).toContain("data-journal-loading");
    expect(journal).toContain("entriesFor !== current.id");
    expect(read("components/IncidentSwitcher.svelte")).toMatch(
      /\$effect\(\(\) => \{\s*void incidentId;\s*sync\.revision\(\);\s*void reload\(\);\s*\}\);/,
    );
    expect(read("components/EnrolCard.svelte")).not.toContain("syncNow");
    expect(read("components/LoginCard.svelte")).not.toContain("syncNow");
    const services = read("sync/index.ts");
    expect(services).toMatch(/onLoggedIn: \(\) => void sync\.syncNow\(\),/);
    expect(services.match(/sync\.syncNow\(\)/g)).toHaveLength(3);
    expect(services).toMatch(/flush: \(\) => sync\.flush\(\),/);
    expect(read("pages/SettingsPage.svelte")).toContain("data-settings-devices");
    expect(read("pages/SettingsPage.svelte")).toContain("sync.devices()");
    // The device key is touched in one place, and the store merges, never overwrites.
    for (const file of sourceFiles(srcDir)) {
      if (
        file.endsWith("deviceKey.ts") ||
        file.endsWith("deviceKey.test.ts") ||
        // P4-16: signs with the shared fixture's test key to prove the hub's signature verifies here.
        file.endsWith("entrySignature.test.ts") ||
        file.endsWith("journal.test.ts")
      ) {
        continue;
      }
      expect(readFileSync(file, "utf8"), file).not.toMatch(/subtle\.generateKey|subtle\.sign\(/);
    }
    expect(read("lib/deviceKey.ts")).toContain("subtle.generateKey(ALGORITHM, false,");
    const store = read("store/journalStore.ts");
    expect(store).toContain("async mergeEntry(entry: JournalEntry): Promise<MergeOutcome>");
    expect(store).toContain("async mergeIncident(incident: Incident): Promise<MergeOutcome>");
    expect(store).toContain("newerWins(value, existing)");
    // The catalogs carry the sync chip, the gate and the reasons, in both languages.
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    for (const key of [
      "sync.offline",
      "sync.via.box",
      "sync.via.internet",
      "send.offline",
      "send.radioElsewhere",
      "enrol.title",
      "login.password",
      "invite.action",
      "journal.readOnly",
      "radio.status.elsewhere",
    ]) {
      expect(en[key], key).toBeDefined();
      expect(da[key], key).toBeDefined();
    }
    expect(en["sync.offline"]).toBe("Not connected to the box");
    expect(en["enrol.title"]).toBe("Ask someone at the table for a code");
    for (const key of Object.keys(en)) {
      expect(key, key).not.toMatch(
        /connectUsb|connectBle|noSerial|noBluetooth|noRadioApi|hubUrl$|maxSendAttempts|sendGap|radio\.log\.(title|clear|empty)/,
      );
    }
  });

  it("the status chain is the radio's: a message by hand has an empty column, no Give up, no history (P3-07)", () => {
    const timeline = read("components/Timeline.svelte");
    // The Give up form offers the radio's one manual status and nothing per transport.
    expect(timeline).toContain("{#each MANUAL_STATUSES as next (next)}");
    expect(timeline).not.toContain("manualStatusesFor");
    // Give up comes from the pure rule, which offers it on a radio message only.
    const actions = read("lib/rowActions.ts");
    expect(actions).toContain('const radio = input.transport === "mesh" && input.status !== null;');
    expect(actions).toContain('(input.status === "pending" || input.status === "sent")');
    // The New record tab: one button, "Add to journal", no preview and no byte counter.
    const record = read("components/ManualEntryForm.svelte");
    expect(record).toContain('{t("journal.add.save")}');
    expect(record).not.toMatch(/previewText|messagePrefix|send\.bytes|send\.textHelp/);
    // The print page writes the strip sentence and the status word for a radio message only.
    const print = read("pages/PrintPage.svelte");
    expect(print).toMatch(/view\.status === null\s*\?\s*null\s*:\s*view\.strip\.map/);
    expect(print).toContain('{view.status === null ? "" : t(`journal.status.${view.status}`)}');
    for (const catalog of ["i18n/en.json", "i18n/da.json"]) {
      const text = read(catalog);
      // The reason is a fixed text since P5-03 (store/handoff.ts), no translation.
      expect(text, catalog).not.toContain("handover.givenUp.resentReason");
      expect(text, catalog).not.toMatch(/"handover\.givenUp\.resentDone": "[^"]*\{n\}/);
    }
    // The dead code and strings are gone from every source under src/.
    const gone = [
      "manualStatusesFor",
      "MESH_MANUAL_STATUSES",
      "byHand",
      "send.record",
      "send.manual.sent",
      "send.manual.delivered",
      "journal.slot.byHand",
    ];
    for (const file of sourceFiles(srcDir)) {
      if (file.endsWith("journal.test.ts")) {
        continue;
      }
      const text = readFileSync(file, "utf8");
      for (const word of gone) {
        expect(text, `${file} still says ${word}`).not.toContain(word);
      }
    }
  });

  it("a queued message can be given up; only a live transmission hides Give up (P3-08)", () => {
    // The row rule reads two facts, transmitting and waiting, never one "inflight".
    const actions = read("lib/rowActions.ts");
    expect(actions).toContain("sendState: SendState;");
    expect(actions).toContain('input.sendState !== "transmitting"');
    expect(actions).toContain(
      "input.canRetry && !isFinal(input.status) && input.sendState === null",
    );
    expect(actions).not.toContain("inflight");
    const state = read("lib/sendState.ts");
    expect(state).toContain('export type SendState = "transmitting" | "waiting" | null;');
    expect(state).toContain("isTransmitting(queue.active, messageId)");
    expect(state).toContain(
      'export const TRANSMITTING_PHASES: readonly SendPhase[] = ["sending", "awaiting_ack"];',
    );
    // The timeline feeds the rule from the page's sendState; the column keeps its words.
    const timeline = read("components/Timeline.svelte");
    expect(timeline).toContain("sendState: sendState(view.entry.id),");
    expect(timeline).not.toContain("inflight: inflightText !== null");
    expect(timeline).toContain("sendState(view.entry.id) === null");
    for (const page of ["pages/JournalPage.svelte", "pages/HandoverPage.svelte"]) {
      const text = read(page);
      // The hub's queue is the one source (P4-06); nothing is written by hand here.
      expect(text, page).toContain("sendStateOf(messageId, queue)");
      expect(text, page).not.toContain("recordManualStatus");
      expect(text, page).not.toContain("outbox.send(");
    }
    // Give up goes to the hub, which takes the message out of its queue first; the handover
    // has no manual write of its own (P4-00: send by courier is the New record tab's).
    expect(read("pages/JournalPage.svelte")).toContain("hubRadio.giveUp(");
    expect(read("pages/HandoverPage.svelte")).not.toContain("giveUp(");
    expect(read("components/ManualEntryForm.svelte")).toContain("resendByHand(replaces, {");
    expect(read("store/index.ts")).not.toMatch(
      /export async function (recordManualStatus|resendByHand)/,
    );
    // The handover hides Send by courier while the radio is transmitting.
    expect(read("pages/HandoverPage.svelte")).toContain("{#if canMark(view)}");
    // The MeshCore tab is disabled with the reason while no hub with a radio answers (P4-06).
    const compose = read("components/ComposeForm.svelte");
    expect(compose).not.toMatch(/radioReady &&\s*!busy/);
    expect(compose).toContain("disabled={disabledReason !== null}");
    // The help line on the "Undelivered messages" card while the hub's queue is paused.
    const open = read("components/UndeliveredPanel.svelte");
    expect(open).toContain("{#if pausedCount > 0}");
    expect(open).toContain('{t("journal.undelivered.paused", { n: pausedCount })}');
    expect(read("pages/JournalPage.svelte")).toContain('queue.phase === "paused"');
    expect(read("pages/JournalPage.svelte")).toContain("{pausedCount}");
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    expect(en["journal.undelivered.paused.other"]).toBe(
      "{n} wait for the radio: open one to give it up.",
    );
    expect(da["journal.undelivered.paused.other"]).toContain("{n} venter");
    expect(en["radio.error.transmitting"]).toBeDefined();
    expect(da["radio.error.transmitting"]).toBeDefined();
  });

  it("text protocol v2 (P4-00): the text as typed, two slots, delivered is final, undelivered messages replace the unconfirmed list, no close", () => {
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    // The row rule: Retry or Send, Give up on pending or sent, Correct; delivered is final.
    const actions = read("lib/rowActions.ts");
    expect(actions).toContain(
      'export type RowAction = "retry" | "send" | "mark" | "correct" | "reply" | "retryAll";',
    );
    expect(actions).toContain('return status === "delivered";');
    expect(actions).not.toMatch(/"close"|CloseError|closable/i);
    // The store: no numbering, the one manual status, delivered final.
    const outgoing = read("store/outgoing.ts");
    expect(outgoing).toContain('export const MANUAL_STATUSES: readonly Status[] = ["given_up"];');
    // The write itself is the hub's since P4-06 (POST /radio/give-up): no local path is left.
    expect(outgoing).not.toContain("recordManualStatus");
    expect(outgoing).toContain("export function messagePrefix(drill: boolean): string {");
    expect(outgoing).toContain(
      "export function composeText(body: string, drill = false): string {",
    );
    expect(outgoing).not.toMatch(/nextSeq|lastSeq|appendMessageOut|metaSeq/);
    const store = read("store/journalStore.ts");
    expect(store).not.toMatch(/appendMessageOut|onWrite|notify\(|Written/);
    expect(read("store/db.ts")).toContain(
      "export type MetaValue = number | string | StoredDeviceKey;",
    );
    // The compose forms: the text as typed, the drill prefix the one thing in front.
    const compose = read("components/ComposeForm.svelte");
    expect(compose).toContain("previewText(body, drill)");
    expect(compose).not.toMatch(/lastSeq|loadLast/);
    expect(compose).toMatch(
      /preview\.prefix === ""\s*\?\s*t\("send\.textHelp"\)\s*:\s*t\("send\.textHelpPrefix", \{ prefix: preview\.prefix \}\)/,
    );
    const batch = read("components/BatchComposeForm.svelte");
    expect(batch).toContain("previewText(body, drill)");
    expect(batch).not.toMatch(/lastSeq|loadLast|batchPreview/);
    expect(batch).toContain('<th scope="rowgroup" colspan="2">');
    // The correction form keeps the drill prefix fixed and nothing else.
    expect(read("lib/correctionForm.ts")).toContain(
      "splitPrefix(entry, currentText(entry, corrections))",
    );
    expect(read("store/journalView.ts")).toContain(
      "if (!hasStatusChain(message) || !text.startsWith(DRILL_PREFIX)) {",
    );
    // The timeline: no Close button, no Close form, no L; Give up with the close icon.
    const timeline = read("components/Timeline.svelte");
    expect(timeline).not.toMatch(
      /closeForm\(|startClose\(|saveClose\(|data-close-form|closeMessage/,
    );
    expect(timeline).toContain('<Icon name="close" />{t("journal.action.status")}');
    expect(read("lib/shortcuts.ts")).not.toMatch(/closeMessage|"l":|\bL\b/);
    // The side card: undelivered messages, a jump button per row and nothing else on it.
    const open = read("components/UndeliveredPanel.svelte");
    expect(open).toContain('{t("journal.undelivered.title")}');
    expect(open).toContain("UndeliveredItem");
    expect(open).not.toMatch(/canClose|onclose|data-close-form|row-actions/);
    const journal = read("pages/JournalPage.svelte");
    // Over the filtered list since P4-14 (`shown` is every entry while no point is selected).
    expect(journal).toContain("undeliveredItems(shown)");
    expect(journal).toContain(
      "<UndeliveredPanel groups={undelivered} {labels} {pausedCount} onselect={showEntry} />",
    );
    expect(journal).not.toMatch(/closeByHand|canClose/);
    // The journal view: the list is pending, sent and given up, oldest first; the handover's
    // waiting list pending and sent.
    const view = read("store/journalView.ts");
    expect(view).toContain(
      'export const UNDELIVERED_STATUSES: readonly Status[] = ["pending", "sent", "given_up"];',
    );
    expect(view).toContain(
      'export const WAITING_STATUSES: readonly Status[] = ["pending", "sent"];',
    );
    expect(view).toContain(
      'for (const entry of sortedOldestFirst(entries)) {\n    if (entry.type !== "message_out"',
    );
    expect(view).toContain('const CHAIN: readonly Status[] = ["sent", "delivered", "given_up"];');
    expect(view).toContain(
      'export type StripKind = "pending" | "sent" | "delivered" | "given_up" | "waiting";',
    );
    // The handover: an undelivered list of plain rows, a given-up list with Retry and Send
    // by courier, no Close anywhere, nothing read out of an incoming text.
    const handover = read("pages/HandoverPage.svelte");
    expect(handover).toContain('data-list="undelivered"');
    expect(handover).toContain("lists.undelivered");
    expect(handover).toContain("openable={historyLines(view) > 0}");
    expect(handover).not.toMatch(/closeByHand|closeButton|closeForm\(view\)|data-close-form/);
    expect(handover).toContain('t("handover.givenUp.courier")');
    expect(handover).toContain('t("send.retry")');
    expect(handover).toMatch(/reason\.trim\(\) === ""[\s\S]{0,160}journal\.point\.close/);
    const handoverView = read("store/handoverView.ts");
    expect(handoverView).toContain("export function undeliveredOrders(");
    expect(handoverView).not.toMatch(/rogerSources|lateRoger|RogerIds/);
    // Send by courier writes the reason on the original as a given-up by hand.
    // Since P4-06 the hub writes it (POST /radio/give-up, sync/index.ts resendByHand).
    expect(read("store/handover.ts")).not.toContain("recordManualStatus");
    expect(read("sync/index.ts")).toContain("hubRadio.giveUp(original.id, reason)");
    expect(read("components/ManualEntryForm.svelte")).toContain("replaced: givenUp");
    // The queue page has no number column.
    const queue = read("pages/QueuePage.svelte");
    expect(queue).toContain('<th scope="rowgroup" colspan="6">');
    expect(queue).not.toContain("queue.item.seqNo");
    // The folder is gone: no Settings card, no chip action, no store meta key.
    expect(read("pages/SettingsPage.svelte")).not.toMatch(/folder|Folder/);
    // The actions: the two pages, the box status page (P4-10), reload, sync now, log in; no folder.
    expect(read("lib/statusChips.ts")).toMatch(
      /export type ChipActionKind =\s*\|?\s*"openRadio"\s*\|\s*"openSettings"\s*\|\s*"openBoxStatus"\s*\|\s*"reload"\s*\|\s*"syncNow"\s*\|\s*"login";/,
    );
    expect(read("components/StatusChips.svelte")).not.toMatch(/folder|Folder/);
    expect(read("main.ts")).not.toMatch(/folder|Folder/);
    // The words, in both catalogs: the new lists, the storage warning, nothing confirmed.
    expect(en["journal.undelivered.title"]).toBe("Undelivered messages");
    expect(da["journal.undelivered.title"]).toBe("Ikke leverede beskeder");
    expect(en["handover.undelivered.title"]).toBe("Undelivered messages");
    expect(da["handover.undelivered.title"]).toBe("Ikke leverede beskeder");
    expect(en["journal.action.status"]).toBe("Give up");
    expect(da["journal.action.status"]).toBe("Opgiv");
    expect(en["send.textHelp"]).toBe("Sent as typed. Danish letters count two bytes each.");
    expect(en["settings.storage.notPersisted"]).toBe(
      "This browser may clear its local copy of the journal; the box keeps the journal.",
    );
    expect(en["chip.clock.notConfirmed"]).toBe("Clock not confirmed");
    for (const key of Object.keys(en)) {
      expect(key, key).not.toMatch(
        /journal\.open\.|handover\.open\.|journalFolder|journal\.close\.|handover\.givenUp\.close|journal\.action\.close|closeMessage|slot\.(at\.|not\.|count\.)?roger|counter\.(roger|closed)|history\.(closed|afterClose)|slot\.closed|journal\.batch\.text$|queue\.compose\.textHelp|item\.seqNo|exportedToFolder|storage\.(needsPermission|error|noFolder)|unconfirmed|rogerFrom|manual\.roger|status\.roger/,
      );
      expect(da[key], key).toBeDefined();
    }
    for (const key of Object.keys(da)) {
      expect(en[key], key).toBeDefined();
    }
    for (const [key, value] of Object.entries(en)) {
      if (!key.startsWith("chip.clock") && !key.startsWith("settings.clock")) {
        expect(value, key).not.toMatch(/\bconfirm/i);
        expect(da[key], key).not.toMatch(/bekræft/i);
      }
    }
  });

  it("the side cards are cards with the count in the title", () => {
    for (const file of ["components/UndeliveredPanel.svelte", "components/LastHeardPanel.svelte"]) {
      const text = read(file);
      expect(text, file).toContain('class="card"');
      expect(text, file).toContain('class="count"');
      expect(text, file).toMatch(/class="rows rows-[23]"/);
    }
  });

  it("the setup card shows while no operator name is set, and the gate goes to the journal", () => {
    const page = read("pages/JournalPage.svelte");
    expect(page).toContain("{#if !hasOperatorName()}");
    expect(page).toContain("<SetupCard />");
    const setup = read("components/SetupCard.svelte");
    expect(setup).toContain("updateSettings({ operatorName: trimmed })");
    expect(setup).toContain("setClockConfirmed(");
    // The radio is the box's (P4-06): nothing to connect on first run.
    expect(setup).not.toContain("connect(");
    const app = read("App.svelte");
    expect(app).toContain(': "journal",');
    expect(app).not.toContain(': "settings");');
  });

  // P4-16: every entry this device writes is signed over its RFC 8785 form, the hub's device list
  // is pulled for the export's keys, and the box status page verifies the journal.
  it("entries are signed by the store with the device key, the export carries the devices, the box verifies the journal (P4-16)", () => {
    expect(existsSync(join(srcDir, "lib/jcs.ts"))).toBe(true);
    expect(read("lib/canonical.ts")).toContain('import { canonicalize } from "./jcs.ts"');
    const signing = read("lib/entrySignature.ts");
    expect(signing).toContain("export function entrySigningMessage(");
    expect(signing).toContain('delete unsigned["signature"]');
    // The store signs in its one write path, before validating; nothing else signs an entry.
    const store = read("store/journalStore.ts");
    expect(store).toContain("await this.sign(entrySigningMessage(entry))");
    expect(store).toContain("entry.signature = signature;");
    expect(read("store/index.ts")).toContain("sign: signWithDeviceKey,");
    for (const file of sourceFiles(srcDir)) {
      if (/journalStore\.ts$|entrySignature\.ts$|\.test\.ts$|test-support/.test(file)) {
        continue;
      }
      expect(readFileSync(file, "utf8"), file).not.toMatch(/signEntry\(|entrySigningMessage\(/);
    }
    // The sync client pulls the devices and the export carries them.
    const sync = read("sync/syncClient.svelte.ts");
    expect(sync).toContain('"/sync/devices"');
    expect(sync).toContain("store.mergeDevices([exportDevice(device)])");
    expect(store).toContain("...(devices.length > 0 ? { devices } : {}),");
    // The box status page: one button, the verdict, the devices, what fails.
    const page = read("pages/BoxStatusPage.svelte");
    expect(page).toContain("boxPortal.verifyJournal()");
    expect(page).toContain("data-verify-journal");
    expect(page).toContain('data-verify-result="ok"');
    expect(page).toContain('data-verify-result="failed"');
    // P5-10: the button runs the check (POST), the page opens on the report the box kept (GET)
    // and names the entries of since-revoked devices; "Let someone in" can name a device.
    expect(read("sync/box.svelte.ts")).toContain('client.post("/box/verify-journal")');
    expect(read("sync/box.svelte.ts")).toContain('get("/box/verify-journal")');
    expect(page).toMatch(/boxPortal\s*\.lastVerification\(\)/);
    expect(page).toContain("data-verify-revoked");
    const invite = read("components/InvitationPopover.svelte");
    expect(invite).toContain("invitableDevices(sync.devices(), settings.deviceId)");
    expect(invite).toContain("data-invitation-for-device");
    expect(read("sync/auth.svelte.ts")).toContain(
      'client.post("/auth/invitations", { forDeviceId })',
    );
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    for (const key of [
      "box.status.verify.action",
      "box.status.verify.ok.other",
      "box.status.verify.failed.other",
      "box.status.verify.reason.bad_signature",
      "box.status.verify.reason.unsigned",
      "box.status.verify.reason.unknown_device",
      "box.status.verify.revoked.other",
      "invite.forDevice",
      "invite.forDevice.new",
      "invite.forDevice.help",
      "invite.forDevice.named",
    ]) {
      expect(en[key], key).toBeDefined();
      expect(da[key], key).toBeDefined();
    }
  });

  it("the forms are on the components, not the transition rules", () => {
    for (const file of ["components/ComposeForm.svelte", "components/ManualEntryForm.svelte"]) {
      const text = read(file);
      expect(text, file).toContain('class="btn btn-primary"');
      expect(text, file).toContain('class="field field-grow text"');
      expect(text, file).toContain('class="meta field-help"');
      expect(text, file).not.toMatch(/class="(secondary|small|error)"/);
    }
  });
});
