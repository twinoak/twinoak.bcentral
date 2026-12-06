// Signed journal entries (P4-16; contract/sync-protocol.md "Signatures", docs/security.md
// "Signed entries"): every entry this device creates carries a signature by its enrolment key
// (lib/deviceKey.ts) over the RFC 8785 canonical form of the entry without the `signature`
// member (lib/jcs.ts), ECDSA P-256 / SHA-256, r||s, base64url without padding — the same bytes
// and the same encoding as the login signature. The hub verifies on ingest against the device's
// public key and refuses what does not verify (`bad_signature`); the export carries the
// signatures and the devices' keys, so anyone holding it can check (`bcentral verify`). This
// module is the one place the app signs or verifies an entry; the store calls it on every write.

import type { DeviceKey, DevicePublicKeyJwk } from "./deviceKey.ts";
import { canonicalize } from "./jcs.ts";

const SIGN: EcdsaParams = { name: "ECDSA", hash: "SHA-256" };
const IMPORT: EcKeyImportParams = { name: "ECDSA", namedCurve: "P-256" };

// The text the signature covers: the entry without `signature`, canonical.
export function entrySigningMessage(entry: object): string {
  const unsigned: Record<string, unknown> = { ...(entry as Record<string, unknown>) };
  delete unsigned["signature"];
  return canonicalize(unsigned);
}

// The signature of `entry` by this device's key (the entry itself is not touched).
export async function signEntry(key: DeviceKey, entry: object): Promise<string> {
  return await key.sign(entrySigningMessage(entry));
}

function fromBase64url(text: string): Uint8Array<ArrayBuffer> | null {
  if (!/^[A-Za-z0-9_-]+$/.test(text)) {
    return null;
  }
  const padded =
    text.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (text.length % 4)) % 4);
  let binary: string;
  try {
    binary = atob(padded);
  } catch {
    return null;
  }
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

// Whether the entry's signature verifies against `jwk` (a device's current or previous key).
// False for an unsigned entry, a malformed signature or a key that is not a P-256 point.
export async function verifyEntrySignature(
  jwk: DevicePublicKeyJwk,
  entry: object,
  subtle: SubtleCrypto = crypto.subtle,
): Promise<boolean> {
  const signature = (entry as Record<string, unknown>)["signature"];
  if (typeof signature !== "string") {
    return false;
  }
  const bytes = fromBase64url(signature);
  if (bytes === null || bytes.length !== 64) {
    return false;
  }
  let key: CryptoKey;
  try {
    key = await subtle.importKey("jwk", { ...jwk, ext: true }, IMPORT, true, ["verify"]);
  } catch {
    return false;
  }
  return await subtle.verify(
    SIGN,
    key,
    bytes,
    new TextEncoder().encode(entrySigningMessage(entry)),
  );
}

// Whether the signature verifies against one of several keys: a device's current key first,
// then the ones a re-enrolment replaced (Device.previousKeys).
export async function verifyEntryAgainst(
  keys: readonly DevicePublicKeyJwk[],
  entry: object,
  subtle: SubtleCrypto = crypto.subtle,
): Promise<boolean> {
  for (const jwk of keys) {
    if (await verifyEntrySignature(jwk, entry, subtle)) {
      return true;
    }
  }
  return false;
}
