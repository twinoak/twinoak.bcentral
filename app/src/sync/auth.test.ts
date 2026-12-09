// Getting in (P4-06): the enrol card's outcomes, the challenge-response login, the password
// asked once per hub, and the fallback hub that does not know the device — against hubs in
// memory that verify the signature for real.

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  ADMIN_PASSWORD,
  FakeHub,
  PREVIOUS_KEY_LIFETIME_MS,
  STAFF_PASSWORD,
} from "../test-support/fakeHub.ts";
import { BOX, CODE, NET, syncRig, type SyncRig } from "../test-support/syncRig.ts";
import type { HubRequestError } from "./hubClient.ts";

const START = Date.parse("2026-10-28T19:00:00Z");

describe("the login gate", () => {
  let rig: SyncRig;

  beforeEach(async () => {
    vi.useFakeTimers({
      toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval", "Date"],
    });
    vi.setSystemTime(START);
    rig = await syncRig();
  });

  afterEach(async () => {
    await rig.settle();
    rig.store.close();
    vi.useRealTimers();
  });

  it("a browser without a key sees the enrol card for its own hub", async () => {
    expect(await rig.auth.start()).toBe("enrol");
    expect(rig.auth.phase()).toBe("enrol");
    expect(rig.auth.hub()).toBe(BOX);
    expect(rig.auth.reason()).toBeNull();
    expect(rig.deviceId()).toBe("");
  });

  it("a wrong code says so; a used code is gone; a paused hub says when to try again", async () => {
    await rig.auth.start();
    expect(await rig.auth.enrol("000000", "Test")).toBe(false);
    expect(rig.auth.phase()).toBe("enrol");
    expect(rig.auth.reason()).toBe("bad_code");
    rig.box.mintInvitation(CODE, new Date(START + 300_000).toISOString());
    rig.box.invitations.get(CODE)!.used = true;
    expect(await rig.auth.enrol(CODE, "Test")).toBe(false);
    expect(rig.auth.reason()).toBe("code_gone");
    // The hub pauses invitations: the card shows the retry time.
    const handle = rig.box.handle.bind(rig.box);
    rig.box.handle = async (method, url, body, cookie) =>
      url.pathname === "/auth/enroll"
        ? {
            status: 429,
            body: {
              code: "invitations_paused",
              message: "paused",
              details: { retryAfterSeconds: 840 },
            },
          }
        : await handle(method, url, body, cookie);
    expect(await rig.auth.enrol("111111", "Test")).toBe(false);
    expect(rig.auth.reason()).toBe("paused");
    expect(rig.auth.retryAfterSeconds()).toBe(840);
    expect(rig.deviceId()).toBe("");
  });

  it("the right code enrols and logs in at once: the hub's device id, a session, the hub list cached", async () => {
    await rig.auth.start();
    await rig.enrol();
    expect(rig.auth.phase()).toBe("loggedIn");
    expect(rig.deviceId()).toMatch(/^[0-9A-HJKMNP-TV-Z]{26}$/);
    expect(rig.box.devices.has(rig.deviceId())).toBe(true);
    expect(rig.auth.me(BOX)?.authenticated).toBe(true);
    expect(rig.auth.announcedHubs().map((hub) => hub.url)).toEqual([BOX, NET]);
    expect(rig.auth.hasRadio(BOX)).toBe(true);
  });

  it("an enrolled browser whose session expired logs in by signature and is asked for the password once", async () => {
    await rig.auth.start();
    await rig.enrol();
    // The session is gone and the hub has forgotten it ever saw the device's password.
    rig.box.sessions.clear();
    rig.box.knownDevices.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("password");
    expect(rig.auth.phase()).toBe("password");
    expect(rig.auth.hub()).toBe(BOX);
    expect(await rig.auth.loginWithPassword("wrong-password")).toBe(false);
    expect(rig.auth.reason()).toBe("bad_password");
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    expect(rig.auth.phase()).toBe("loggedIn");
    // The next expiry needs no password: the hub knows the device now.
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("ok");
    expect(rig.box.requestsTo("/auth/login").length).toBeGreaterThanOrEqual(3);
  });

  it("a fallback hub that does not know the device shows the enrol card for that hub with the reason", async () => {
    await rig.auth.start();
    await rig.enrol();
    expect(await rig.auth.ensureSession(NET)).toBe("enrol");
    expect(rig.auth.phase()).toBe("enrol");
    expect(rig.auth.hub()).toBe(NET);
    expect(rig.auth.reason()).toBe("not_enrolled_here");
    // After a peer round the internet hub knows the device: the password once, then in.
    FakeHub.peerSync(rig.box, rig.net);
    expect(await rig.auth.ensureSession(NET)).toBe("password");
    expect(rig.auth.hub()).toBe(NET);
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    expect(rig.auth.me(NET)?.authenticated).toBe(true);
    expect(rig.auth.hasRadio(NET)).toBe(false);
  });

  it("no hub answers: an enrolled browser is offline on its cache, a new one waits for the box", async () => {
    rig.box.reachable = false;
    expect(await rig.auth.start()).toBe("unreachable");
    expect(rig.auth.phase()).toBe("enrol");
    expect(rig.auth.reason()).toBe("unreachable");
    rig.box.reachable = true;
    await rig.auth.start();
    await rig.enrol();
    rig.box.reachable = false;
    // A fresh start of the app with the box away.
    const again = await syncRig();
    again.box.reachable = false;
    again.box.enrolDevice(rig.box.devices.get(rig.deviceId())!);
    // The second rig's browser has no key of its own; the case is the state machine's: an
    // enrolled device id and no hub.
    expect(await rig.auth.ensureSession(BOX)).toBe("unreachable");
    expect(rig.auth.phase()).toBe("loggedIn");
    again.store.close();
  });

  it("a box in setup mode shows the portal and nothing else", async () => {
    rig.box.mode = "setup";
    expect(await rig.auth.start()).toBe("setup");
    expect(rig.auth.phase()).toBe("setup");
  });

  it("key rotation (P4-16): a browser that lost its key but kept its id re-enrols under the same id; an id the hub does not know is enrolled afresh", async () => {
    await rig.auth.start();
    await rig.enrol();
    const id = rig.deviceId();
    const oldKey = rig.box.devices.get(id)!.publicKey;
    // The key store is gone; the settings still say which device this is.
    await rig.store.deleteMeta("deviceKey");
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("enrol");
    // The code was minted for this device (P5-10: "for this device" on the voucher's card).
    rig.box.mintInvitation("555555", new Date(START + 300_000).toISOString(), id);
    expect(await rig.auth.enrol("555555", "Test browser (again)")).toBe(true);
    // The same id, a new key, the old one kept for the entries it signed — and good for new
    // entries for seven days more.
    expect(rig.deviceId()).toBe(id);
    // The same device: nothing to tell (P5-16) — as after the first enrolment.
    expect(rig.auth.newDevice()).toBeNull();
    const device = rig.box.devices.get(id)!;
    expect(device.publicKey).not.toEqual(oldKey);
    expect(device.previousKeys).toEqual([
      { ...oldKey, validUntil: new Date(START + PREVIOUS_KEY_LIFETIME_MS).toISOString() },
    ]);
    expect(rig.box.auditKinds).toContain("enrolled:invitation re-enrolled");
    const enrol = rig.box.requestsTo("/auth/enroll").at(-1)!.body as { deviceId?: string };
    expect(enrol.deviceId).toBe(id);
    expect(rig.auth.phase()).toBe("loggedIn");
    // Logging in with the new key works; the hub list is as before.
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("ok");

    // The hub does not know the id (a box that was reset): the claim is refused and the
    // browser enrols as a new device with the same code.
    await rig.store.deleteMeta("deviceKey");
    rig.box.sessions.clear();
    rig.box.devices.delete(id);
    rig.box.mintInvitation("666666", new Date(START + 300_000).toISOString());
    expect(await rig.auth.enrol("666666", "Test browser (new)")).toBe(true);
    expect(rig.deviceId()).not.toBe(id);
    expect(rig.box.devices.has(rig.deviceId())).toBe(true);
    const attempts = rig.box
      .requestsTo("/auth/enroll")
      .slice(-2)
      .map((r) => (r.body as { deviceId?: string }).deviceId);
    expect(attempts).toEqual([id, undefined]);
    // A browser that still holds its key never claims an id: the hub mints one for the key.
    rig.box.mintInvitation("777777", new Date(START + 300_000).toISOString());
    const fresh = await syncRig();
    fresh.box.mintInvitation("777777", new Date(START + 300_000).toISOString());
    expect(await fresh.auth.enrol("777777", "Fresh")).toBe(true);
    expect(
      (fresh.box.requestsTo("/auth/enroll").at(-1)!.body as { deviceId?: string }).deviceId,
    ).toBeUndefined();
    fresh.store.close();
  });

  it("a code keeps an id only for the device it was minted for (P5-10): a code for nobody lets the browser in as a new device, a code for a device makes the newcomer that device", async () => {
    await rig.auth.start();
    await rig.enrol();
    const id = rig.deviceId();
    const oldKey = rig.box.devices.get(id)!.publicKey;
    // The key is lost, the id is kept; the code at hand was made for "a new device".
    await rig.store.deleteMeta("deviceKey");
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("enrol");
    rig.box.mintInvitation("555555", new Date(START + 300_000).toISOString());
    expect(await rig.auth.enrol("555555", "Test browser (again)")).toBe(true);
    // The claim was refused without spending the code; the same code let a new device in.
    const attempts = rig.box
      .requestsTo("/auth/enroll")
      .slice(-2)
      .map((r) => (r.body as { deviceId?: string }).deviceId);
    expect(attempts).toEqual([id, undefined]);
    const newId = rig.deviceId();
    expect(newId).not.toBe(id);
    expect(rig.box.invitations.get("555555")?.used).toBe(true);
    // The old device is as it was: its key, no previous key, nothing audited as a re-enrolment.
    expect(rig.box.devices.get(id)?.publicKey).toEqual(oldKey);
    expect(rig.box.devices.get(id)?.previousKeys).toBeUndefined();
    expect(rig.box.auditKinds).not.toContain("enrolled:invitation re-enrolled");
    // The card's done state (P5-16): this browser is a new device, with both names; the old one
    // is still in the hub's list. It stays until it has been read.
    expect(rig.auth.newDevice()).toEqual({
      previousId: id,
      previousName: "Test browser",
      id: newId,
      name: "Test browser (again)",
    });
    expect(rig.box.devices.has(id)).toBe(true);
    expect(rig.auth.phase()).toBe("loggedIn");
    rig.auth.dismissNewDevice();
    expect(rig.auth.newDevice()).toBeNull();

    // The logged-in device mints a code for the old device: the answer names it, the hub's
    // audit row too, and a browser with neither key nor id that types it becomes that device.
    const invitation = await rig.auth.createInvitation(BOX, id);
    expect(invitation.forDeviceId).toBe(id);
    expect(rig.box.requestsTo("/auth/invitations").at(-1)?.body).toEqual({ forDeviceId: id });
    expect(rig.box.auditKinds).toContain(`invitation_minted for device ${id}`);
    const newcomer = await syncRig();
    newcomer.box.enrolDevice({ ...rig.box.devices.get(id)! });
    newcomer.box.mintInvitation(invitation.code, invitation.expiresAt, id);
    await newcomer.auth.start();
    expect(await newcomer.auth.enrol(invitation.code, "Back again")).toBe(true);
    expect(newcomer.deviceId()).toBe(id);
    expect(newcomer.box.devices.get(id)?.previousKeys).toHaveLength(1);
    newcomer.store.close();

    // A code cannot be minted for a device the hub does not know, a revoked one, or an admin's.
    const refused = async (forDeviceId: string) =>
      await rig.auth.createInvitation(BOX, forDeviceId).catch((error: unknown) => error);
    expect(((await refused("01JEJ00000000000000000N0NE")) as HubRequestError).code).toBe(
      "not_found",
    );
    rig.box.devices.get(id)!.revoked = true;
    expect(((await refused(id)) as HubRequestError).code).toBe("device_revoked");
  });

  it("the hub list is read again on request (P5-16): one GET /auth/me, the list replaced and kept; a hub that is away changes nothing", async () => {
    rig.box.peers = [];
    await rig.auth.start();
    await rig.enrol();
    expect(rig.auth.announcedHubs().map((hub) => hub.url)).toEqual([BOX]);
    const before = rig.box.requestsTo("/auth/me").length;
    rig.box.peers = [{ url: NET, role: "internet", name: "hub", hubId: rig.net.hubId }];
    await rig.auth.refreshMe(BOX);
    expect(rig.box.requestsTo("/auth/me")).toHaveLength(before + 1);
    expect(rig.auth.announcedHubs().map((hub) => hub.url)).toEqual([BOX, NET]);
    expect(rig.auth.phase()).toBe("loggedIn");
    // Away: no throw, the list stays.
    rig.box.reachable = false;
    await rig.auth.refreshMe(BOX);
    expect(rig.auth.announcedHubs().map((hub) => hub.url)).toEqual([BOX, NET]);
    rig.box.reachable = true;
    // Without a session the answer lists only the hub itself: the list is not cut down to it.
    rig.box.sessions.clear();
    await rig.auth.refreshMe(BOX);
    expect(rig.auth.announcedHubs().map((hub) => hub.url)).toEqual([BOX, NET]);
  });

  it("one way out of every card (P5-01): a code, a re-enrolment, the staff password and the admin password each tell the app once; a refusal and the sync client's own session check tell nobody", async () => {
    await rig.auth.start();
    expect(await rig.auth.enrol("000000", "Test")).toBe(false);
    expect(rig.loggedIn).toEqual([]);
    // A code.
    await rig.enrol();
    expect(rig.loggedIn).toEqual([BOX]);
    // The session check the sync client runs before a round is not a card.
    expect(await rig.auth.ensureSession(BOX)).toBe("ok");
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("ok");
    expect(rig.loggedIn).toEqual([BOX]);
    // The staff password, after a wrong one.
    rig.box.sessions.clear();
    rig.box.knownDevices.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("password");
    expect(await rig.auth.loginWithPassword("wrong-password")).toBe(false);
    expect(rig.loggedIn).toEqual([BOX]);
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    expect(rig.loggedIn).toEqual([BOX, BOX]);
    // A re-enrolment under the kept id (the key store was lost).
    await rig.store.deleteMeta("deviceKey");
    rig.box.sessions.clear();
    expect(await rig.auth.ensureSession(BOX)).toBe("enrol");
    rig.box.mintInvitation("555555", new Date(START + 300_000).toISOString());
    expect(await rig.auth.enrol("555555", "Test browser (again)")).toBe(true);
    expect(rig.loggedIn).toEqual([BOX, BOX, BOX]);
    // The admin password, on a browser of its own.
    const first = await syncRig();
    await first.auth.start();
    expect(await first.auth.enrolWithAdminPassword("wrong-password", "Admin")).toBe(false);
    expect(first.loggedIn).toEqual([]);
    expect(await first.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin")).toBe(true);
    expect(first.loggedIn).toEqual([BOX]);
    first.store.close();
  });

  it("a logged-in device mints an invitation and logs out", async () => {
    await rig.auth.start();
    await rig.enrol();
    const invitation = await rig.auth.createInvitation(BOX);
    expect(invitation.code).toMatch(/^[0-9]{6}$/);
    expect(Date.parse(invitation.expiresAt) - START).toBe(300_000);
    await rig.auth.logout();
    expect(rig.auth.phase()).toBe("password");
    expect(rig.auth.reason()).toBe("session_expired");
    expect(rig.box.sessions.size).toBe(0);
  });
});
