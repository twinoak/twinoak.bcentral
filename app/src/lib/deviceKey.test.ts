// The device key (P4-06): generated once, stored as CryptoKey objects, never exportable; its
// login signature is the contract's shape and verifies against the public JWK it hands out.

import { describe, expect, it } from "vitest";
import { openTestStore } from "../test-support/testStore.ts";
import {
  base64url,
  createDeviceKey,
  ensureDeviceKey,
  loadDeviceKey,
  loginMessage,
} from "./deviceKey.ts";

const subtle = crypto.subtle;

function fromBase64url(text: string): Uint8Array<ArrayBuffer> {
  const padded =
    text.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (text.length % 4)) % 4);
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

describe("the device key", () => {
  it("is absent until created, then found again on the next load", async () => {
    const store = await openTestStore();
    expect(await loadDeviceKey(store, subtle)).toBeNull();
    const created = await ensureDeviceKey(store, subtle);
    const loaded = await loadDeviceKey(store, subtle);
    expect(loaded).not.toBeNull();
    expect(loaded?.publicKey).toEqual(created.publicKey);
    // ensureDeviceKey keeps the pair it finds.
    expect((await ensureDeviceKey(store, subtle)).publicKey).toEqual(created.publicKey);
  });

  it("hands out a P-256 JWK in the contract's shape", async () => {
    const store = await openTestStore();
    const key = await createDeviceKey(store, subtle);
    expect(key.publicKey.kty).toBe("EC");
    expect(key.publicKey.crv).toBe("P-256");
    expect(key.publicKey.x).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(key.publicKey.y).toMatch(/^[A-Za-z0-9_-]{43}$/);
  });

  it("the private key cannot be exported — not as JWK, not as PKCS#8", async () => {
    const store = await openTestStore();
    await createDeviceKey(store, subtle);
    const stored = (await store.getMeta("deviceKey")) as { privateKey: CryptoKey };
    expect(stored.privateKey.extractable).toBe(false);
    await expect(subtle.exportKey("jwk", stored.privateKey)).rejects.toThrow();
    await expect(subtle.exportKey("pkcs8", stored.privateKey)).rejects.toThrow();
  });

  it("signs the login message as r||s base64url (86 characters) that verifies against the JWK", async () => {
    const store = await openTestStore();
    const key = await createDeviceKey(store, subtle);
    const message = loginMessage("n".repeat(43), "https://gvf.box.bcentral.dk", 1_761_679_200);
    expect(message).toBe(`${"n".repeat(43)}|https://gvf.box.bcentral.dk|1761679200`);
    const signature = await key.sign(message);
    expect(signature).toMatch(/^[A-Za-z0-9_-]{86}$/);
    const publicKey = await subtle.importKey(
      "jwk",
      { ...key.publicKey, ext: true },
      { name: "ECDSA", namedCurve: "P-256" },
      true,
      ["verify"],
    );
    const ok = await subtle.verify(
      { name: "ECDSA", hash: "SHA-256" },
      publicKey,
      fromBase64url(signature),
      new TextEncoder().encode(message),
    );
    expect(ok).toBe(true);
    const tampered = await subtle.verify(
      { name: "ECDSA", hash: "SHA-256" },
      publicKey,
      fromBase64url(signature),
      new TextEncoder().encode(message + "x"),
    );
    expect(tampered).toBe(false);
  });

  it("base64url has no padding and no + or /", () => {
    expect(base64url(new Uint8Array([251, 255, 254]))).toBe("-__-");
    expect(base64url(new Uint8Array([1]))).toBe("AQ");
  });
});
