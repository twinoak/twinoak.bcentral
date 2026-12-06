// Signed entries (P4-16): the signature covers the canonical form without `signature`; what the
// browser signs verifies, a changed entry does not, a wrong key does not; what the hub (or any
// other P-256 signer) made verifies here through the shared fixture; a previous key still counts.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { openTestStore } from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import { createDeviceKey, type DevicePublicKeyJwk } from "./deviceKey.ts";
import {
  entrySigningMessage,
  signEntry,
  verifyEntryAgainst,
  verifyEntrySignature,
} from "./entrySignature.ts";

const subtle = crypto.subtle;

interface SignedFixture {
  privateKey: JsonWebKey;
  publicKey: DevicePublicKeyJwk;
  canonical: string;
  entry: Record<string, unknown> & { signature: string };
}

function signedFixture(): SignedFixture {
  return JSON.parse(
    readFileSync(
      new URL("../../../contract/examples/jcs/signed-entry.json", import.meta.url),
      "utf8",
    ),
  ) as SignedFixture;
}

describe("entry signatures", () => {
  it("the message is the entry without signature, canonical; the fixture agrees", () => {
    const fixture = signedFixture();
    expect(entrySigningMessage(fixture.entry)).toBe(fixture.canonical);
    const note = loadWalkthrough().entries.find((e) => e.id === "01JB8ZK3QX9V2M4N6P8R0T2W58")!;
    expect(entrySigningMessage(note as unknown as Record<string, unknown>)).toBe(fixture.canonical);
  });

  it("signs with the device key as r||s base64url (86 characters) and verifies against the JWK; a changed entry or a wrong key fails", async () => {
    const store = await openTestStore();
    const key = await createDeviceKey(store, subtle);
    const other = await createDeviceKey(await openTestStore(), subtle);
    const note = loadWalkthrough().entries.find((e) => e.id === "01JB8ZK3QX9V2M4N6P8R0T2W58")!;
    const entry: Record<string, unknown> = { ...note };
    entry["signature"] = await signEntry(key, entry);
    expect(entry["signature"]).toMatch(/^[A-Za-z0-9_-]{86}$/);
    expect(await verifyEntrySignature(key.publicKey, entry, subtle)).toBe(true);
    expect(await verifyEntrySignature(other.publicKey, entry, subtle)).toBe(false);
    expect(await verifyEntrySignature(key.publicKey, { ...entry, text: "changed" }, subtle)).toBe(
      false,
    );
    expect(await verifyEntrySignature(key.publicKey, { ...entry, deviceSeq: 7 }, subtle)).toBe(
      false,
    );
    const unsigned = { ...entry };
    delete unsigned["signature"];
    expect(await verifyEntrySignature(key.publicKey, unsigned, subtle)).toBe(false);
    expect(await verifyEntrySignature(key.publicKey, { ...entry, signature: "AQ" }, subtle)).toBe(
      false,
    );
    expect(
      await verifyEntrySignature(key.publicKey, { ...entry, signature: "not base64url!" }, subtle),
    ).toBe(false);
    // The order of the members does not matter: the canonical form sorts them.
    const shuffled = Object.fromEntries(Object.entries(entry).reverse());
    expect(await verifyEntrySignature(key.publicKey, shuffled, subtle)).toBe(true);
  });

  it("verifies the fixture signed by another implementation, and against a previous key", async () => {
    const fixture = signedFixture();
    expect(await verifyEntrySignature(fixture.publicKey, fixture.entry, subtle)).toBe(true);
    // The fixture's private key signs here too: another signature, the same public key.
    const privateKey = await subtle.importKey(
      "jwk",
      fixture.privateKey,
      { name: "ECDSA", namedCurve: "P-256" },
      false,
      ["sign"],
    );
    const bytes = await subtle.sign(
      { name: "ECDSA", hash: "SHA-256" },
      privateKey,
      new TextEncoder().encode(fixture.canonical),
    );
    const again = btoa(String.fromCharCode(...new Uint8Array(bytes)))
      .replace(/\+/g, "-")
      .replace(/\//g, "_")
      .replace(/=+$/, "");
    expect(again).not.toBe(fixture.entry.signature);
    expect(
      await verifyEntrySignature(fixture.publicKey, { ...fixture.entry, signature: again }, subtle),
    ).toBe(true);
    // A device that re-enrolled: the current key first, then the one the entry was signed with.
    const current = await createDeviceKey(await openTestStore(), subtle);
    expect(
      await verifyEntryAgainst([current.publicKey, fixture.publicKey], fixture.entry, subtle),
    ).toBe(true);
    expect(await verifyEntryAgainst([current.publicKey], fixture.entry, subtle)).toBe(false);
    expect(await verifyEntryAgainst([], fixture.entry, subtle)).toBe(false);
    // A JWK that is not a P-256 point verifies nothing.
    expect(
      await verifyEntrySignature(
        { kty: "EC", crv: "P-256", x: "A".repeat(43), y: "A".repeat(43) },
        fixture.entry,
        subtle,
      ),
    ).toBe(false);
  });
});
