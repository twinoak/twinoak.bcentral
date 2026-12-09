// The box portal's screens on the design language (P4-10): the wizard, Settings → Box, the box
// status page, the label page and their components lay out and nothing else, every control is on
// the components, the wizard's five steps are one card with the step chips and the machine in
// lib/wizard.svelte.ts, the status page draws its blocks from lib/boxStatus.ts and its sparkline
// in the sheet's class, the label is a `.doc` in the A6 class with a blank per unknown secret, the
// enrol card carries the admin bootstrap, the bar's cluster has the two box chips, the stream
// hands the `box` event on, and both catalogs carry every box key.

import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

const srcDir = fileURLToPath(new URL(".", import.meta.url));

const FILES = [
  "pages/PortalPage.svelte",
  "pages/BoxPage.svelte",
  "pages/BoxStatusPage.svelte",
  "pages/PrintLabelPage.svelte",
  "components/DevicesCard.svelte",
  "components/ApplyProgress.svelte",
  "components/KitLabel.svelte",
];

function read(file: string): string {
  return readFileSync(join(srcDir, file), "utf8");
}

function styleBlock(text: string): string {
  return [...text.matchAll(/<style[^>]*>([\s\S]*?)<\/style>/g)]
    .map((match) => match[1] ?? "")
    .join("\n");
}

function markup(text: string): string {
  return text
    .replace(/<script[^>]*>[\s\S]*?<\/script>/g, "")
    .replace(/<style[^>]*>[\s\S]*?<\/style>/, "");
}

const NOT_LAYOUT =
  /^\s*(color|background[\w-]*|border(-[\w-]+)?-color|border|box-shadow|outline|font-size|font-weight|opacity)\s*:/m;

describe("the box portal's screens (P4-10)", () => {
  it("lay out and nothing else, on the components", () => {
    for (const file of FILES) {
      const text = read(file);
      expect(styleBlock(text), file).not.toMatch(NOT_LAYOUT);
      expect(styleBlock(text), file).not.toMatch(/#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(/i);
      for (const match of markup(text).matchAll(/<button\b[^>]*>/g)) {
        expect(match[0], `${file}: ${match[0]}`).toMatch(/class="[^"]*\b(btn|chip|tab)\b/);
      }
      for (const match of markup(text).matchAll(/<table\b[^>]*>/g)) {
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
    expect(page).toContain("setKitLabel(wizard.label())");
    expect(page).toContain("data-wifi-scan");
    // The welcome step: the password field opens with the button (the public presence poll).
    expect(page).toContain("disabled={!wizard.canLogin()}");
    expect(page).toContain('data-presence="open"');
    expect(page).toContain('data-presence="closed"');
    expect(page).toContain('t("box.wizard.welcome.pressed")');
    // No placeholder of P4-06 is left.
    expect(page).not.toContain("portal.pending");
    const machine = read("lib/wizard.svelte.ts");
    expect(machine).toMatch(
      /export const WIZARD_STEPS: readonly WizardStep\[\] = \[\s*"welcome",\s*"association",\s*"wifi",\s*"uplink",\s*"passwords",?\s*\];/,
    );
    expect(machine).toContain("presence = await deps.box.presence()");
    expect(machine).not.toMatch(/enrolAsSetup|enrolSkipped|canEnrol|deviceName/);
    expect(machine).toContain("deps.box.putConfig(toBoxConfig(drafts))");
    expect(machine).toContain("deps.box.apply()");
    expect(machine).toContain("deps.box.pair(pairing.url, pairing.code)");
    expect(machine).not.toMatch(/new Promise|Promise\.all/);
    const progress = read("components/ApplyProgress.svelte");
    expect(progress).toContain("{#each result.items as item (item.item)}");
    expect(progress).toContain("data-apply-result={item.result}");
    expect(progress).toContain("t(`box.apply.result.${item.result}`)");
  });

  it("the status page draws the eight blocks from lib/boxStatus.ts with Copy, Download and Test internet, the sparkline in the sheet", () => {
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
    expect(css).toMatch(/^\.doc-label \{\s*width: 105mm;\s*min-height: 148mm;/m);
    expect(css.slice(css.lastIndexOf("@media print"))).toMatch(
      /\.doc-label \{[\s\S]*?border: 1px solid var\(--ink\)/,
    );
  });

  it("Settings → Box is the wizard's sections as cards with Apply each, the devices, the peers, reboot and the reset with the typed words and the button", () => {
    const page = read("pages/BoxPage.svelte");
    for (const card of ["association", "wifi", "uplink", "certificate", "system"]) {
      expect(page, card).toContain(`data-box-card="${card}"`);
      expect(page, card).toContain(`applyCard("${card}")`);
    }
    expect(page).toContain("boxPortal.putConfig(toBoxConfig(drafts))");
    expect(page).toContain("boxPortal.apply()");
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

  it("the label is a .doc in the A6 class with a blank per unknown secret, printed from the wizard and from Settings → Box", () => {
    const label = read("components/KitLabel.svelte");
    expect(label).toContain('<article class="doc doc-label" data-kit-label>');
    expect(label).toContain("{#each lines as line (line.key)}");
    expect(label).toContain('<span class="label-blank" data-label-blank={line.key}');
    expect(label).toContain("<code data-label-value={line.key}>{line.value}</code>");
    expect(label).toContain('t("box.label.onlineWithin", { days: ONLINE_WITHIN_DAYS })');
    const page = read("pages/PrintLabelPage.svelte");
    expect(page).toContain('class="toolbar controls no-print"');
    expect(page).toContain("window.print()");
    expect(page).toContain("<KitLabel {label} />");
    expect(read("App.svelte")).toContain('route() === "label"');
    expect(read("App.svelte")).toContain("<PrintLabelPage />");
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
    expect(en["box.label.onlineWithin"]).toContain("{days} days");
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
