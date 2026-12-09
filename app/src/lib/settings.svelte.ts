// Device-local settings in localStorage. Since P4-06 the device id is not minted here: a
// browser becomes a device when a hub enrols it (`POST /auth/enroll` answers with the id,
// lib/deviceKey.ts holds the key), and the id is kept here with the origin the key belongs
// to. Every journal entry made here carries that id as deviceId (contract/journal.schema.json);
// until the browser is enrolled nothing is recorded.

import { readStorage, writeStorage } from "./storage.ts";

export interface Settings {
  operatorName: string;
  // The device id the hub minted at enrolment; "" until then.
  deviceId: string;
  // The origin the device key and id belong to (the hub the app was loaded from), or null.
  enrolledOn: string | null;
  // The name this device was enrolled under ("Thomas' iPad", "Chrome on Windows").
  deviceName: string;
  // Hubs the staff named by hand, below the announced list (contract/sync-protocol.md,
  // "Client failover"), one origin each.
  additionalHubs: string[];
  // After how long without a word from a radio the handover's "quiet radios" list and the
  // register's last-heard flag it. The hub's own blind time is the hub's (`/radio/state`).
  blindAfterMinutes: number;
  // The type size (P1-09): normal is the 16 px base, large and largest scale everything up
  // (app.css). Applied at once, kept across reloads.
  fontSize: FontSize;
  // High contrast (P1-09): black on white, no greys, no tinted rows (app.css).
  highContrast: boolean;
}

export type FontSize = "normal" | "large" | "largest";
export const FONT_SIZES: readonly FontSize[] = ["normal", "large", "largest"];
export const DEFAULT_FONT_SIZE: FontSize = "normal";

export const STORAGE_KEY = "bcentral.settings";
export const DEFAULT_BLIND_AFTER_MINUTES = 15;

function isFontSize(value: unknown): value is FontSize {
  return typeof value === "string" && (FONT_SIZES as readonly string[]).includes(value);
}

function positiveInteger(value: unknown, fallback: number, max = Number.MAX_SAFE_INTEGER): number {
  return typeof value === "number" && Number.isInteger(value) && value >= 1 && value <= max
    ? value
    : fallback;
}

// Same pattern as $defs/ulid in contract/journal.schema.json.
export const ULID_PATTERN = /^[0-9A-HJKMNP-TV-Z]{26}(?![\s\S])/;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function parseStored(raw: string | null): Record<string, unknown> {
  if (raw === null) {
    return {};
  }
  try {
    const parsed: unknown = JSON.parse(raw);
    return isRecord(parsed) ? parsed : {};
  } catch {
    return {};
  }
}

function origins(value: unknown): string[] {
  if (!Array.isArray(value)) {
    return [];
  }
  return value.filter((item): item is string => typeof item === "string" && item.trim() !== "");
}

function load(): Settings {
  const stored = parseStored(readStorage(STORAGE_KEY));
  const storedDeviceId = stored["deviceId"];
  const enrolledOn = typeof stored["enrolledOn"] === "string" ? stored["enrolledOn"] : null;
  // A device id without the origin it was enrolled on is one an earlier version minted by
  // itself; it was never a device on any hub and is dropped.
  const deviceId =
    enrolledOn !== null && typeof storedDeviceId === "string" && ULID_PATTERN.test(storedDeviceId)
      ? storedDeviceId
      : "";
  return {
    operatorName: typeof stored["operatorName"] === "string" ? stored["operatorName"] : "",
    deviceId,
    enrolledOn: deviceId === "" ? null : enrolledOn,
    deviceName: typeof stored["deviceName"] === "string" ? stored["deviceName"] : "",
    additionalHubs: origins(stored["additionalHubs"]),
    blindAfterMinutes: positiveInteger(stored["blindAfterMinutes"], DEFAULT_BLIND_AFTER_MINUTES),
    fontSize: isFontSize(stored["fontSize"]) ? stored["fontSize"] : DEFAULT_FONT_SIZE,
    highContrast: stored["highContrast"] === true,
  };
}

function persist(value: Settings): void {
  writeStorage(STORAGE_KEY, JSON.stringify(value));
}

export const settings: Settings = $state(load());

export function updateSettings(patch: Partial<Omit<Settings, "deviceId" | "enrolledOn">>): void {
  if (patch.operatorName !== undefined) {
    settings.operatorName = patch.operatorName;
  }
  if (patch.deviceName !== undefined) {
    settings.deviceName = patch.deviceName;
  }
  if (patch.additionalHubs !== undefined) {
    settings.additionalHubs = [...patch.additionalHubs];
  }
  if (patch.blindAfterMinutes !== undefined) {
    settings.blindAfterMinutes = patch.blindAfterMinutes;
  }
  if (patch.fontSize !== undefined) {
    settings.fontSize = patch.fontSize;
  }
  if (patch.highContrast !== undefined) {
    settings.highContrast = patch.highContrast;
  }
  persist(settings);
}

// The hub enrolled this browser (P4-06): the id it minted and the origin the key belongs to.
// The one write of the device id; a re-enrolment (a re-created key) replaces it.
export function setEnrolled(deviceId: string, origin: string, deviceName: string): void {
  settings.deviceId = deviceId;
  settings.enrolledOn = origin;
  settings.deviceName = deviceName;
  persist(settings);
}

// The operator name is required before anything else can be done.
export function hasOperatorName(): boolean {
  return settings.operatorName.trim() !== "";
}

// Whether this browser is a device: enrolled on a hub, with an id to stamp entries with.
export function isEnrolled(): boolean {
  return settings.deviceId !== "";
}
