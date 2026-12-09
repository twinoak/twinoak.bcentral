// The box portal's actions (P4-10) against a box hub in memory in operational mode, as an admin
// device: the status read and kept, the configuration saved and applied, the devices listed and
// revoked, the passwords changed, the reboot and the factory reset with the presence rule, the
// pairing, the probe of another hub, and every refusal as a BoxActionError with the hub's code.

import { describe, expect, it } from "vitest";
import { boxRig } from "../test-support/boxRig.ts";
import { ADMIN_PASSWORD, DEFAULT_ASSOCIATION, SETUP_PASSWORD } from "../test-support/fakeHub.ts";
import { BOX, BOX_ID, NET, NET_ID } from "../test-support/syncRig.ts";
import { BoxActionError, createBoxPortal, translateBoxError } from "./box.svelte.ts";
import { pairingAdvice } from "./boxTypes.ts";
import { HubRequestError, HubUnreachableError } from "./hubClient.ts";

const config = {
  association: { name: "Grundejerforeningen Vestre Fælled", boxName: "gvf" },
  wifi: { ssid: "BCentral-GVF", passphrase: "korrekt-hest-batteri-7" },
  uplink: { kind: "wifi" as const, wifi: { ssid: "Hjemmenet", passphrase: "sommerhus2026" } },
  certificate: { provider: "desec" as const, token: "test-desec-token-not-real-0001" },
  timezone: "Europe/Copenhagen",
  ssh: { enabled: false },
};

describe("the box portal", () => {
  it("an admin enrolled with the admin password reads the status, saves and applies the configuration", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box } = rig;
    await auth.start();
    expect(auth.phase()).toBe("enrol");
    expect(await auth.enrolWithAdminPassword("wrong-password", "Admin laptop")).toBe(false);
    expect(auth.reason()).toBe("bad_password");
    expect(await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop")).toBe(true);
    expect(auth.phase()).toBe("loggedIn");
    expect(box.auditKinds).toContain("enrolled:admin");
    expect([...box.devices.values()][0]?.role).toBe("admin");

    expect(portal.status()).toBeNull();
    box.boxStatus = {
      mode: "operational",
      at: "2026-12-05T10:00:00Z",
      presence: { open: false, until: null },
      cert: { name: "gvf.box.bcentral.dk", daysLeft: 89 },
    };
    const status = await portal.refreshStatus();
    expect(status?.cert?.daysLeft).toBe(89);
    expect(portal.status()).toBe(status);
    expect(portal.revision()).toBe(1);
    // A `box` event applies without a request.
    portal.applyStatus({ ...status!, at: "2026-12-05T10:00:10Z" });
    expect(portal.status()?.at).toBe("2026-12-05T10:00:10Z");
    expect(portal.revision()).toBe(2);

    expect(await portal.getConfig()).toBeNull();
    const saved = await portal.putConfig(config);
    expect(saved.certificate).toEqual({ provider: "desec" });
    expect(box.boxConfig?.["certificate"]).toEqual({
      provider: "desec",
      token: "test-desec-token-not-real-0001",
    });
    const read = await portal.getConfig();
    expect(read?.wifi.passphrase).toBe("korrekt-hest-batteri-7");
    // A second save without the token keeps the stored one.
    await portal.putConfig({ ...config, certificate: { provider: "desec" } });
    expect(box.boxConfig?.["certificate"]).toEqual({
      provider: "desec",
      token: "test-desec-token-not-real-0001",
    });
    const result = await portal.apply();
    expect(result.items).toHaveLength(8);
    expect(result.items.find((item) => item.item === "passwords")?.result).toBe("unchanged");
    // The hub's refusal of a value keeps its code and the pointer.
    const refused = await portal
      .putConfig({
        ...config,
        wifi: { ssid: "BCentral#GVF", passphrase: "korrekt-hest-batteri-7" },
      })
      .catch((error: unknown) => error);
    expect(refused).toBeInstanceOf(BoxActionError);
    expect((refused as BoxActionError).code).toBe("invalid_field");
    expect((refused as BoxActionError).details["pointer"]).toBe("/wifi/ssid");
    expect(await portal.version()).toMatchObject({ imageVersion: "0.5.0" });
    expect((await portal.identity()).domain).toBe("bcentral.dk");
    // The public presence route is a box in setup mode's only: here (operational) it is 404,
    // read as null (P4-18).
    expect(await portal.presence()).toBeNull();
  });

  it("reads the presence window without a session on a box in setup mode, and renews the certificate on an operational one (P4-18)", async () => {
    const setup = await boxRig();
    expect(await setup.portal.presence()).toEqual({ open: false, until: null });
    setup.box.pressButton();
    const open = await setup.portal.presence();
    expect(open?.open).toBe(true);
    expect(typeof open?.until).toBe("string");
    expect(setup.browser.jars.get(setup.box.origin)).toBeUndefined();
    // Renewing in setup mode is 503 setup_mode (the wizard's apply issues the first certificate).
    await setup.auth.start();
    await setup.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    const tooEarly = await setup.portal.renewCertificate().catch((error: unknown) => error);
    expect((tooEarly as BoxActionError).code).toBe("setup_mode");
    expect((tooEarly as BoxActionError).status).toBe(503);

    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    // Nothing saved: 404.
    const nothing = await portal.renewCertificate().catch((error: unknown) => error);
    expect((nothing as BoxActionError).code).toBe("not_found");
    await portal.putConfig(config);
    box.boxStatus = {
      mode: "operational",
      at: "2026-12-06T10:00:00Z",
      presence: { open: false, until: null },
      cert: { name: "gvf.box.bcentral.dk", daysLeft: 12, lastRenewalResult: "ok" },
    };
    const cert = await portal.renewCertificate();
    expect(cert).toEqual({ name: "gvf.box.bcentral.dk", daysLeft: 12, lastRenewalResult: "ok" });
    expect(box.renewCalls).toBe(1);
    box.renewRunning = true;
    const running = await portal.renewCertificate().catch((error: unknown) => error);
    expect((running as BoxActionError).code).toBe("renewal_running");
    expect((running as BoxActionError).status).toBe(409);
  });

  it("reads the box's releases, asks for a check and installs one, with the typed sentence while an operation is open (P5-11)", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    // Nothing published yet: null, not an error.
    expect(await portal.updates()).toBeNull();
    const release = (version: string, state: string, reason: string | null = null) => ({
      tag: `v${version}`,
      version,
      prerelease: false,
      state,
      reasonCode: reason === null ? null : "schema_older",
      reason,
    });
    box.boxUpdates = {
      running: { version: "1.4.0", slot: "a" },
      repository: "twinoak/twinoak.bcentral",
      checkedAt: "2026-12-05T10:00:00Z",
      checkError: null,
      releases: [
        release("1.5.0", "newer"),
        release("1.4.0", "installed"),
        release("1.2.0", "cannot_install", "An older version does not open newer data."),
      ],
      last: null,
    };
    const list = await portal.updates();
    expect(list?.operationOpen).toBe(false);
    expect(list?.releases.map((item) => item.tag)).toEqual(["v1.5.0", "v1.4.0", "v1.2.0"]);

    // No uplink: the refusal keeps its code (a 503 the hub itself answered, not a hub away).
    box.boxStatus = {
      mode: "operational",
      at: "2026-12-05T10:00:00Z",
      presence: { open: false, until: null },
      uplink: { kind: "wifi", up: false },
    };
    const offline = await portal.checkUpdates().catch((error: unknown) => error);
    expect((offline as BoxActionError).code).toBe("no_uplink");
    expect((offline as BoxActionError).status).toBe(503);
    box.boxStatus = { ...box.boxStatus, uplink: { kind: "wifi", up: true } };
    await portal.checkUpdates();
    expect(box.updateChecks).toBe(1);

    const same = await portal.installUpdate("v1.4.0", null).catch((error: unknown) => error);
    expect((same as BoxActionError).code).toBe("cannot_install");
    const tooOld = await portal.installUpdate("v1.2.0", null).catch((error: unknown) => error);
    expect((tooOld as BoxActionError).message).toContain("does not open newer data");
    const unknown = await portal.installUpdate("v9.9.9", null).catch((error: unknown) => error);
    expect((unknown as BoxActionError).status).toBe(404);

    await portal.installUpdate("v1.5.0", null);
    expect(box.updateInstalls).toEqual([{ tag: "v1.5.0", confirmed: false }]);

    box.operationOpen = true;
    expect((await portal.updates())?.operationOpen).toBe(true);
    const open = await portal.installUpdate("v1.5.0", null).catch((error: unknown) => error);
    expect((open as BoxActionError).code).toBe("operation_open");
    const wrong = await portal.installUpdate("v1.5.0", "ja").catch((error: unknown) => error);
    expect((wrong as BoxActionError).code).toBe("operation_open");
    await portal.installUpdate("v1.5.0", "Indsatsen er åben — opdatér alligevel");
    expect(box.updateInstalls).toHaveLength(2);
    expect(box.updateInstalls[1]?.confirmed).toBe(true);

    box.boxStatus = {
      ...box.boxStatus,
      update: { state: "writing", tag: "v1.5.0", progress: null },
    };
    const running = await portal.installUpdate("v1.5.0", null).catch((error: unknown) => error);
    expect((running as BoxActionError).code).toBe("update_running");
  });

  it("reads the stick and its copies, adopts and forgets a stick, asks for a copy; no takeover on a running box (P5-12)", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    // The agent has published nothing yet: null, not an error.
    expect(await portal.backups()).toBeNull();
    box.boxBackups = {
      recipient: null,
      known: false,
      stick: {
        state: "new",
        reason: null,
        label: "BACKUP",
        filesystem: "exfat",
        sizeBytes: 32_000_000_000,
        freeBytes: 31_000_000_000,
        boxName: null,
        adoptedAt: null,
      },
      copies: [],
      last: null,
      newestGoodAt: null,
      nextCheckAt: null,
      running: false,
      keep: { hours: 48, days: 30, weeks: 52, beforeUpdateDays: 90 },
    };
    expect((await portal.backups())?.stick?.state).toBe("new");
    // No backup key, and no stick the box uses: each refusal keeps its code.
    const noKey = await portal.backUpNow().catch((error: unknown) => error);
    expect((noKey as BoxActionError).code).toBe("no_backup_key");
    box.boxBackups = { ...box.boxBackups, recipient: `age1${"q".repeat(58)}` };
    const noStick = await portal.backUpNow().catch((error: unknown) => error);
    expect((noStick as BoxActionError).code).toBe("no_stick");
    expect((noStick as BoxActionError).status).toBe(409);

    const adopted = await portal.setBackupStick("use");
    expect(adopted.known).toBe(true);
    expect(adopted.stick?.state).toBe("adopted");
    const again = await portal.setBackupStick("use").catch((error: unknown) => error);
    expect((again as BoxActionError).code).toBe("stick_refused");
    await portal.backUpNow();
    expect(box.backupNows).toBe(1);
    const forgotten = await portal.setBackupStick("forget");
    expect(forgotten.known).toBe(false);
    expect(box.stickActions).toEqual(["use", "use", "forget"]);

    // A restore into a running box is not offered: the route is not there.
    expect(await portal.takeoverOffer()).toBeNull();
    const refused = await portal
      .takeOver("20261208T181500Z-activity", "gvf", "AAAA")
      .catch((error: unknown) => error);
    expect((refused as BoxActionError).status).toBe(404);
    expect(box.takeovers).toHaveLength(0);
  });

  it("lists and revokes devices, changes a password, reboots, and factory-resets only with the button", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    box.mintInvitation("483920", new Date(rig.now() + 300_000).toISOString());
    // A second device, let in by a code (the fake enrols it as staff); the one cookie jar is
    // the admin's again afterwards.
    const adminCookie = rig.browser.jars.get(box.origin);
    const other = await rig.client(box.origin).post("/auth/enroll", {
      code: "483920",
      deviceName: "Bo's iPad",
      publicKey: { kty: "EC", crv: "P-256", x: "a".repeat(43), y: "b".repeat(43) },
    });
    const otherId = (other as { deviceId: string }).deviceId;
    rig.browser.jars.set(box.origin, adminCookie ?? "");
    const devices = await portal.listDevices();
    expect(devices.map((device) => device.name)).toEqual(["Admin laptop", "Bo's iPad"]);
    expect(devices[0]?.enrolledBy.kind).toBe("admin");
    expect(devices[1]?.role).toBe("staff");
    const revoked = await portal.revokeDevice(otherId);
    expect(revoked.revoked).toBe(true);
    expect(box.devices.get(otherId)?.revoked).toBe(true);
    expect(portal.listRevision()).toBe(0);
    portal.noteListChange();
    expect(portal.listRevision()).toBe(1);

    await portal.changePassword("staff", "not-real-ny-kaffe-lygte-9");
    expect(box.passwordChanges).toEqual([
      { role: "staff", newPassword: "not-real-ny-kaffe-lygte-9" },
    ]);
    const short = await portal.changePassword("admin", "short").catch((error: unknown) => error);
    expect((short as BoxActionError).code).toBe("invalid_body");

    await portal.reboot();
    expect(box.rebootFlag).toBe(true);
    const closed = await portal.factoryReset("factory reset").catch((error: unknown) => error);
    expect((closed as BoxActionError).code).toBe("presence_required");
    expect(box.factoryResetFlag).toBe(false);
    box.pressButton();
    const wrong = await portal.factoryReset("reset").catch((error: unknown) => error);
    expect((wrong as BoxActionError).code).toBe("invalid_body");
    await portal.factoryReset("factory reset");
    expect(box.factoryResetFlag).toBe(true);
    expect(box.auditKinds).toContain("factory_reset");
  });

  it("pairs with the internet hub, lists the peers, asks for a round when the uplink is up, and probes another hub", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box, net } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    expect(portal.peers()).toBeNull();
    expect(await portal.listPeers()).toEqual([]);
    expect(portal.peers()).toEqual([]);
    const unreachable = await portal
      .pair("https://nowhere.example", "ABCDEFGHIJKLMNOP")
      .catch((error: unknown) => error);
    expect((unreachable as BoxActionError).code).toBe("peer_unreachable");
    net.pairingCodes.add("ABCDEFGHIJKLMNOP");
    const peer = await portal.pair(NET, "ABCDEFGHIJKLMNOP");
    expect(peer.name).toBe("hub");
    expect((await portal.listPeers()).map((row) => row.url)).toEqual([NET]);
    // The round runs only while the box's uplink is up (P4-12): 409 uplink_down before.
    const down = await portal.syncPeerNow(peer.id).catch((error: unknown) => error);
    expect((down as BoxActionError).code).toBe("uplink_down");
    expect((down as BoxActionError).status).toBe(409);
    box.boxStatus = {
      mode: "operational",
      at: "2026-12-06T10:00:00Z",
      presence: { open: false, until: null },
      uplink: { kind: "ethernet", up: true },
    };
    const started = await portal.syncPeerNow(peer.id);
    expect(started.syncing).toBe(true);
    // The status carries the peers, and a `peer` event replaces the row by id.
    await portal.refreshStatus();
    expect(portal.peers()?.map((row) => row.syncing)).toEqual([true]);
    portal.applyPeer({
      ...peer,
      syncing: false,
      lastSuccessAt: "2026-12-06T10:01:00Z",
      lastAttempt: { at: "2026-12-06T10:01:00Z", ok: true, pulled: 3, pushed: 1, error: null },
    });
    expect(portal.peers()).toHaveLength(1);
    expect(portal.peers()?.[0]?.lastSuccessAt).toBe("2026-12-06T10:01:00Z");
    expect(portal.peers()?.[0]?.syncing).toBe(false);
    portal.reset();
    expect(portal.peers()).toBeNull();
    expect(await portal.probe(NET)).toBe(true);
    net.reachable = false;
    expect(await portal.probe(NET)).toBe(false);
    // A hub that is away is `offline`; a staff device is refused the admin's routes.
    box.reachable = false;
    const offline = await portal.listDevices().catch((error: unknown) => error);
    expect((offline as BoxActionError).code).toBe("offline");
  });

  it("the pairing card's two states (P5-15): a box without a journal will join the internet hub's association and does, a box with one cannot and keeps its id and the code", async () => {
    const theirs = "01JEJ00000000000000000GVF2";
    // The same id on both: the card says nothing.
    const same = await boxRig({ mode: "operational" });
    await same.auth.start();
    await same.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    const equal = await same.portal.previewPairing(NET);
    expect(equal).toMatchObject({ ours: DEFAULT_ASSOCIATION, theirs: DEFAULT_ASSOCIATION });
    expect(pairingAdvice(equal)).toBe("same");
    same.net.pairingCodes.add("ABCDEFGHIJKLMNOP");
    expect((await same.portal.pair(NET, "ABCDEFGHIJKLMNOP")).associationAdopted).toBe(false);
    expect((await same.portal.previewPairing(NET)).alreadyPaired).toBe(true);

    // A fresh box: the internet hub minted another id at its first start.
    const fresh = await boxRig({ mode: "operational" });
    fresh.net.associationId = theirs;
    await fresh.auth.start();
    await fresh.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    expect(fresh.auth.me(BOX)?.associationId).toBe(DEFAULT_ASSOCIATION);
    const unreachable = await fresh.portal
      .previewPairing("https://nowhere.example")
      .catch((error: unknown) => error);
    expect((unreachable as BoxActionError).code).toBe("peer_unreachable");
    const willJoin = await fresh.portal.previewPairing(NET);
    expect(willJoin).toEqual({
      hubId: NET_ID,
      name: "hub",
      role: "internet",
      ours: DEFAULT_ASSOCIATION,
      theirs,
      adoptable: true,
      alreadyPaired: false,
    });
    expect(pairingAdvice(willJoin)).toBe("willJoin");
    // The preview changed nothing.
    expect(fresh.box.associationId).toBe(DEFAULT_ASSOCIATION);
    fresh.box.mintInvitation("483920", "2026-12-05T10:05:00Z");
    fresh.net.pairingCodes.add("ABCDEFGHIJKLMNOP");
    const peer = await fresh.portal.pair(NET, "ABCDEFGHIJKLMNOP");
    expect(peer.associationAdopted).toBe(true);
    expect(fresh.box.associationId).toBe(theirs);
    expect(fresh.box.auditKinds).toContain("association_adopted");
    expect(fresh.box.invitations.size).toBe(0);
    // The association's own data went to the internet hub right after (POST /sync/association).
    expect(fresh.net.requestsTo("/sync/association")).toHaveLength(1);
    expect(fresh.net.associationPushes).toHaveLength(1);
    // The admin's device kept its session, and now reads the id the box took.
    expect(await fresh.auth.ensureSession(BOX)).toBe("ok");
    expect(fresh.auth.me(BOX)?.associationId).toBe(theirs);
    expect(fresh.auth.me(BOX)?.deviceId).toBe(fresh.deviceId());
    // A staff or admin session is never let into the hubs' own route.
    const refusedRoute = await fresh
      .client(BOX)
      .post("/sync/association", fresh.box.associationData)
      .catch((error: unknown) => error);
    expect((refusedRoute as HubRequestError).code).toBe("hub_role_required");

    // A box that has been used: one register row is a journal.
    const used = await boxRig({ mode: "operational" });
    used.net.associationId = theirs;
    await used.auth.start();
    await used.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    used.box.holdRegister(
      {
        id: "01JB8ZK3QX9V2M4N6P8R0T2W50",
        label: "Hans",
        publicKey: "a".repeat(64),
        origin: "issued",
        createdAt: "2026-12-05T09:00:00Z",
        createdOnDevice: BOX_ID,
        updatedAt: "2026-12-05T09:00:00Z",
      },
      false,
    );
    const cannot = await used.portal.previewPairing(NET);
    expect(cannot.adoptable).toBe(false);
    expect(pairingAdvice(cannot)).toBe("cannot");
    used.net.pairingCodes.add("ABCDEFGHIJKLMNOP");
    const refused = await used.portal
      .pair(NET, "ABCDEFGHIJKLMNOP")
      .catch((error: unknown) => error);
    expect(refused).toBeInstanceOf(BoxActionError);
    expect((refused as BoxActionError).code).toBe("association_mismatch");
    expect((refused as BoxActionError).status).toBe(409);
    expect((refused as BoxActionError).details).toEqual({
      reason: "box_not_empty",
      ours: DEFAULT_ASSOCIATION,
      theirs,
      adoptable: false,
    });
    expect(used.box.associationId).toBe(DEFAULT_ASSOCIATION);
    expect(used.net.pairingCodes.has("ABCDEFGHIJKLMNOP")).toBe(true);
    expect(used.box.peerRows).toHaveLength(0);
    // The preview is the admin's, and not served in setup mode (the wizard's box has no journal).
    const setup = await boxRig();
    setup.box.pressButton();
    await setup.auth.setupLogin(SETUP_PASSWORD);
    const early = await setup.portal.previewPairing(NET).catch((error: unknown) => error);
    expect((early as BoxActionError).code).toBe("setup_mode");
  });

  it("verifies the journal on the box (P4-16): every signed entry passes, an unsigned or tampered one is named", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, portal, box, store } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const note = await store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "signeret",
    });
    expect(note.signature).toBeDefined();
    const pushed = (await rig.client(box.origin).post("/sync/entries", {
      format: "bcentral-journal",
      version: 1,
      deviceId: rig.deviceId(),
      exportedAt: "2026-12-05T10:00:00Z",
      incidents: [incident],
      register: [],
      entries: [note],
    })) as { accepted: number; rejected: unknown[] };
    expect(pushed.accepted).toBe(2);
    expect(pushed.rejected).toEqual([]);

    // The box has kept no report yet (P5-10): the page shows the button alone.
    expect(await portal.lastVerification()).toBeNull();
    const ok = await portal.verifyJournal();
    expect(box.requestsTo("/box/verify-journal").map((request) => request.method)).toEqual([
      "GET",
      "POST",
    ]);
    expect(ok.ok).toBe(true);
    expect(ok).toMatchObject({
      entries: 1,
      verified: 1,
      failed: 0,
      unsigned: 0,
      unknownDevices: 0,
      signedByRevoked: 0,
    });
    expect(ok.devices).toEqual([
      {
        deviceId: rig.deviceId(),
        name: "Admin laptop",
        role: "admin",
        known: true,
        revoked: false,
        entries: 1,
        verified: 1,
        failed: 0,
        unsigned: 0,
        maxSeq: 1,
      },
    ]);
    // An unsigned entry and a tampered copy that got into the hub's store are named, never shown.
    box.hold(
      {
        ...note,
        id: "01JEJ0000000000000000UNS1G",
        deviceSeq: 2,
        signature: undefined,
      } as typeof note,
      false,
    );
    box.hold({ ...note, id: "01JEJ0000000000000000TAMP3", deviceSeq: 4, text: "rettet" }, false);
    // The kept report is the last check's, with its time: reading it runs nothing.
    expect(await portal.lastVerification()).toEqual(ok);
    const failed = await portal.verifyJournal();
    expect(await portal.lastVerification()).toEqual(failed);
    expect(failed.ok).toBe(false);
    expect(failed).toMatchObject({ entries: 3, verified: 1, failed: 1, unsigned: 1 });
    expect(failed.failures.map((f) => [f.id, f.reason])).toEqual([
      ["01JEJ0000000000000000UNS1G", "unsigned"],
      ["01JEJ0000000000000000TAMP3", "bad_signature"],
    ]);
    expect(failed.gaps).toEqual([{ deviceId: rig.deviceId(), afterSeq: 2, beforeSeq: 4 }]);
    expect(JSON.stringify(failed)).not.toContain("rettet");
    // Elsewhere the refusal keeps the hub's code: on the internet hub, where this browser has
    // no session, the guard answers first (as on the hub: session, then not_a_box).
    const elsewhere = await createBoxPortal({ client: () => rig.client(NET), now: rig.now })
      .verifyJournal()
      .catch((error: unknown) => error);
    expect((elsewhere as BoxActionError).code).toBe("session_required");
    expect((elsewhere as BoxActionError).status).toBe(401);
  });

  it("a previous key signs new entries until its validUntil, verifies for ever, and a since-revoked device's entries are counted (P5-10)", async () => {
    const rig = await boxRig({ mode: "operational" });
    const { auth, box, store } = rig;
    await auth.start();
    await auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop");
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const write = async (text: string) =>
      await store.appendEntry({ incidentId: incident.id, operator: "Thomas", type: "note", text });
    const push = async (entry: Awaited<ReturnType<typeof write>>) =>
      (await rig.client(box.origin).post("/sync/entries", {
        format: "bcentral-journal",
        version: 1,
        deviceId: rig.deviceId(),
        exportedAt: "2026-12-05T10:00:00Z",
        incidents: [incident],
        register: [],
        entries: [entry],
      })) as { accepted: number; rejected: { id: string; reason: string }[] };
    // The hub's row moves to another key (a re-enrolment elsewhere); this store still signs
    // with the one that is now a previous key.
    const device = box.devices.get(rig.deviceId())!;
    const replaced = device.publicKey;
    device.publicKey = { kty: "EC", crv: "P-256", x: "n".repeat(43), y: "k".repeat(43) };
    device.previousKeys = [{ ...replaced, validUntil: new Date(rig.now()).toISOString() }];
    // At validUntil itself the entry is still taken.
    const inTime = await write("inden for de syv dage");
    expect((await push(inTime)).rejected).toEqual([]);
    expect(box.entries.has(inTime.id)).toBe(true);
    // A millisecond past it the same key is refused by name, and the entry is not held.
    device.previousKeys = [{ ...replaced, validUntil: new Date(rig.now() - 1).toISOString() }];
    const late = await write("efter de syv dage");
    expect((await push(late)).rejected).toEqual([
      { id: late.id, kind: "entry", reason: "key_rotated" },
    ]);
    expect(box.entries.has(late.id)).toBe(false);
    // The verifier does not read validUntil: what the old key signed verifies for ever.
    const report = await box.verifyJournal();
    expect(report).toMatchObject({ ok: true, entries: 1, verified: 1, signedByRevoked: 0 });
    // The device is revoked afterwards: its entries stay valid and are counted on their own.
    device.revoked = true;
    const after = await box.verifyJournal();
    expect(after).toMatchObject({ ok: true, entries: 1, verified: 1, signedByRevoked: 1 });
    expect(after.devices[0]?.revoked).toBe(true);
  });

  it("translates the two client errors and anything else into one error with a code", () => {
    expect(
      translateBoxError(new HubRequestError(409, { code: "apply_running", message: "x" })).code,
    ).toBe("apply_running");
    expect(
      translateBoxError(new HubRequestError(409, { code: "apply_running", message: "x" })).status,
    ).toBe(409);
    expect(translateBoxError(new HubUnreachableError("gone")).code).toBe("offline");
    expect(translateBoxError(new Error("odd")).code).toBe("other");
    expect(translateBoxError(new Error("odd")).message).toBe("odd");
    const own = new BoxActionError("uplink_down", "x");
    expect(translateBoxError(own)).toBe(own);
  });
});
