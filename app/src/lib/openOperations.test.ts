// What the screens say while more than one operation is open (P5-27): the warning line, the
// switcher's option labels and the sentence under Create and Reopen — and, on the sources (there
// is no component test harness), that the switcher, the journal page and the board show them.
// Times are built with the formatter under test or with toLocale*, never as literals: vitest
// formats in the machine's locale.

import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { language, t } from "../i18n/index.svelte.ts";
import type { OpenOperation } from "../store/incidents.ts";
import type { Incident } from "../store/types.ts";
import { svelteSource } from "../test-support/svelteSource.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  formatOpenSince,
  listOf,
  namedSince,
  oneOpenText,
  openOptionLabel,
  operationName,
  severalOpenText,
} from "./openOperations.ts";

const [walkthroughIncident] = loadWalkthrough().incidents as [Incident];
// The evening of the walkthrough, as the screens' clock.
const NOW = Date.parse("2026-10-28T21:00:00Z");

function operation(n: number, openSince: string, extra: Partial<Incident> = {}): OpenOperation {
  return {
    incident: {
      ...walkthroughIncident,
      id: `01JB8ZK3QX9V2M4N6P8R0T2X0${n}`,
      name: "Strømsvigt",
      createdAt: openSince,
      ...extra,
    },
    openSince,
  };
}

const first = operation(1, "2026-10-28T18:02:11Z");
const second = operation(2, "2026-10-28T18:05:40Z");
const drill = operation(3, "2026-10-28T18:30:00Z", { name: "Efterår", drill: true });

function src(file: string): string {
  return readFileSync(fileURLToPath(new URL(`../${file}`, import.meta.url)), "utf8");
}

describe("the time an operation has been open since", () => {
  it("is the time to the second on the same day, with the date in front on another", () => {
    const at = new Date(first.openSince);
    expect(formatOpenSince(first.openSince, NOW)).toBe(
      at.toLocaleTimeString(language(), { timeStyle: "medium" }),
    );
    const nextDay = NOW + 24 * 3_600_000;
    expect(formatOpenSince(first.openSince, nextDay)).toBe(
      at.toLocaleString(language(), { dateStyle: "medium", timeStyle: "medium" }),
    );
    // Two made within one minute read differently: the seconds are there.
    expect(formatOpenSince("2026-10-28T18:02:11Z", NOW)).not.toBe(
      formatOpenSince("2026-10-28T18:02:48Z", NOW),
    );
  });
});

describe("the warning line", () => {
  it("is not there while none or one is open", () => {
    expect(severalOpenText([], NOW)).toBeNull();
    expect(severalOpenText([first], NOW)).toBeNull();
  });

  it("names each open operation with its time, the open one first, and says to close one", () => {
    const text = severalOpenText([first, second], NOW);
    expect(text).toBe(
      t("journal.incident.severalOpen", {
        n: 2,
        list: listOf([namedSince(first, NOW), namedSince(second, NOW)]),
      }),
    );
    // Equal names, told apart by the time.
    expect(namedSince(first, NOW)).not.toBe(namedSince(second, NOW));
    expect(text).toContain(formatOpenSince(first.openSince, NOW));
    expect(text).toContain(formatOpenSince(second.openSince, NOW));
    expect(text?.indexOf(formatOpenSince(first.openSince, NOW))).toBeLessThan(
      text?.indexOf(formatOpenSince(second.openSince, NOW)) ?? -1,
    );
    expect(text).toContain("2");
    expect(text).not.toContain("{");
  });

  it("counts three, and a drill reads as one", () => {
    const text = severalOpenText([first, second, drill], NOW);
    expect(text).toContain("3");
    expect(text).toContain(operationName(drill.incident));
    expect(operationName(drill.incident)).toBe(t("drill.incidentName", { name: "Efterår" }));
    expect(operationName(first.incident)).toBe("Strømsvigt");
  });

  it("has both forms in both catalogs, with the task's words", () => {
    const en = JSON.parse(src("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(src("i18n/da.json")) as Record<string, string>;
    for (const catalog of [en, da]) {
      for (const key of [
        "journal.incident.severalOpen.one",
        "journal.incident.severalOpen.other",
        "journal.incident.openSince",
        "journal.incident.optionSince",
        "journal.incident.oneOpenSince",
      ]) {
        expect(catalog[key], key).toBeDefined();
      }
      expect(catalog["journal.incident.severalOpen.other"]).toContain("{n}");
      expect(catalog["journal.incident.severalOpen.other"]).toContain("{list}");
      expect(catalog["journal.incident.oneOpenSince"]).toContain("{time}");
    }
    expect(en["journal.incident.severalOpen.other"]).toBe(
      "{n} operations are open: {list}. Close the one that should not be open.",
    );
    expect(da["journal.incident.severalOpen.other"]).toBe(
      "{n} indsatser er åbne: {list}. Luk den, der ikke skal være åben.",
    );
    expect(da["journal.incident.openSince"]).toBe("“{name}” (åben siden {time})");
  });
});

describe("the switcher's words", () => {
  it("an open operation is its name alone while it is the only one, with its time while more are", () => {
    expect(openOptionLabel(first, [first], NOW)).toBe("Strømsvigt");
    expect(openOptionLabel(first, [first, second], NOW)).toBe(
      t("journal.incident.optionSince", {
        name: "Strømsvigt",
        time: formatOpenSince(first.openSince, NOW),
      }),
    );
    expect(openOptionLabel(first, [first, second], NOW)).not.toBe(
      openOptionLabel(second, [first, second], NOW),
    );
  });

  it("the sentence under Create and Reopen names the open operation by the rule: the first", () => {
    expect(oneOpenText([], NOW)).toBeNull();
    expect(oneOpenText([first], NOW)).toBe(t("journal.incident.oneOpen", { name: "Strømsvigt" }));
    expect(oneOpenText([first, second], NOW)).toBe(
      t("journal.incident.oneOpenSince", {
        name: "Strømsvigt",
        time: formatOpenSince(first.openSince, NOW),
      }),
    );
    expect(oneOpenText([first, second], NOW)).not.toBe(oneOpenText([second, first], NOW));
  });
});

describe("the screens say there are two (P5-27, on the sources)", () => {
  const notice = src("components/SeveralOpenNotice.svelte");
  const switcher = src("components/IncidentSwitcher.svelte");
  const journal = src("pages/JournalPage.svelte");
  const board = src("pages/BoardPage.svelte");

  it("one line, the design's warning message and no new visual; cut to one line where asked", () => {
    expect(notice).toContain('class="msg msg-warn"');
    expect(notice).toContain("data-several-open={open.length}");
    expect(notice).toContain("severalOpenText(open)");
    expect(notice).toContain("{#if text !== null}");
    expect(notice).toContain("text-overflow: ellipsis;");
    expect(notice).toContain("white-space: nowrap;");
    const style = svelteSource(notice).style;
    expect(style).not.toMatch(
      /^\s*(color|background[\w-]*|border[\w-]*|box-shadow|outline|font-size|font-weight|opacity)\s*:/m,
    );
  });

  it("the switcher lists every open operation under Open, the open one first, and closed ones only under Closed", () => {
    expect(switcher).toContain("openOperations = await listOpenOperations();");
    expect(switcher).toContain("<SeveralOpenNotice open={openOperations} />");
    expect(switcher).toContain("{#each openOperations as each (each.incident.id)}");
    expect(switcher).toContain("{openOptionLabel(each, openOperations)}");
    expect(switcher).toContain(
      "incidents.filter((incident) => !openIds.has(incident.id)).sort(compareNewestFirst)",
    );
    expect(switcher).toContain("openOperations[0]?.incident ?? null");
    expect(switcher).toContain("const oneOpen = $derived(oneOpenText(openOperations));");
    expect(switcher.match(/<Icon name="warning" \/>\{oneOpen\}/g)).toHaveLength(2);
    // No sort of operations without a second key is left.
    for (const file of [
      "components/IncidentSwitcher.svelte",
      "store/incidents.ts",
      "lib/board.ts",
    ]) {
      expect(src(file), file).not.toMatch(/createdAt [<>] \w+\.createdAt/);
    }
  });

  it("the journal page and the board show the same line; the board's is cut", () => {
    expect(journal).toContain("openOperations = await listOpenOperations();");
    expect(journal).toContain("<SeveralOpenNotice open={openOperations} />");
    expect(board).toContain("<SeveralOpenNotice {open} cut />");
    expect(board).toContain('data-board-incident={current?.id ?? ""}');
  });

  it("is in the screenshot set: the switcher with two open, and the board's line", () => {
    const script = readFileSync(
      fileURLToPath(new URL("../../scripts/screenshots.mjs", import.meta.url)),
      "utf8",
    );
    expect(script).toContain('shot("switcher-two-open")');
    expect(script).toContain('shot("board-two-open", "1280x720")');
    expect(script).toContain("[data-several-open]");
  });
});
