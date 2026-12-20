// The box portal's screens on the design language (P4-10): the wizard, Settings → Box, the box
// status page, the cards page and their components lay out and nothing else, every control is on
// the components, the wizard's five steps are one card with the step chips and the machine in
// lib/wizard.svelte.ts, the status page draws its blocks from lib/boxStatus.ts and its sparkline
// in the sheet's class, the label is a `.doc` in the A6 class with a blank per unknown secret, the
// enrol card carries the admin bootstrap, the bar's cluster has the two box chips, the stream
// hands the `box` event on, and both catalogs carry every box key.

import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { svelteSource } from "./test-support/svelteSource.ts";

const srcDir = fileURLToPath(new URL(".", import.meta.url));

const FILES = [
  "pages/PortalPage.svelte",
  "pages/BoxPage.svelte",
  "pages/BoxStatusPage.svelte",
  "pages/PrintCardsPage.svelte",
  "components/DevicesCard.svelte",
  "components/ApplyProgress.svelte",
  "components/PrintedCard.svelte",
  "components/BackupsCard.svelte",
];

function read(file: string): string {
  return readFileSync(join(srcDir, file), "utf8");
}

const NOT_LAYOUT =
  /^\s*(color|background[\w-]*|border(-[\w-]+)?-color|border|box-shadow|outline|font-size|font-weight|opacity)\s*:/m;

describe("the box portal's screens (P4-10)", () => {
  it("lay out and nothing else, on the components", () => {
    for (const file of FILES) {
      const text = read(file);
      const source = svelteSource(text);
      expect(source.style, file).not.toMatch(NOT_LAYOUT);
      expect(source.style, file).not.toMatch(/#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(/i);
      for (const match of source.markup.matchAll(/<button\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).toMatch(/class="[^"]*\b(btn|chip|tab)\b/);
      }
      for (const match of source.markup.matchAll(/<table\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).toMatch(/class="table"/);
      }
      expect(text, file).not.toMatch(/new Promise|Promise\.all/);
    }
  });

  it("the wizard is one card with the five step chips, the machine's drafts bound to its fields, and the apply's progress", () => {
    const page = read("pages/PortalPage.svelte");
    expect(page).toContain('<section class="card wizard"');
    expect(page).toContain("{#each WIZARD_STEPS as name, index (name)}");
    expect(page).toContain('aria-current={state === "current" ? "step" : undefined}');
    for (const step of ["welcome", "association", "wifi", "uplink", "passwords"]) {
      expect(page, step).toContain(`step === "${step}"`);
    }
    expect(page).toContain("bind:value={drafts.associationName}");
    expect(page).toContain("bind:value={drafts.boxName}");
    expect(page).toContain("bind:group={drafts.uplinkKind}");
    expect(page).toContain("bind:group={drafts.certProvider}");
    expect(page).toContain("bind:value={pairing.code}");
    expect(page).toContain("wizard.generatePassphrase()");
    expect(page).toContain("wizard.generatePasswords()");
    expect(page).toContain('data-secret="passphrase"');
    expect(page).toContain(
      "<ApplyProgress phase={applyPhase} result={wizard.applyResult()} error={errorText} />",
    );
    expect(page).toMatch(
      /t\("box\.wizard\.done\.switching",\s*\{\s*ssid: drafts\.ssid,\s*url: wizard\.boxUrl\(\),?\s*\}\)/,
    );
    // The first-device rule (P4-18): the done screen's three steps, no enrolment anywhere.
    expect(page).toContain("data-first-device");
    expect(page).not.toContain("data-enrol-skipped");
    expect(page).toContain("data-done-cert={certState}");
    expect(page).toContain("setCards(wizard.cards())");
    // P5-12: the backup key beside the passwords, and the second way out of the first screen.
    expect(page).toContain('data-secret="backupKey"');
    expect(page).toContain("onclick={() => void takeover.open()}");
    expect(page).toContain('{:else if step === "takeover"}');
    expect(page).toContain("await takeover.submit(backupKeyText)");
    expect(page).toContain('backupKeyText = "";');
    expect(page).toContain("data-takeover-error={takeoverError.code}");
    expect(page).toContain("data-wifi-scan");
    // The welcome step: the password field opens with the button (the public presence poll).
    expect(page).toContain("disabled={!wizard.canLogin()}");
    expect(page).toContain('data-presence="open"');
    expect(page).toContain('data-presence="closed"');
    expect(page).toContain('t("box.wizard.welcome.pressed")');
    // No placeholder of P4-06 is left.
    expect(page).not.toContain("portal.pending");
    // P5-25: the last step shows the manual provider's TXT record from the status, each part
    // with a copy button that works on plain HTTP; a step outside the five has no number.
    expect(page).toContain("const record = $derived(wizard.pendingChallenge());");
    expect(page).toContain("data-done-record");
    expect(page).toContain('onclick={() => void copyRecord("name", record.name)}');
    expect(page).toContain('onclick={() => void copyRecord("value", record.value)}');
    expect(page).toMatch(/\{#if stepNumber !== null\}[\s\S]{0,200}data-wizard-step-of/);
    expect(read("lib/copyText.ts")).toContain('document.execCommand("copy")');
    expect(read("lib/wizard.svelte.ts")).toContain("status()?.cert?.pendingChallenge ?? null");
    const machine = read("lib/wizard.svelte.ts");
    expect(machine).toMatch(
      /export const WIZARD_STEPS: readonly WizardStep\[\] = \[\s*"welcome",\s*"association",\s*"wifi",\s*"uplink",\s*"passwords",?\s*\];/,
    );
    expect(machine).toContain("presence = await deps.box.presence()");
    expect(machine).not.toMatch(/enrolAsSetup|enrolSkipped|canEnrol|deviceName/);
    expect(machine).toContain(
      "deps.box.putConfig({ ...toBoxConfig(drafts), backups: { recipient: key.recipient } })",
    );
    // The key crosses the setup wifi encrypted to the box's one-time recipient, never as typed.
    expect(machine).toContain(
      "const encrypted = await backupKeys.encrypt(identity, takeoverOffer.recipient);",
    );
    expect(machine).toContain(
      "deps.box.takeOver(takeoverCopy.id, takeoverCopy.boxName, encrypted)",
    );
    expect(machine).not.toMatch(/takeOver\([^)]*identity/);
    expect(machine).toContain("deps.box.apply()");
    expect(machine).toContain("deps.box.pair(pairing.url, pairing.code)");
    expect(machine).not.toMatch(/new Promise|Promise\.all/);
    // P5-35: the text before the wifi goes, the last step opened again on load with Set up
    // again beside it, the operational sentence with the link to the box's own name.
    expect(page).toContain('t("box.wizard.apply.rejoin", { ssid: drafts.ssid })');
    expect(page).toContain("onclick={() => wizard.setUpAgain()}");
    expect(page).toContain("<a href={wizard.boxUrl()} data-wizard-open>{wizard.boxUrl()}</a>");
    expect(machine).toContain("await resume();");
    expect(machine).toContain('applyPhase = "reconnecting";');
    const progress = read("components/ApplyProgress.svelte");
    expect(progress).toContain("{#each result.items as item (item.item)}");
    expect(progress).toContain("data-apply-result={item.result}");
    expect(progress).toContain("t(`box.apply.result.${item.result}`)");
  });

  it("the status page draws the nine blocks from lib/boxStatus.ts with Copy, Download and Test internet, the sparkline in the sheet", () => {
    const page = read("pages/BoxStatusPage.svelte");
    expect(page).toContain("statusBlocks(status)");
    expect(page).toContain("{#each blocks as block (block.id)}");
    expect(page).toContain("data-status-block={block.id}");
    expect(page).toContain('t("box.status.notFitted")');
    expect(page).toContain("blockText(block)");
    expect(page).toContain("navigator.clipboard.writeText");
    expect(page).toContain("URL.createObjectURL(blob)");
    expect(page).toContain("boxPortal.probe(internetHub)");
    expect(page).toMatch(/<svg\s+class="sparkline"/);
    expect(page).toContain("sparklinePath(history, nowMs, SPARK_W, SPARK_H)");
    expect(page).toMatch(
      /powerHistory\(\s*untrack\(\(\) => history\),\s*current,\s*Date\.now\(\),?\s*\)/,
    );
    const css = read("styles/components.css");
    expect(css).toMatch(
      /^\.sparkline path \{[\s\S]*?stroke: currentColor;[\s\S]*?stroke-width: 2;/m,
    );
    expect(css).toMatch(/^\.doc-a6 \{\s*width: 105mm;\s*min-height: 148mm;/m);
    expect(css.slice(css.lastIndexOf("@media print"))).toMatch(
      /\.doc-a6 \{[\s\S]*?border: 1px solid var\(--ink\)/,
    );
  });

  // P5-38: walkthrough step 1a failed now and then because the pairing form was drawn while the
  // page was still reading the box's domain, and the prefill of the internet hub's address then
  // landed in a field that was being typed in ("https://hub.bcentral.dkhttps://…": no address,
  // so no advice and no pairing). The field is prefilled once and drawn after that.
  it("the pairing card's address is prefilled once, before the field is drawn, and its advice does not wait for the configuration", () => {
    const source = svelteSource(read("pages/BoxPage.svelte"));
    // The one place the page writes the address: the load, before the field exists.
    expect(source.script).toMatch(
      /if \(!pairReady\) \{\s*pairUrl = internetHubUrl\(domain\);\s*\}\s*(\/\/[^\n]*\s*)*pairReady = true;/,
    );
    expect(source.script.match(/^\s*pairUrl = /gm)).toHaveLength(1);
    // A load that failed draws the field too, empty, and a later load leaves it alone.
    expect(source.script).toMatch(/\} finally \{\s*pairReady = true;\s*\}/);
    expect(source.script.match(/pairReady = (true|false)/g)).toEqual([
      "pairReady = true",
      "pairReady = true",
    ]);
    // The form, and with it both fields, is inside the block.
    expect(source.markup).toMatch(/\{#if pairReady\}\s*<form\s+class="pair"/);
    const form = source.markup.slice(source.markup.indexOf("{#if pairReady}"));
    expect(form.indexOf('id="box-pair-url"')).toBeGreaterThan(-1);
    expect(source.markup.match(/id="box-pair-url"/g)).toHaveLength(1);
    // The advice asks the box as soon as an admin has typed an address: not after `loaded`.
    expect(source.script).toContain('if (!admin || url === "" || checkPairingUrl(url) !== null) {');
  });

  it("Settings → Box is the wizard's sections as cards with Apply each, the devices, the peers, reboot and the reset with the typed words and the button", () => {
    const page = read("pages/BoxPage.svelte");
    for (const card of ["association", "wifi", "uplink", "certificate", "system"]) {
      expect(page, card).toContain(`data-box-card="${card}"`);
      expect(page, card).toContain(`applyCard("${card}")`);
    }
    expect(page).toContain("boxPortal.putConfig(toBoxConfig(drafts))");
    expect(page).toContain("boxPortal.apply()");
    // The display's model and its QR switch on the system card (P5-13); the switch only with a display.
    expect(page).toContain('<select id="box-display-model" bind:value={drafts.displayModel}>');
    expect(page).toContain("{#each DISPLAY_MODELS as model (model)}");
    expect(page).toMatch(
      /\{#if drafts\.displayModel !== "none"\}[\s\S]{0,200}bind:checked=\{drafts\.displayShowWifiQr\}/,
    );
    // The manual provider's TXT record to publish, on the certificate card (P4-11).
    expect(page).toContain("{#if status.cert.pendingChallenge}");
    expect(page).toContain("<dd><code>{status.cert.pendingChallenge.value}</code></dd>");
    // "Renew now" (P4-18) on the same card.
    expect(page).toContain("boxPortal.renewCertificate()");
    expect(page).toContain("data-cert-renew");
    expect(page).toContain('t("box.cert.renewNow")');
    expect(page).toContain("<DevicesCard />");
    expect(page).toContain("boxPortal.pair(pairUrl, pairCode)");
    expect(page).toContain("boxPortal.syncPeerNow(peer.id)");
    // P5-25: the Hubs table fits its card below 1440 px, as the devices table does; the takeover
    // sentence names the box the copy is of once the agent has; no by-hand way out on the card.
    expect(page).toContain('<table class="table" data-peers-table>');
    expect(page).toMatch(/@media \(max-width: 89\.99rem\) \{\s*table\[data-peers-table\]/);
    // P5-28: named only when the name is not this box's own (lib/boxStatus.test.ts).
    expect(page).toContain("takeoverSentenceKey(takeover.previousBoxName, drafts.boxName)");
    expect(page).toContain('name: takeover.previousBoxName ?? ""');
    expect(page).toContain("boxPortal.reboot()");
    expect(page).toContain("boxPortal.factoryReset(resetConfirm)");
    // The reset's guard and the second press on "Renew now" (P5-03, lib/boxGuards.svelte.ts).
    expect(page).toContain("if (!canReset(Date.now()))");
    expect(page).toContain("disabled={busy || !canReset(nowMs)}");
    expect(page).toContain("await exportJournal()");
    expect(page).toContain("if (!renewalAllowed(daysLeft, renewAskedAt, pressedAt))");
    expect(page).toContain("bind:value={drafts.certEmail}");
    expect(read("pages/PortalPage.svelte")).toContain("bind:value={drafts.certEmail}");
    expect(read("components/DevicesCard.svelte")).toContain("device.sessions ??");
    expect(page).toContain('<input id="box-box-name" type="text" readonly');
    expect(page).toContain('hashFor("boxStatus")');
    const devices = read("components/DevicesCard.svelte");
    expect(devices).toContain("boxPortal.listDevices()");
    expect(devices).toContain("boxPortal.revokeDevice(device.deviceId)");
    expect(devices).toContain("boxPortal.changePassword(changing, newPassword)");
    expect(devices).toContain("generateSecret()");
    expect(devices).toContain("boxPortal.listRevision()");
  });

  it("the backups card shows the stick, the copies and the last run, and offers the three actions and a new key; no takeover on a running box (P5-12)", () => {
    const card = read("components/BackupsCard.svelte");
    expect(card).toContain("boxPortal.backups()");
    expect(card).toContain("boxPortal.backUpNow()");
    expect(card).toContain("boxPortal.setBackupStick(action)");
    for (const hook of [
      "data-backup-now",
      "data-backup-use",
      "data-backup-forget",
      "data-backup-new-key",
      "data-backup-stick={stick.state}",
      "data-backup-copy={copy.id}",
      "data-backup-last={list.last.result}",
    ]) {
      expect(card).toContain(hook);
    }
    // The box never writes to a stick it was not told to use: Use only for a new stick.
    expect(card).toContain('{#if stick !== null && stick.state === "new"}');
    expect(card).not.toContain("takeOver");
    expect(card).not.toContain("takeoverOffer");
    const page = read("pages/BoxPage.svelte");
    expect(page).toContain("<BackupsCard");
    // The new key's public half is saved over the configuration the box has; the private half
    // stays on the page for the admin card.
    expect(page).toContain("await boxPortal.putConfig({ ...config, backups });");
    expect(page).toContain("backupKey: madeBackupKey,");
    // An Apply of any card keeps the blocks no form edits.
    expect(read("lib/boxConfig.ts")).toContain("...drafts.kept,");
  });

  it("each of the two cards is a .doc in the A6 class with a blank per unknown secret, printed from the wizard and from Settings → Box", () => {
    const card = read("components/PrintedCard.svelte");
    expect(card).toContain('<article class="doc doc-a6" data-printed-card={kind}>');
    expect(card).toContain("{#each lines as line (line.key)}");
    expect(card).toContain('<span class="doc-blank" data-card-blank={line.key}');
    expect(card).toContain("<code data-card-value={line.key}>{line.value}</code>");
    expect(card).toContain("{#each CARD_RULES[kind] as rule, index (rule)}");
    expect(card).toContain("t(`box.cards.${kind}.${rule}`, { n: ONLINE_WITHIN_DAYS })");
    // Dated, and the backup key as a QR code on the admin card only.
    expect(card).toContain('t("box.cards.printedOn", { date: card.printedOn })');
    // The admin card's QR code is the backup key, the kit card's the staff wifi.
    expect(card).toContain('kind === "admin" ? card.backupKey : wifiQrText(card)');
    const page = read("pages/PrintCardsPage.svelte");
    expect(page).toContain('class="toolbar controls no-print"');
    expect(page).toContain("window.print()");
    expect(page).toContain('<PrintedCard kind="kit" {card} />');
    expect(page).toContain('<PrintedCard kind="admin" {card} />');
    // Each card on its own sheet: one goes into the kit, the other does not.
    expect(page).toContain("break-after: page;");
    expect(read("App.svelte")).toContain('route() === "cards"');
    expect(read("App.svelte")).toContain("<PrintCardsPage />");
    expect(read("App.svelte")).toContain("<BoxPage />");
    expect(read("App.svelte")).toContain("<BoxStatusPage />");
  });

  it("the enrol card offers the admin bootstrap, the cluster the two box chips, the stream the box event", () => {
    const enrol = read("components/EnrolCard.svelte");
    expect(enrol).toContain("auth.enrolWithAdminPassword(adminPassword, deviceName.trim())");
    expect(enrol).toContain("data-enrol-admin");
    expect(enrol).toContain('t("enrol.admin.toggle")');
    const auth = read("sync/auth.svelte.ts");
    expect(auth).toContain("enrolWithAdminPassword(adminPassword: string, deviceName: string)");
    expect(auth).toContain("setupLogin(setupPassword: string): Promise<Me>");
    // The setup session is no enrolment proof since P4-18.
    expect(auth).not.toContain("enrolAsSetup");
    const chips = read("components/StatusChips.svelte");
    expect(chips).toContain("uplink: boxStatus === null ? null : uplinkChip(boxStatus.uplink)");
    expect(chips).toContain("cert: boxStatus === null ? null : certChip(boxStatus.cert)");
    expect(chips).toContain('action.kind === "openBoxStatus"');
    const stream = read("sync/syncClient.svelte.ts");
    expect(stream).toContain('case "box":');
    expect(stream).toContain("deps.onBox?.(hub, data)");
    const index = read("sync/index.ts");
    expect(index).toContain("boxPortal.applyStatus(status)");
    expect(index).toContain("export function boxErrorText(error: unknown): string");
    const client = read("sync/hubClient.ts");
    expect(client).toContain("put(path: string, body: unknown): Promise<unknown>;");
    expect(client).toContain("delete(path: string): Promise<unknown>;");
  });

  it("both catalogs carry every box key; the Danish words of the task", () => {
    const en = JSON.parse(read("i18n/en.json")) as Record<string, string>;
    const da = JSON.parse(read("i18n/da.json")) as Record<string, string>;
    const boxKeys = Object.keys(en).filter((key) => key.startsWith("box."));
    expect(boxKeys.length).toBeGreaterThan(250);
    for (const key of boxKeys) {
      expect(da[key], key).toBeDefined();
    }
    expect(da["box.status.title"]).toBe("Boksens tilstand");
    expect(da["box.status.notFitted"]).toBe("ikke monteret");
    expect(da["box.wizard.apply"]).toBe("Anvend");
    expect(en["box.status.notFitted"]).toBe("not fitted");
    expect(en["box.cards.kit.onlineWithin.other"]).toContain("{n} days");
    expect(en["portal.pending"]).toBeUndefined();
    // P4-18: the wizard enrols nobody, the button is watched live, the certificate renews now.
    expect(en["box.wizard.done.enrolSkipped"]).toBeUndefined();
    expect(en["box.apply.phase.enrolling"]).toBeUndefined();
    expect(da["box.devices.column.vouchedBy"]).toBe("Lukket ind af");
    for (const key of [
      "enrol.admin.toggle",
      "enrol.admin.action",
      "settings.box.open",
      "popover.uplink.down",
      "popover.cert.danger",
      "box.wizard.welcome.pressed",
      "box.wizard.welcome.setupPasswordLocked",
      "box.wizard.done.firstDevice.enrol",
      "box.wizard.pairing.uplinkTimeout",
      "box.cert.renewNow",
      "box.error.renewal_running",
      "box.error.name_mismatch",
      // P5-11: the box's updates.
      "box.error.update_running",
      "box.error.operation_open",
      "box.error.cannot_install",
      "box.error.no_uplink",
      "box.updates.title",
      "box.updates.confirm.operationOpen",
      "box.updates.state.trial",
      "box.updates.reason.schema_older",
    ]) {
      expect(en[key], key).toBeDefined();
      expect(da[key], key).toBeDefined();
    }
  });
});
