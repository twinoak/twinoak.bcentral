import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { readFileSync } from "node:fs";
import { fakeStorage } from "../test-support/fakeStorage.ts";

const STORAGE_NAME = "bcentral.settings";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";
const BOX = "https://gvf.box.bcentral.dk";

// The device id must be a ULID exactly as the contract defines one.
function contractUlidPattern(): RegExp {
  const text = readFileSync(
    new URL("../../../contract/journal.schema.json", import.meta.url),
    "utf8",
  );
  const schema = JSON.parse(text) as { $defs: { ulid: { pattern: string } } };
  return new RegExp(schema.$defs.ulid.pattern);
}

async function loadSettings() {
  vi.resetModules();
  return await import("./settings.svelte.ts");
}

describe("settings", () => {
  beforeEach(() => {
    vi.stubGlobal("localStorage", fakeStorage());
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("starts with defaults: no operator name, no device, no hubs by hand", async () => {
    const { settings, hasOperatorName, isEnrolled, DEFAULT_BLIND_AFTER_MINUTES } =
      await loadSettings();
    expect(settings.operatorName).toBe("");
    expect(settings.deviceId).toBe("");
    expect(settings.enrolledOn).toBeNull();
    expect(settings.deviceName).toBe("");
    expect(settings.additionalHubs).toEqual([]);
    expect(settings.blindAfterMinutes).toBe(15);
    expect(DEFAULT_BLIND_AFTER_MINUTES).toBe(15);
    expect(hasOperatorName()).toBe(false);
    expect(isEnrolled()).toBe(false);
  });

  it("the ULID pattern is the contract's; the device id is the hub's, set at enrolment (P4-06)", async () => {
    const { settings, ULID_PATTERN, setEnrolled, isEnrolled } = await loadSettings();
    expect(ULID_PATTERN.source).toBe(contractUlidPattern().source);
    setEnrolled(DEVICE, BOX, "Thomas' iPad");
    expect(settings.deviceId).toBe(DEVICE);
    expect(settings.enrolledOn).toBe(BOX);
    expect(settings.deviceName).toBe("Thomas' iPad");
    expect(isEnrolled()).toBe(true);
    const reloaded = await loadSettings();
    expect(reloaded.settings.deviceId).toBe(DEVICE);
    expect(reloaded.settings.enrolledOn).toBe(BOX);
  });

  it("drops a device id that no hub minted (an earlier version's own, with no origin)", async () => {
    localStorage.setItem(
      STORAGE_NAME,
      JSON.stringify({ deviceId: DEVICE, operatorName: "Thomas" }),
    );
    const { settings } = await loadSettings();
    expect(settings.deviceId).toBe("");
    expect(settings.enrolledOn).toBeNull();
    expect(settings.operatorName).toBe("Thomas");
  });

  it("persists updates across a reload", async () => {
    const first = await loadSettings();
    first.updateSettings({
      operatorName: "Thomas",
      additionalHubs: ["https://hub.example.org"],
      blindAfterMinutes: 30,
    });
    expect(first.hasOperatorName()).toBe(true);

    const second = await loadSettings();
    expect(second.settings.operatorName).toBe("Thomas");
    expect(second.settings.additionalHubs).toEqual(["https://hub.example.org"]);
    expect(second.settings.blindAfterMinutes).toBe(30);
  });

  it("treats a whitespace-only operator name as missing", async () => {
    const { updateSettings, hasOperatorName } = await loadSettings();
    updateSettings({ operatorName: "   " });
    expect(hasOperatorName()).toBe(false);
  });

  it("recovers from a damaged record with defaults", async () => {
    localStorage.setItem(STORAGE_NAME, "{not json");
    const { settings } = await loadSettings();
    expect(settings.operatorName).toBe("");
    expect(settings.deviceId).toBe("");
  });

  it("falls back to the default when the stored blind time is not a positive integer", async () => {
    localStorage.setItem(STORAGE_NAME, JSON.stringify({ blindAfterMinutes: 0 }));
    expect((await loadSettings()).settings.blindAfterMinutes).toBe(15);
    localStorage.setItem(STORAGE_NAME, JSON.stringify({ blindAfterMinutes: "20" }));
    expect((await loadSettings()).settings.blindAfterMinutes).toBe(15);
  });

  it("keeps only strings in the additional hubs", async () => {
    localStorage.setItem(
      STORAGE_NAME,
      JSON.stringify({ additionalHubs: ["https://a.example", 3, "", null] }),
    );
    expect((await loadSettings()).settings.additionalHubs).toEqual(["https://a.example"]);
    localStorage.setItem(STORAGE_NAME, JSON.stringify({ additionalHubs: "https://a.example" }));
    expect((await loadSettings()).settings.additionalHubs).toEqual([]);
  });

  it("defaults the text size to normal and high contrast to off", async () => {
    const { settings, DEFAULT_FONT_SIZE, FONT_SIZES } = await loadSettings();
    expect(settings.fontSize).toBe("normal");
    expect(DEFAULT_FONT_SIZE).toBe("normal");
    expect(FONT_SIZES).toEqual(["normal", "large", "largest"]);
    expect(settings.highContrast).toBe(false);
  });

  it("persists the text size and high contrast across a reload", async () => {
    const first = await loadSettings();
    first.updateSettings({ fontSize: "largest", highContrast: true });
    expect(first.settings.fontSize).toBe("largest");
    expect(first.settings.highContrast).toBe(true);

    const second = await loadSettings();
    expect(second.settings.fontSize).toBe("largest");
    expect(second.settings.highContrast).toBe(true);

    second.updateSettings({ fontSize: "large", highContrast: false });
    const third = await loadSettings();
    expect(third.settings.fontSize).toBe("large");
    expect(third.settings.highContrast).toBe(false);
  });

  it("falls back to normal size and no high contrast when the stored values are not valid", async () => {
    for (const bad of ["huge", 18, null, true]) {
      localStorage.setItem(STORAGE_NAME, JSON.stringify({ fontSize: bad, highContrast: "yes" }));
      const { settings } = await loadSettings();
      expect(settings.fontSize).toBe("normal");
      expect(settings.highContrast).toBe(false);
    }
  });

  it("drops a stored device id that is not a ULID, origin or not", async () => {
    localStorage.setItem(STORAGE_NAME, JSON.stringify({ deviceId: "not-a-ulid", enrolledOn: BOX }));
    const { settings } = await loadSettings();
    expect(settings.deviceId).toBe("");
    expect(settings.enrolledOn).toBeNull();
  });
});
