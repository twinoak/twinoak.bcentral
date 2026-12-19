// The desired configuration's rules (P4-10), from the contract and nowhere else: every string
// of BoxConfig has a pattern in contract/sync-api.openapi.yaml (BoxName, Ssid, Passphrase,
// Apn, Timezone, the SSH key, the association's name, the certificate's e-mail). Since P5-02 the
// contract's SSID and passphrase patterns carry what the agent cannot render (`" # \ ;` and edge
// spaces in an SSID, `\ ;` and edge spaces in a passphrase). The portal checks the same rules as
// the operator types, so the 400 never comes as a surprise; the hub stays the judge. Every
// failure is an i18n key under box.invalid.*.

import type {
  BoxConfig,
  CertificateProvider,
  DisplayLanguage,
  DisplayModel,
  DisplayRotation,
  UplinkKind,
} from "../sync/boxTypes.ts";

// The contract's patterns, verbatim (the test reads them out of the contract and compares). Some
// exclude the control characters by code point, which is what the contract says and what
// ESLint's no-control-regex warns about.
export const BOX_NAME_PATTERN = /^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?(?![\s\S])/;
// eslint-disable-next-line no-control-regex -- the contract's pattern
export const ASSOCIATION_NAME_PATTERN = /^[^\x00-\x1F\x7F]{1,64}(?![\s\S])/;
export const SSID_PATTERN =
  // eslint-disable-next-line no-control-regex -- the contract's pattern
  /^[^\x00-\x20\x7F"#\\;]([^\x00-\x1F\x7F"#\\;]{0,30}[^\x00-\x20\x7F"#\\;])?(?![\s\S])/;
export const PASSPHRASE_PATTERN =
  /^[\x21-\x3A\x3C-\x5B\x5D-\x7E][\x20-\x3A\x3C-\x5B\x5D-\x7E]{6,61}[\x21-\x3A\x3C-\x5B\x5D-\x7E](?![\s\S])/;
export const APN_PATTERN = /^[A-Za-z0-9.-]{1,63}(?![\s\S])/;
export const TIMEZONE_PATTERN = /^[A-Za-z_]+(\/[A-Za-z0-9_+-]+)+(?![\s\S])/;
export const SSH_KEY_PATTERN =
  // eslint-disable-next-line no-control-regex -- the contract's pattern
  /^(ssh-ed25519|ecdsa-sha2-nistp256|ssh-rsa) [A-Za-z0-9+/]+={0,3}( [^\x00-\x1F\x7F ]{1,64})?(?![\s\S])/;
export const PAIRING_CODE_PATTERN = /^[A-Z2-7]{16}(?![\s\S])/;
export const PAIRING_URL_PATTERN = /^https:\/\/[A-Za-z0-9.-]+(:[0-9]{2,5})?(?![\s\S])/;
export const CERT_TOKEN_PATTERN = /^[A-Za-z0-9._-]{8,256}(?![\s\S])/;
export const CERT_EMAIL_PATTERN =
  /^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?(?![\s\S])/;
export const CERT_EMAIL_MAX = 254;
export const PASSWORD_MIN = 12;
export const PASSWORD_MAX = 128;
export const SSID_MAX_BYTES = 32;

export const UPLINK_KINDS: readonly UplinkKind[] = ["none", "wifi", "ethernet", "tether", "lte"];
export const CERT_PROVIDERS: readonly CertificateProvider[] = ["desec", "cloudflare", "manual"];
// BoxConfig.display.model (P5-13): the e-paper displays the box has a driver for; the 4.26",
// the panel fitted, since P5-36.
export const DISPLAY_MODELS: readonly DisplayModel[] = [
  "none",
  "waveshare-4in26",
  "waveshare-5in",
  "waveshare-2in9-v2",
];
// BoxConfig.display.rotation (P5-18): as drawn, or half a turn.
export const DISPLAY_ROTATIONS: readonly DisplayRotation[] = [0, 180];
// BoxConfig.display.language (P5-21, docs/open-questions.md 4.23): the words on the screens.
// Without it the box draws Danish, the association's language.
export const DISPLAY_LANGUAGES: readonly DisplayLanguage[] = ["da", "en"];
export const DEFAULT_DISPLAY_LANGUAGE: DisplayLanguage = "da";

// The wizard's choice: the language of the browser that runs it — a tag starting with `da`
// gives Danish, anything else English. The first of the browser's languages is the one.
export function displayLanguageFor(browserLanguages: readonly string[]): DisplayLanguage {
  const first = browserLanguages[0];
  return first !== undefined && first.toLowerCase().startsWith("da") ? "da" : "en";
}

// The UPS (P5-13, P5-20): the one choice Settings → Box → Power offers. The Geekworm X1202 and
// the DFRobot FIT0992 hold GPIO 6 high while their input has power; "other or none" is no pin
// (`null`: mains or battery is told from the charge's trend). A pin set by hand that is neither
// is `custom`: shown, never offered as a number, and kept as it is.
export const UPS_LOSS_GPIO = 6;
export type UpsChoice = "signal" | "none" | "custom";

export function upsChoice(power: BoxConfig["power"]): UpsChoice {
  const pin = power?.lossGpio;
  // Without the block (or the field) the image's default applies: GPIO 6.
  if (pin === undefined || pin === UPS_LOSS_GPIO) {
    return "signal";
  }
  return pin === null ? "none" : "custom";
}

// The pin set by hand, or null when the configuration holds one of the two choices.
export function customGpio(power: BoxConfig["power"]): number | null {
  return upsChoice(power) === "custom" ? (power?.lossGpio ?? null) : null;
}

// The power block with the operator's choice; `custom` puts back the pin that was read.
export function withUps(
  power: BoxConfig["power"],
  choice: UpsChoice,
  readCustom: number | null,
): BoxConfig["power"] {
  switch (choice) {
    case "signal":
      return { ...power, lossGpio: UPS_LOSS_GPIO };
    case "none":
      return { ...power, lossGpio: null };
    default:
      return readCustom === null ? power : { ...power, lossGpio: readCustom };
  }
}

export const DEFAULT_TIMEZONE = "Europe/Copenhagen";
export const DEFAULT_DOMAIN = "bcentral.dk";

// The length and the alphabet alone, so the sentence under the field says which half of the
// contract's pattern the value misses.
// eslint-disable-next-line no-control-regex -- the contract's control characters
const SSID_SHAPE = /^[^\x00-\x1F\x7F]{1,32}$/;
const PASSPHRASE_SHAPE = /^[\x20-\x7E]{8,63}$/;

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
  if (!SSID_SHAPE.test(value) || utf8Bytes(value) > SSID_MAX_BYTES) {
    return "ssid";
  }
  return SSID_PATTERN.test(value) ? null : "ssidUnsafe";
}

export function checkPassphrase(value: string): string | null {
  if (!PASSPHRASE_SHAPE.test(value)) {
    return "passphrase";
  }
  return PASSPHRASE_PATTERN.test(value) ? null : "passphraseUnsafe";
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

export function checkCertEmail(value: string): string | null {
  return value.length <= CERT_EMAIL_MAX && CERT_EMAIL_PATTERN.test(value) ? null : "certEmail";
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
  // Optional (P5-02): the contact address on the box's Let's Encrypt account; empty: none.
  certEmail: string;
  timezone: string;
  sshEnabled: boolean;
  sshKey: string;
  // The e-paper panel (P5-13): the model fitted and whether a press shows the wifi's QR code.
  displayModel: DisplayModel;
  displayShowWifiQr: boolean;
  // Which way up the panel sits (P5-18), chosen on Settings → Box → Display since P5-20.
  displayRotation: DisplayRotation;
  // The words on the screens (P5-21): set by the wizard from the browser's language, changed
  // on Settings → Box → Display.
  displayLanguage: DisplayLanguage;
  // The blocks no field binds to (the update repository, P5-11; the backup key's public half
  // and the retention, P5-12; the UPS's power-loss pin, P5-13 — set through `withUps` by the
  // Power card since P5-20), carried from the read to the save so that an Apply of any card
  // does not drop them: PUT /box/config replaces the whole configuration.
  kept: Pick<BoxConfig, "updates" | "backups" | "power">;
}

export function emptyDrafts(
  timezone = DEFAULT_TIMEZONE,
  displayLanguage: DisplayLanguage = DEFAULT_DISPLAY_LANGUAGE,
): ConfigDrafts {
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
    certEmail: "",
    timezone,
    sshEnabled: false,
    sshKey: "",
    displayModel: "none",
    displayShowWifiQr: true,
    displayRotation: 0,
    displayLanguage,
    kept: {},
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
    certEmail: config.certificate.email ?? "",
    timezone: config.timezone,
    sshEnabled: config.ssh?.enabled ?? false,
    sshKey: config.ssh?.authorizedKey ?? "",
    displayModel: config.display?.model ?? "none",
    displayShowWifiQr: config.display?.showWifiQr ?? true,
    displayRotation: config.display?.rotation === 180 ? 180 : 0,
    displayLanguage: config.display?.language === "en" ? "en" : DEFAULT_DISPLAY_LANGUAGE,
    kept: {
      ...(config.updates === undefined ? {} : { updates: config.updates }),
      ...(config.backups === undefined ? {} : { backups: config.backups }),
      ...(config.power === undefined ? {} : { power: config.power }),
    },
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

// `wifiAdapter` is the status's word on the UPLINK port (P5-32): false refuses the kind wifi —
// the Pi's built-in wifi is never the uplink, so the agent would refuse it too. Unknown (no
// status yet) refuses nothing.
export function checkUplink(drafts: ConfigDrafts, wifiAdapter?: boolean): Faults {
  const faults: Faults = {};
  if (drafts.uplinkKind === "wifi" && wifiAdapter === false) {
    faults.uplinkKind = "noWifiAdapter";
  }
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

// The token is required for a provider that uses one when none is stored yet; the e-mail is
// optional with every provider.
export function checkCertificate(drafts: ConfigDrafts, tokenStored: boolean): Faults {
  const faults: Faults = {};
  const email = drafts.certEmail === "" ? null : checkCertEmail(drafts.certEmail);
  if (email !== null) {
    faults.certEmail = email;
  }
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
    ...drafts.kept,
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
  if (drafts.certEmail !== "") {
    config.certificate.email = drafts.certEmail;
  }
  if (drafts.sshEnabled && drafts.sshKey !== "") {
    config.ssh = { enabled: true, authorizedKey: drafts.sshKey };
  }
  // The display block always (P5-21): it names the language the screens speak, which the wizard
  // chose from the browser. The rotation is named only when it is not the default (P5-18).
  config.display = {
    model: drafts.displayModel,
    showWifiQr: drafts.displayShowWifiQr,
    language: drafts.displayLanguage,
  };
  if (drafts.displayRotation !== 0) {
    config.display.rotation = drafts.displayRotation;
  }
  return config;
}
