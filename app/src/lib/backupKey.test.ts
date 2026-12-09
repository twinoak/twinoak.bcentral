// The backup key (P5-12): a key pair made here, the card's text read back forgivingly, and the
// one thing that ever leaves the browser — the key encrypted with age to the box's one-time
// recipient — opened again with that recipient's own key and with no other. Run also with
// `crypto.subtle` taken away, as on the setup wifi's plain-HTTP page.

import { Decrypter } from "age-encryption";
import { afterEach, describe, expect, it } from "vitest";
import {
  AGE_IDENTITY,
  AGE_RECIPIENT,
  cleanBackupKey,
  encryptBackupKey,
  generateBackupKey,
  recipientOf,
} from "./backupKey.ts";

function bytes(text: string): Uint8Array {
  return Uint8Array.from(atob(text), (char) => char.charCodeAt(0));
}

async function open(ciphertext: string, identity: string): Promise<string> {
  const decrypter = new Decrypter();
  decrypter.addIdentity(identity);
  return decrypter.decrypt(bytes(ciphertext), "text");
}

const subtle = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(crypto), "subtle");

afterEach(() => {
  delete (crypto as { subtle?: unknown }).subtle;
  if (subtle !== undefined) {
    Object.defineProperty(Object.getPrototypeOf(crypto), "subtle", subtle);
  }
});

describe("the backup key", () => {
  it("is an age X25519 key pair in the contract's shapes, new every time", async () => {
    const first = await generateBackupKey();
    const second = await generateBackupKey();
    expect(first.identity).toMatch(AGE_IDENTITY);
    expect(first.recipient).toMatch(AGE_RECIPIENT);
    expect(first.recipient).toHaveLength(62);
    expect(second.identity).not.toBe(first.identity);
    expect(await recipientOf(first.identity)).toBe(first.recipient);
  });

  it("is read from the card with spaces, line breaks and lower case forgiven, and nothing else is a key", async () => {
    const key = (await generateBackupKey()).identity;
    expect(cleanBackupKey(key)).toBe(key);
    expect(cleanBackupKey(`  ${key.slice(0, 30)}\n${key.slice(30).toLowerCase()} `)).toBe(key);
    expect(cleanBackupKey(key.slice(0, -1))).toBeNull();
    expect(cleanBackupKey(`${key}Q`)).toBeNull();
    expect(cleanBackupKey("")).toBeNull();
    expect(cleanBackupKey("korrekt-hest-batteri-7")).toBeNull();
    // A recipient is not a key.
    expect(cleanBackupKey((await generateBackupKey()).recipient)).toBeNull();
  });

  it("crosses the setup wifi only encrypted to the box's one-time recipient", async () => {
    const backup = await generateBackupKey();
    const oneTime = await generateBackupKey();
    const posted = await encryptBackupKey(backup.identity, oneTime.recipient);
    // The contract's TakeoverRequest.encryptedKey: base64 of an age file, not the key.
    expect(posted).toMatch(/^[A-Za-z0-9+/]+={0,2}$/);
    expect(posted.length).toBeLessThanOrEqual(4096);
    expect(posted).not.toContain("AGE-SECRET-KEY");
    expect(new TextDecoder().decode(bytes(posted).slice(0, 22))).toBe("age-encryption.org/v1\n");
    expect(atob(posted)).not.toContain(backup.identity);
    // The agent opens it with its one-time key: an identity file's one line.
    expect(await open(posted, oneTime.identity)).toBe(`${backup.identity}\n`);
    // Nobody else does — not even the backup key itself.
    await expect(open(posted, backup.identity)).rejects.toThrow();
    // Two posts of the same key are different bytes.
    expect(await encryptBackupKey(backup.identity, oneTime.recipient)).not.toBe(posted);
  });

  it("refuses to encrypt what is not a key, or to what is not a recipient", async () => {
    const backup = await generateBackupKey();
    await expect(encryptBackupKey("not a key", backup.recipient)).rejects.toThrow();
    await expect(encryptBackupKey(backup.identity, backup.identity)).rejects.toThrow();
    await expect(encryptBackupKey(backup.identity, "age1short")).rejects.toThrow();
  });

  it("works on a page without crypto.subtle (the setup wifi is plain HTTP)", async () => {
    Object.defineProperty(Object.getPrototypeOf(crypto), "subtle", {
      configurable: true,
      get: () => undefined,
    });
    expect(crypto.subtle).toBeUndefined();
    const backup = await generateBackupKey();
    const oneTime = await generateBackupKey();
    const posted = await encryptBackupKey(backup.identity, oneTime.recipient);
    expect(await open(posted, oneTime.identity)).toBe(`${backup.identity}\n`);
  });
});
