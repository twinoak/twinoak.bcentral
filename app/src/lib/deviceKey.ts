// The device key (P4-06, docs/security.md "Device keys, sessions and cookies"): this browser is
// a device because it holds an ECDSA P-256 key pair. The one place that touches it. The pair
// is generated with WebCrypto, the private key `extractable: false`, and the CryptoKey objects
// are stored in the journal store's `meta` as they are — the browser keeps the bytes, no
// script can read them (deviceKey.test.ts proves exportKey is refused). The public key goes
// to the hub as a JWK at enrolment (`POST /auth/enroll`); every later login signs the hub's
// nonce with the private key (`POST /auth/login`, contract/sync-api.openapi.yaml).
//
// The key belongs to the origin the app was loaded from, as IndexedDB does: the laptop taken
// home keeps the key with the app cached from the box; a fresh tab on the internet hub's
// origin is a new device that needs vouching.

import { META_DEVICE_KEY, type StoredDeviceKey } from "../store/db.ts";
import type { JournalStore } from "../store/journalStore.ts";

// The contract's DevicePublicKey: an EC P-256 public key as a JWK.
export interface DevicePublicKeyJwk {
  kty: "EC";
  crv: "P-256";
  x: string;
  y: string;
}

export interface DeviceKey {
  publicKey: DevicePublicKeyJwk;
  // ECDSA P-256 / SHA-256 over the UTF-8 bytes of `message`, `r || s`, base64url without
  // padding (86 characters): the contract's signature encoding.
  sign(message: string): Promise<string>;
}

const ALGORITHM: EcKeyGenParams = { name: "ECDSA", namedCurve: "P-256" };
const SIGN: EcdsaParams = { name: "ECDSA", hash: "SHA-256" };

// base64url without padding, as the contract writes every binary value.
export function base64url(bytes: Uint8Array): string {
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// What a login signs: `nonce + "|" + origin + "|" + unixTime` (sync-api.openapi.yaml, /auth/login).
export function loginMessage(nonce: string, origin: string, unixTime: number): string {
  return `${nonce}|${origin}|${unixTime}`;
}

function isStoredKey(value: unknown): value is StoredDeviceKey {
  return (
    typeof value === "object" &&
    value !== null &&
    "privateKey" in value &&
    "publicKey" in value &&
    typeof (value as StoredDeviceKey).privateKey === "object"
  );
}

async function wrap(subtle: SubtleCrypto, pair: StoredDeviceKey): Promise<DeviceKey> {
  const jwk = await subtle.exportKey("jwk", pair.publicKey);
  if (jwk.kty !== "EC" || jwk.crv !== "P-256" || jwk.x === undefined || jwk.y === undefined) {
    throw new Error("the stored public key is not a P-256 point");
  }
  const publicKey: DevicePublicKeyJwk = { kty: "EC", crv: "P-256", x: jwk.x, y: jwk.y };
  return {
    publicKey,
    async sign(message: string): Promise<string> {
      const bytes = new TextEncoder().encode(message);
      const signature = await subtle.sign(SIGN, pair.privateKey, bytes);
      return base64url(new Uint8Array(signature));
    },
  };
}

// The stored key, or null when this browser has none yet.
export async function loadDeviceKey(
  store: JournalStore,
  subtle: SubtleCrypto = crypto.subtle,
): Promise<DeviceKey | null> {
  const stored = await store.getMeta(META_DEVICE_KEY);
  if (!isStoredKey(stored)) {
    return null;
  }
  return await wrap(subtle, stored);
}

// A new pair, stored; the private key can be used by this app and never read. Replaces a
// key that is there (a re-enrolment after the hub lost the device).
export async function createDeviceKey(
  store: JournalStore,
  subtle: SubtleCrypto = crypto.subtle,
): Promise<DeviceKey> {
  const pair = await subtle.generateKey(ALGORITHM, false, ["sign", "verify"]);
  const stored: StoredDeviceKey = { privateKey: pair.privateKey, publicKey: pair.publicKey };
  await store.putMeta(META_DEVICE_KEY, stored);
  return await wrap(subtle, stored);
}

// The stored key, or a new one.
export async function ensureDeviceKey(
  store: JournalStore,
  subtle: SubtleCrypto = crypto.subtle,
): Promise<DeviceKey> {
  return (await loadDeviceKey(store, subtle)) ?? (await createDeviceKey(store, subtle));
}
