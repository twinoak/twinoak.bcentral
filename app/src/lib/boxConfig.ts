// The desired configuration's rules (P4-10), from the contract and nowhere else: every string
// of BoxConfig has a pattern in contract/sync-api.openapi.yaml (BoxName, Ssid, Passphrase,
// Apn, Timezone, the SSH key, the association's name), and the hub refuses at PUT what the
// agent could not render (P4-09: `" # \ ;` and edge spaces in an SSID, `\ ;` and edge spaces in
// a passphrase). The portal checks the same rules as the operator types, so the 400 never
// comes as a surprise; the hub stays the judge. Every failure is an i18n key under
// box.invalid.*.

import type { BoxConfig, CertificateProvider, UplinkKind } from "../sync/boxTypes.ts";

// The contract's patterns, verbatim. Three of them exclude the control characters by code
// point, which is what the contract says and what ESLint's no-control-regex warns about.
export const BOX_NAME_PATTERN = /^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$/;
// eslint-disable-next-line no-control-regex -- the contract's pattern
export const ASSOCIATION_NAME_PATTERN = /^[^\x00-\x1F\x7F]{1,64}$/;
// eslint-disable-next-line no-control-regex -- the contract's pattern
export const SSID_PATTERN = /^[^\x00-\x1F\x7F]{1,32}$/;
export const PASSPHRASE_PATTERN = /^[\x20-\x7E]{8,63}$/;
export const APN_PATTERN = /^[A-Za-z0-9.-]{1,63}$/;
export const TIMEZONE_PATTERN = /^[A-Za-z_]+(\/[A-Za-z0-9_+-]+)+$/;
export const SSH_KEY_PATTERN =
  // eslint-disable-next-line no-control-regex -- the contract's pattern
  /^(ssh-ed25519|ecdsa-sha2-nistp256|ssh-rsa) [A-Za-z0-9+/]+={0,3}( [^\x00-\x1F\x7F ]{1,64})?$/;
export const PAIRING_CODE_PATTERN = /^[A-Z2-7]{16}$/;
export const PAIRING_URL_PATTERN = /^https:\/\/[A-Za-z0-9.-]+(:[0-9]{2,5})?$/;
export const CERT_TOKEN_PATTERN = /^[A-Za-z0-9._-]{8,256}$/;
export const PASSWORD_MIN = 12;
export const PASSWORD_MAX = 128;
export const SSID_MAX_BYTES = 32;

export const UPLINK_KINDS: readonly UplinkKind[] = ["none", "wifi", "ethernet", "tether", "lte"];
export const CERT_PROVIDERS: readonly CertificateProvider[] = ["desec", "cloudflare", "manual"];
export const DEFAULT_TIMEZONE = "Europe/Copenhagen";
export const DEFAULT_DOMAIN = "bcentral.dk";

// What the agent cannot render (P4-09): a value that would need escaping fails.
const SSID_UNSAFE = /["#\\;]/;
const PASSPHRASE_UNSAFE = /[\\;]/;

function utf8Bytes(text: string): number {
  return new TextEncoder().encode(text).length;
}

export function checkBoxName(value: string): string | null {
  return BOX_NAME_PATTERN.test(value) ? null : "boxName";
}

export function checkAssociationName(value: string): string | null {
  return ASSOCIATION_NAME_PATTERN.test(value) ? null : "associationName";
}

export function checkSsid(value: string): string | null {
  if (!SSID_PATTERN.test(value) || utf8Bytes(value) > SSID_MAX_BYTES) {
    return "ssid";
  }
  if (SSID_UNSAFE.test(value) || value !== value.trim()) {
    return "ssidUnsafe";
  }
  return null;
}

export function checkPassphrase(value: string): string | null {
  if (!PASSPHRASE_PATTERN.test(value)) {
    return "passphrase";
  }
  if (PASSPHRASE_UNSAFE.test(value) || value !== value.trim()) {
    return "passphraseUnsafe";
  }
  return null;
}

export function checkPassword(value: string): string | null {
  return value.length >= PASSWORD_MIN && value.length <= PASSWORD_MAX ? null : "password";
}

export function checkApn(value: string): string | null {
  return APN_PATTERN.test(value) ? null : "apn";
}

export function checkTimezone(value: string): string | null {
  return TIMEZONE_PATTERN.test(value) ? null : "timezone";
}

export function checkSshKey(value: string): string | null {
  return SSH_KEY_PATTERN.test(value) ? null : "sshKey";
}

export function checkPairingCode(value: string): string | null {
  return PAIRING_CODE_PATTERN.test(value) ? null : "pairingCode";
}

export function checkPairingUrl(value: string): string | null {
  return PAIRING_URL_PATTERN.test(value) ? null : "pairingUrl";
}

export function checkCertToken(value: string): string | null {
  return CERT_TOKEN_PATTERN.test(value) ? null : "certToken";
}

// The default staff SSID (the contract's example: "Grundejerforeningen Vestre Fælled", box
// "gvf", SSID "BCentral-GVF").
export function defaultSsid(boxName: string): string {
  return `BCentral-${boxName.toUpperCase()}`;
}

// A suggested short name from the association's name: the initials of its words in a–z and
// 0–9 — æ, ø and å as ae, oe and aa, other accents dropped — at most 32 characters
// ("Grundejerforeningen Vestre Fælled" → "gvf", "Ølsted Beredskab" → "ob"); empty when nothing
// survives, so the operator types one.
export function suggestBoxName(associationName: string): string {
  const letters = associationName
    .toLowerCase()
    .replace(/æ/g, "ae")
    .replace(/ø/g, "oe")
    .replace(/å/g, "aa")
    .split(/\s+/)
    .map((word) =>
      word
        .normalize("NFD")
        .replace(/[^a-z0-9]/g, "")
        .charAt(0),
    )
    .join("");
  return letters.slice(0, 32);
}

// "gvf.box.bcentral.dk" / "https://gvf.box.bcentral.dk".
export function boxHost(boxName: string, domain: string): string {
  return `${boxName}.box.${domain}`;
}

export function boxUrl(boxName: string, domain: string): string {
  return `https://${boxHost(boxName, domain)}`;
}

export function internetHubUrl(domain: string): string {
  return `https://hub.${domain}`;
}

// The browser's time zone when it is an IANA name the contract accepts, else the default.
export function browserTimezone(resolved: string | undefined): string {
  return resolved !== undefined && TIMEZONE_PATTERN.test(resolved) ? resolved : DEFAULT_TIMEZONE;
}

// What the portal edits: every field as a string, so the forms bind to it; `toBoxConfig`
// makes the contract's object out of it.
export interface ConfigDrafts {
  associationName: string;
  boxName: string;
  ssid: string;
  passphrase: string;
  uplinkKind: UplinkKind;
  uplinkSsid: string;
  uplinkPassphrase: string;
  apn: string;
  staffPassword: string;
  adminPassword: string;
  certProvider: CertificateProvider;
  certToken: string;
  timezone: string;
  sshEnabled: boolean;
  sshKey: string;
}

export function emptyDrafts(timezone = DEFAULT_TIMEZONE): ConfigDrafts {
  return {
    associationName: "",
    boxName: "",
    ssid: "",
    passphrase: "",
    uplinkKind: "none",
    uplinkSsid: "",
    uplinkPassphrase: "",
    apn: "",
    staffPassword: "",
    adminPassword: "",
    certProvider: "desec",
    certToken: "",
    timezone,
    sshEnabled: false,
    sshKey: "",
  };
}

// The stored configuration as drafts (the secrets are never read back: empty).
export function draftsFrom(config: BoxConfig): ConfigDrafts {
  return {
    associationName: config.association.name,
    boxName: config.association.boxName,
    ssid: config.wifi.ssid,
    passphrase: config.wifi.passphrase,
    uplinkKind: config.uplink.kind,
    uplinkSsid: config.uplink.wifi?.ssid ?? "",
    uplinkPassphrase: config.uplink.wifi?.passphrase ?? "",
    apn: config.uplink.lte?.apn ?? "",
    staffPassword: "",
    adminPassword: "",
    certProvider: config.certificate.provider,
    certToken: "",
    timezone: config.timezone,
    sshEnabled: config.ssh?.enabled ?? false,
    sshKey: config.ssh?.authorizedKey ?? "",
  };
}

// The faults of one part of the drafts, by field; empty when the part is fine.
export type Faults = Partial<Record<keyof ConfigDrafts, string>>;

export function checkAssociation(drafts: ConfigDrafts): Faults {
  const faults: Faults = {};
  const name = checkAssociationName(drafts.associationName);
  if (name !== null) {
    faults.associationName = name;
  }
  const box = checkBoxName(drafts.boxName);
  if (box !== null) {
    faults.boxName = box;
  }
  return faults;
}

export function checkWifi(drafts: ConfigDrafts): Faults {
  const faults: Faults = {};
  const ssid = checkSsid(drafts.ssid);
  if (ssid !== null) {
    faults.ssid = ssid;
  }
  const passphrase = checkPassphrase(drafts.passphrase);
  if (passphrase !== null) {
    faults.passphrase = passphrase;
  }
  return faults;
}

export function checkUplink(drafts: ConfigDrafts): Faults {
  const faults: Faults = {};
  if (drafts.uplinkKind === "wifi") {
    const ssid = checkSsid(drafts.uplinkSsid);
    if (ssid !== null) {
      faults.uplinkSsid = ssid;
    }
    const passphrase = checkPassphrase(drafts.uplinkPassphrase);
    if (passphrase !== null) {
      faults.uplinkPassphrase = passphrase;
    }
  }
  if (drafts.uplinkKind === "lte") {
    const apn = checkApn(drafts.apn);
    if (apn !== null) {
      faults.apn = apn;
    }
  }
  return faults;
}

// The passwords are required in the wizard (both generated) and optional later (empty: keep).
export function checkPasswords(drafts: ConfigDrafts, required: boolean): Faults {
  const faults: Faults = {};
  for (const field of ["staffPassword", "adminPassword"] as const) {
    const value = drafts[field];
    if (value === "" && !required) {
      continue;
    }
    const fault = checkPassword(value);
    if (fault !== null) {
      faults[field] = fault;
    }
  }
  return faults;
}

// The token is required for a provider that uses one when none is stored yet.
export function checkCertificate(drafts: ConfigDrafts, tokenStored: boolean): Faults {
  const faults: Faults = {};
  if (drafts.certProvider === "manual") {
    return faults;
  }
  if (drafts.certToken === "") {
    if (!tokenStored) {
      faults.certToken = "certToken";
    }
    return faults;
  }
  const token = checkCertToken(drafts.certToken);
  if (token !== null) {
    faults.certToken = token;
  }
  return faults;
}

export function checkSystem(drafts: ConfigDrafts): Faults {
  const faults: Faults = {};
  const timezone = checkTimezone(drafts.timezone);
  if (timezone !== null) {
    faults.timezone = timezone;
  }
  if (drafts.sshEnabled) {
    const key = checkSshKey(drafts.sshKey);
    if (key !== null) {
      faults.sshKey = key;
    }
  }
  return faults;
}

export function checkAll(drafts: ConfigDrafts, passwordsRequired: boolean, tokenStored: boolean) {
  return {
    ...checkAssociation(drafts),
    ...checkWifi(drafts),
    ...checkUplink(drafts),
    ...checkPasswords(drafts, passwordsRequired),
    ...checkCertificate(drafts, tokenStored),
    ...checkSystem(drafts),
  };
}

export function hasFaults(faults: Faults): boolean {
  return Object.keys(faults).length > 0;
}

// The contract's BoxConfig from the drafts: the write-only fields only when typed, the
// uplink's sub-object only for its kind, the SSH key only while SSH is on.
export function toBoxConfig(drafts: ConfigDrafts): BoxConfig {
  const config: BoxConfig = {
    association: { name: drafts.associationName.trim(), boxName: drafts.boxName },
    wifi: { ssid: drafts.ssid, passphrase: drafts.passphrase },
    uplink: { kind: drafts.uplinkKind },
    certificate: { provider: drafts.certProvider },
    timezone: drafts.timezone,
    ssh: { enabled: drafts.sshEnabled },
  };
  if (drafts.uplinkKind === "wifi") {
    config.uplink.wifi = { ssid: drafts.uplinkSsid, passphrase: drafts.uplinkPassphrase };
  }
  if (drafts.uplinkKind === "lte") {
    config.uplink.lte = { apn: drafts.apn };
  }
  if (drafts.staffPassword !== "") {
    config.staffPassword = drafts.staffPassword;
  }
  if (drafts.adminPassword !== "") {
    config.adminPassword = drafts.adminPassword;
  }
  if (drafts.certProvider !== "manual" && drafts.certToken !== "") {
    config.certificate.token = drafts.certToken;
  }
  if (drafts.sshEnabled && drafts.sshKey !== "") {
    config.ssh = { enabled: true, authorizedKey: drafts.sshKey };
  }
  return config;
}
