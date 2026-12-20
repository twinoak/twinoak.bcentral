// The remaining screens on the design language (P2-04, docs/design.md §Screens → Handover,
// Send to all, Register, Radio, Settings). Checked on the sources, since there is no
// component test harness: the five pages and the six components lay out and nothing else
// (no colour, no size, no transition alias or P1-09 class in their style blocks and markup),
// the handover's lists are row lists with quiet actions in a 2 × 2 grid under a slim card,
// the queue is a table under a compose card whose picker is a checklist table grouped by
// street, the register is a toolbar over a table with the form in a side card, the radio is
// a state card, a contacts table and a monospaced log list with Clear, the settings are one
// column of cards each with its own Save or an at-once switch, every table is `.table` with
// its numbers right-aligned, and the transition sheet is gone (P2-05 took the print pages,
// its last users, onto the components).

import { existsSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { svelteSource } from "./test-support/svelteSource.ts";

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

const PAGES = [
  "pages/HandoverPage.svelte",
  "pages/QueuePage.svelte",
  "pages/RegisterPage.svelte",
  "pages/RadioPage.svelte",
  "pages/SettingsPage.svelte",
];

const COMPONENTS = [
  "components/ContactPicker.svelte",
  "components/RegisterForm.svelte",
  "components/AdhocBatchForm.svelte",
  "components/RegisterImport.svelte",
  "components/BatchComposeForm.svelte",
  "components/ShortcutHelp.svelte",
];

const FILES = [...PAGES, ...COMPONENTS];

function read(file: string): string {
  return readFileSync(join(srcDir, file), "utf8");
}

// A component's script and markup, without its <style> block and its comments: what these
// tests looked through before the one reader (P5-38), so no rule covers less than it did.
function scriptAndMarkup(text: string): string {
  const source = svelteSource(text);
  return `${source.script}\n${source.markup}`;
}

// What a component's <style> may not say (docs/design.md §Components: "a component <style>
// block may only lay out"). Padding, gaps and widths in tokens are layout.
const NOT_LAYOUT =
  /^\s*(color|background[\w-]*|border(-[\w-]+)?-color|border|box-shadow|outline|font-size|font-weight|opacity)\s*:/m;

describe("the other screens (P2-04)", () => {
  it("their components carry no colour or size of their own", () => {
    for (const file of FILES) {
      const style = svelteSource(read(file)).style;
      expect(style, file).not.toMatch(NOT_LAYOUT);
      expect(style, file).not.toMatch(/#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(/i);
    }
  });

  it("use none of the P1-09 transition aliases or classes", () => {
    for (const file of FILES) {
      const text = read(file);
      expect(text, file).not.toMatch(
        /--navy|--light\b|--muted|--line\b|--error\b|--surface-in|--surface-given-up|--dot-/,
      );
      const code = scriptAndMarkup(text);
      expect(code, file).not.toMatch(/class="(secondary|small|link|pill|button)[" ]/);
      expect(code, file).not.toMatch(/class="[^"]*\b(secondary|small)\b/);
    }
  });

  it("every control is on the components: no bare button, no field outside .field", () => {
    for (const file of FILES) {
      const text = scriptAndMarkup(read(file));
      for (const match of text.matchAll(/<button\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).toMatch(/class="[^"]*\b(btn|chip|tab)\b/);
      }
      for (const match of text.matchAll(/<(input|select|textarea)\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).not.toMatch(/class="(secondary|small|key)"/);
      }
      for (const match of text.matchAll(/<table\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).toMatch(/class="table"/);
      }
    }
  });

  it("the handover is a slim card over five row-list cards with quiet actions", () => {
    const page = read("pages/HandoverPage.svelte");
    expect(page).toContain('class="card head no-print"');
    // The four of P2-04 and the points card of P3-05, which spans the grid's width.
    expect(page.match(/class="card list-card"/g)).toHaveLength(4);
    expect(page).toContain('class="card list-card points-card"');
    expect(page.match(/<ol class="rows[^"]*">/g)).toHaveLength(5);
    expect(page).toContain("grid-template-columns: repeat(2, minmax(0, 1fr))");
    expect(page).toContain('class="btn btn-quiet"');
    expect(page).toContain('class="row-actions no-print"');
    expect(page).toContain('class="row-form no-print"');
    expect(page).toContain("<StatusSlots");
    expect(page).not.toContain("<table");
    expect(page).toContain("setClockConfirmed(");
    expect(page).toContain("<ComposeForm");
    expect(page).toContain("showToast(");
  });

  it("the handover's compose card holds the tab the action belongs to (P3-01)", () => {
    const page = read("pages/HandoverPage.svelte");
    expect(page).toContain("<ManualEntryForm");
    expect(page).toContain('{#if composeOpen === "meshcore"}');
    expect(page).toContain("open(replyPrefill(entry))");
    expect(page).toContain("open(courierPrefill(view.entry))");
    expect(page).not.toContain("handOffToCourier");
    expect(page).toContain('t("handover.givenUp.resentDone"');
  });

  it("the queue is a compose card over the table, the progress in the card title", () => {
    const page = read("pages/QueuePage.svelte");
    expect(page).toContain("<BatchComposeForm");
    expect(page).toContain('class="card queue-card"');
    expect(page).toContain('class="count progress" role="status"');
    expect(page).toContain("counterChips(queueCounters(");
    expect(page).toContain("queueRowChip(row.status)");
    expect(page).toContain('class="table-box"');
    expect(page).toContain('<th scope="rowgroup" colspan="6">');
    expect(page.match(/t\("send\.retry"\)/g)).toHaveLength(1);
    expect(page).toContain('t("queue.retryAll"');
    // P5-03: a waiting row can be taken out, the estimate is lib/queueEstimate.ts's, and the
    // compose card has the journal's Point select.
    expect(page).toContain("await hubRadio.cancel(id)");
    expect(page).toContain("earliestMs(queue, id, nowMs)");
    expect(read("components/BatchComposeForm.svelte")).toContain("data-point-select");
    expect(page).toContain('t("queue.pausedShort")');
    expect(page).toContain("composeOpen = false");
    const form = read("components/BatchComposeForm.svelte");
    expect(form).toContain("groupByStreet(recipients, language())");
    expect(form).toContain('<th scope="rowgroup" colspan="2">');
    expect(form).toContain('type="checkbox"');
    expect(form).toContain('class="counter" class:field-error={preview.tooLong}');
  });

  it("the register is a toolbar over a table box, the form in a side card at 60 rem", () => {
    const page = read("pages/RegisterPage.svelte");
    expect(page).toContain('class="toolbar no-print"');
    expect(page).toContain('type="search"');
    expect(page).toContain("filterRegister(sorted, query)");
    expect(page).toContain('class="table-box register-box"');
    expect(page).toContain("grid-template-columns: minmax(0, 1fr) 22.5rem");
    expect(page).toContain('"toolbar side"');
    expect(page).toContain("@media (max-width: 60rem)");
    expect(page).toContain('<aside class="side">');
    expect(page).toContain("<RegisterForm");
    expect(page).toContain("<AdhocBatchForm");
    expect(page).toContain("<RegisterImport");
    expect(page).toContain("heardText(entry)");
    expect(page).toContain("showToast(message)");
    const importForm = read("components/RegisterImport.svelte");
    expect(importForm).toContain('class="table-box preview"');
    expect(importForm).toContain("chipClass(ROW_TINT[status])");
  });

  it("the register is a contact list (P3-06): the radio filter, the phone and radio columns, the form's radio section", () => {
    const page = read("pages/RegisterPage.svelte");
    expect(page).toContain("filterByRadio(filterRegister(sorted, query), radioFilter)");
    expect(page).toContain("{#each RADIO_FILTERS as option (option)}");
    expect(page).toContain('t("register.field.phone")');
    expect(page).toContain('t("register.field.radio")');
    // P4-14: the "Assigned to" column after the radio.
    expect(page.indexOf('t("register.field.assignedTo")')).toBeGreaterThan(
      page.indexOf('t("register.field.radio")'),
    );
    expect(page).toContain('aria-label={t("register.radio.none")}>—</span>');
    expect(page).toContain("entry.publicKey.slice(0, 12)");
    expect(page).not.toContain('t("register.field.origin")');
    const form = read("components/RegisterForm.svelte");
    expect(form).toContain("registerFieldsFrom(drafts, existing, entry?.id)");
    expect(form).toContain(
      '<div class="radio" role="group" aria-labelledby="register-radio-heading" data-register-radio>',
    );
    expect(form).toContain("disabled={!check.hasRadio}");
    expect(form).toContain('type="tel"');
    const print = read("pages/PrintRegisterPage.svelte");
    expect(print).toContain('t("register.field.phone")');
    expect(print).toContain('t("register.field.radio")');
    // The MeshCore tab and send to all list the contacts with a radio, nothing else; the New
    // record tab lists every contact.
    expect(read("components/ComposeForm.svelte")).toContain("radioContacts(register)");
    expect(read("components/ComposeForm.svelte")).toContain(
      "{#each recipients as entry (entry.id)}",
    );
    expect(read("components/BatchComposeForm.svelte")).toContain(
      "groupByStreet(recipients, language())",
    );
    expect(read("components/ManualEntryForm.svelte")).toContain(
      "{#each register as entry (entry.id)}",
    );
  });

  it("the pending-row flow of P1-06 has no remaining reference in the sources (P3-06)", () => {
    const gone = [
      "pendingRegister",
      "PendingRegisterRow",
      "pendingRegisterRows",
      "bindPendingRegisterRow",
      "NoPendingRowError",
      "listPendingRegister",
      "register.pending",
      "register.bind",
      "register.bound",
      "register.pendingGone",
      "register.formTitle.bind",
      "importedWithPending",
      "notePending",
    ];
    for (const file of sourceFiles(srcDir)) {
      if (file.endsWith("screens.test.ts")) {
        continue;
      }
      const text = readFileSync(file, "utf8");
      for (const word of gone) {
        expect(text, `${file} still says ${word}`).not.toContain(word);
      }
    }
  });

  it("the radio is the hub's: a state card and the companion's contacts table, no log (P4-06)", () => {
    const page = read("pages/RadioPage.svelte");
    expect(page).toContain('class="card state"');
    expect(page).toContain('<dl class="dl">');
    expect(page).toContain('class="msg msg-warn" role="alert"');
    expect(page).toContain('class="table-box contacts"');
    expect(page).toContain("hubRadio.contacts()");
    expect(page).toContain('t("radio.log.onHub")');
    expect(page).not.toContain("rows-log");
    expect(page).not.toContain("connect(");
    expect(page).not.toContain("<pre");
  });

  it("the radio page warns in one line while the hub holds messages the radio heard and the store refused (P5-30)", () => {
    const page = read("pages/RadioPage.svelte");
    // The count is the hub's RadioState.heldMessages; 0 (or a state from no hub) shows nothing.
    expect(page).toContain(
      'const heldMessages = $derived(availability === "ok" ? (radio?.heldMessages ?? 0) : 0);',
    );
    const line =
      /\{#if heldMessages > 0\}\s*<p class="msg msg-warn" role="alert" data-radio-held>\s*<Icon name="warning" \/>\{t\("radio\.heldMessages", \{ n: heldMessages \}\)\}\s*<\/p>\s*\{\/if\}/;
    expect(svelteSource(page).markup).toMatch(line);
    expect(scriptAndMarkup(page).match(/radio\.heldMessages/g)).toHaveLength(1);
    // The count is {n} with both forms, in both languages (the catalog test checks the rest).
    for (const lang of ["en", "da"]) {
      const catalog = JSON.parse(read(`i18n/${lang}.json`)) as Record<string, string>;
      for (const form of ["one", "other"]) {
        expect(catalog[`radio.heldMessages.${form}`], `${lang} ${form}`).toContain("{n}");
      }
    }
  });

  it("the settings are one column of cards, each with its own Save or an at-once switch (seven since P4-00: the folder card is gone; the Hub card is the hubs and this device since P4-06; the Box card on a box since P4-10; the Board card since P4-13)", () => {
    const page = read("pages/SettingsPage.svelte");
    const cards = page.match(/<(form|section) class="card"/g) ?? [];
    expect(cards).toHaveLength(9);
    expect(page).toContain("{#if onBox()}");
    expect(page).toContain('hashFor("boxStatus")');
    expect(page).toContain('hashFor("box")');
    expect(page).toContain('hashFor("board")');
    expect(page).toContain("data-settings-board");
    expect(page.match(/onsubmit=\{save(Operator|Radio|Hub)\}/g)).toHaveLength(3);
    expect(page.match(/t\("settings\.save"\)/g)).toHaveLength(3);
    expect(page.match(/showToast\(t\("settings\.saved"\)\)/g)).toHaveLength(3);
    expect(page).toContain("data-settings-hubs");
    expect(page).toContain('t("settings.hub.additional")');
    expect(page).toContain("auth.logout()");
    expect(page).not.toMatch(/maxSendAttempts|sendGapSeconds/);
    expect(page).toContain("setClockConfirmed(");
    expect(page).toContain("updateSettings({ fontSize: size })");
    expect(page).toContain("<LanguageSelect");
    expect(page).toContain('hashFor("styleguide")');
    expect(page).toContain("formatBytes(usage.usage");
    expect(page).toContain("max-width: 44rem");
  });

  it("tables keep their numbers right-aligned and stick their header in a box", () => {
    const css = read("styles/components.css");
    expect(css).toMatch(/\.table \.num \{\s*text-align: right;/);
    expect(css).toMatch(/\.table th \{\s*position: sticky;/);
    expect(css).toContain(".table-box {");
    for (const file of ["pages/QueuePage.svelte", "components/RegisterImport.svelte"]) {
      expect(read(file), file).toContain('class="num"');
    }
  });

  it("the box's captures are taken and committed at both sizes; the kit label's are gone (P5-20)", () => {
    // The update card (P5-11), the two cards (P5-12), the backups card, the takeover step, the
    // power and display cards, the first screen with a stick, a box after a takeover.
    const captures = [
      "box-status",
      "box-settings",
      "box-updates",
      "box-backups",
      "box-backups-refused",
      "box-display",
      "box-power",
      "box-takeover",
      "cards",
      "wizard-welcome",
      "wizard-welcome-stick",
      "wizard-takeover",
      "wizard-done",
      // P5-25: the wizard's last step with the manual provider's TXT record, the Hubs table.
      "wizard-done-record",
      "box-peers",
      // P5-31: the stick read while the box is asked and after no answer (P5-28), the radio
      // page's line for held messages (P5-30), the refused list with its hub and its retries.
      "wizard-stick-reading",
      "wizard-stick-no-answer",
      "radio-held",
      "sync-rejected",
      "sync-rejected-end",
      // P5-35: the text said before the wifi goes, and the last step waiting for the TXT record
      // and opened again by a reload ("wizard-done-record" with the record, "wizard-done" in
      // operation with the link to the box's own name).
      "wizard-apply",
      "wizard-done-waiting",
      "wizard-done-resumed",
    ];
    const script = readFileSync(join(srcDir, "..", "scripts", "screenshots.mjs"), "utf8");
    const screens = join(srcDir, "..", "..", "docs", "screens");
    const files = readdirSync(screens);
    for (const name of captures) {
      expect(script, name).toMatch(new RegExp(`Shot\\("${name}"|shot\\("${name}"`));
      for (const size of ["1280x720", "1440x900"]) {
        expect(files, `${name}-${size}.png`).toContain(`${name}-${size}.png`);
      }
    }
    expect(files.filter((file) => file.startsWith("label-"))).toEqual([]);
    expect(files).toContain("cards-A6.pdf");
  });

  it("docs/screens holds what the script writes and nothing else, every capture of it committed (P5-25)", () => {
    const script = readFileSync(join(srcDir, "..", "scripts", "screenshots.mjs"), "utf8");
    const names = new Set(
      [...script.matchAll(/\b(?:shot|cardShot|pdf|paper)\("([a-z0-9-]+)"/g)].map(
        (match) => match[1] ?? "",
      ),
    );
    expect(names.size).toBeGreaterThan(40);
    const files = readdirSync(join(srcDir, "..", "..", "docs", "screens")).filter((file) =>
      /\.(png|pdf)$/.test(file),
    );
    const nameOf = (file: string) =>
      /^(.+)-(\d+x\d+\.png|A4\.pdf|A4\.png|A6\.pdf)$/.exec(file)?.[1] ?? file;
    // A file no capture of the script writes is left over from an earlier run.
    expect(files.filter((file) => !names.has(nameOf(file)))).toEqual([]);
    // A capture the script writes is committed.
    const committed = new Set(files.map(nameOf));
    expect([...names].filter((name) => !committed.has(name))).toEqual([]);
  });

  it("the transition sheet is gone (P2-05) and the alias block with it", () => {
    expect(existsSync(join(srcDir, "styles/transition.css"))).toBe(false);
    expect(read("app.css")).not.toContain("transition.css");
    const tokens = read("styles/tokens.css").replace(/\/\*[\s\S]*?\*\//g, "");
    expect(tokens).not.toMatch(/--muted:|--line:|--error:/);
    expect(tokens).not.toMatch(/--light:|--surface-in:|--surface-given-up:|--dot-/);
    const base = read("styles/base.css");
    expect(base).toMatch(/^main \{\s*max-width: 90rem;/m);
    const app = read("App.svelte");
    expect(app).toContain("<main>");
    expect(app).not.toContain("class:wide");
  });
});
