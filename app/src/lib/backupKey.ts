// The association's backup key (P5-12): an `age` X25519 key pair made in this browser. The
// public half (`age1…`, the recipient) goes into the box's configuration and is all the box
// ever holds: it encrypts its backups to it and cannot read them. The private half
// (`AGE-SECRET-KEY-1…`) is shown once, printed on the admin card as a QR code and as text, and
// is sent nowhere — with one exception, a takeover: a spare box needs it to open the copy, the
// setup wifi is plain HTTP with a passphrase printed on a card, so the key is encrypted here,
// with `age`, to a one-time recipient the box's agent made for that takeover, and only that
// ciphertext is posted (contract/sync-protocol.md, "Backups and takeover").
//
// The library is typage (`age-encryption`), the reference implementation's own TypeScript
// port. It prefers WebCrypto's X25519 and falls back to its pure-JavaScript one only when
// WebCrypto says "not supported" — but on the setup wifi the page is an insecure context,
// `crypto.subtle` does not exist at all, and the library fails instead of falling back. So
// the fallback is switched on for good: the same code runs on every page, secure or not
// (`crypto.getRandomValues`, which the key generation needs, exists in both).

import { Encrypter, generateX25519Identity, identityToRecipient } from "age-encryption";
// Not part of the package's public entry: the switch lives in the module the library's X25519
// calls go through, and a relative path reaches the same module instance.
import { forceWebCryptoOff } from "../../node_modules/age-encryption/dist/x25519.js";

forceWebCryptoOff(true);

export interface BackupKey {
  // AGE-SECRET-KEY-1…: the admin card's, never stored.
  identity: string;
  // age1…: BoxConfig.backups.recipient.
  recipient: string;
}

// The contract's AgeRecipient, and the identity's own shape (bech32, upper case, 74 characters).
export const AGE_RECIPIENT = /^age1[02-9ac-hj-np-z]{58}$/;
export const AGE_IDENTITY = /^AGE-SECRET-KEY-1[02-9AC-HJ-NP-Z]{58}$/;

export async function generateBackupKey(): Promise<BackupKey> {
  const identity = await generateX25519Identity();
  return { identity, recipient: await identityToRecipient(identity) };
}

// The key as typed or pasted from the card: spaces, line breaks and lower case forgiven. Null
// when it is not a backup key.
export function cleanBackupKey(text: string): string | null {
  const key = text.replace(/\s+/g, "").toUpperCase();
  return AGE_IDENTITY.test(key) ? key : null;
}

export async function recipientOf(identity: string): Promise<string> {
  return identityToRecipient(identity);
}

function base64(bytes: Uint8Array): string {
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary);
}

// The backup key for a takeover: an age file (binary) holding the identity as an identity
// file's one line, encrypted to the agent's one-time recipient, base64 (TakeoverRequest).
export async function encryptBackupKey(identity: string, recipient: string): Promise<string> {
  if (!AGE_IDENTITY.test(identity) || !AGE_RECIPIENT.test(recipient)) {
    throw new Error("not an age identity and recipient");
  }
  const encrypter = new Encrypter();
  encrypter.addRecipient(recipient);
  return base64(await encrypter.encrypt(`${identity}\n`));
}
