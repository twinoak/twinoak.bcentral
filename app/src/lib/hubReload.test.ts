// When a page has to be loaded again to reach a hub (P5-16): the browser refused the page a hub
// of its list. Each hub is asked about once; the Reload button always reloads; the board's own
// reload waits for a fresh document and happens once per hub, so it cannot loop.

import { describe, expect, it } from "vitest";
import { createHubReload, refusedOrigin, type HubReloadDeps } from "./hubReload.svelte.ts";

const NET = "https://hub.bcentral.dk";
const OTHER = "https://other.bcentral.dk";

function rig(options: { origins?: string[]; reloadedFor?: string[]; fresh?: boolean | "throws" }) {
  const state = {
    origins: options.origins ?? [],
    reloadedFor: options.reloadedFor ?? [],
    fresh: options.fresh ?? true,
    probes: [] as string[],
    order: [] as string[],
  };
  const deps: HubReloadDeps = {
    origins: () => state.origins,
    probe: (origin) => {
      state.probes.push(origin);
    },
    readReloadedFor: () => state.reloadedFor,
    writeReloadedFor: (origins) => {
      state.reloadedFor = [...origins];
      state.order.push(`reloadedFor=${origins.join(",")}`);
    },
    refreshDocument: async () => {
      state.order.push("refresh");
      if (state.fresh === "throws") {
        throw new TypeError("Failed to fetch");
      }
      return state.fresh;
    },
    reloadPage: () => {
      state.order.push("reload");
    },
  };
  return { state, reload: createHubReload(deps) };
}

describe("the reload a new hub needs (P5-16)", () => {
  it("each hub of the list is asked about once per page load, when it enters the list", () => {
    const { state, reload } = rig({ origins: [] });
    reload.check();
    expect(state.probes).toEqual([]);
    state.origins = [NET];
    reload.check();
    reload.check();
    expect(state.probes).toEqual([NET]);
    state.origins = [NET, OTHER];
    reload.check();
    expect(state.probes).toEqual([NET, OTHER]);
  });

  it("not needed while the browser refuses nothing: a hub that answers, or one that is away", () => {
    const { reload } = rig({ origins: [NET] });
    reload.check();
    expect(reload.needed()).toBe(false);
  });

  it("needed once the browser has refused a hub of the list, until the page is loaded again", () => {
    const { state, reload } = rig({ origins: [NET] });
    reload.check();
    reload.refused(NET);
    reload.refused(NET);
    expect(reload.needed()).toBe(true);
    // A refusal of something that is no hub of the list (an image, a hub since unpaired) asks
    // for nothing.
    const other = rig({ origins: [NET] });
    other.reload.refused(OTHER);
    expect(other.reload.needed()).toBe(false);
    state.origins = [];
    expect(reload.needed()).toBe(false);
  });

  it("the browser's report: the origin of a connect-src refusal, nothing for any other directive", () => {
    const blockedURI = `${NET}/.well-known/bcentral-hub.json`;
    expect(refusedOrigin({ effectiveDirective: "connect-src", blockedURI })).toBe(NET);
    expect(refusedOrigin({ effectiveDirective: "connect-src", blockedURI: NET })).toBe(NET);
    expect(refusedOrigin({ effectiveDirective: "script-src-elem", blockedURI })).toBeNull();
    expect(refusedOrigin({ effectiveDirective: "connect-src", blockedURI: "inline" })).toBeNull();
  });

  it("the Reload button: the document is fetched afresh first, then the page is loaded again", async () => {
    const { state, reload } = rig({ origins: [NET] });
    reload.refused(NET);
    await reload.reload();
    expect(state.order).toEqual(["refresh", `reloadedFor=${NET}`, "reload"]);
  });

  it("the Reload button reloads also when the document could not be fetched", async () => {
    for (const fresh of [false, "throws"] as const) {
      const { state, reload } = rig({ origins: [NET], fresh });
      reload.refused(NET);
      await reload.reload();
      expect(state.order).toEqual(["refresh", `reloadedFor=${NET}`, "reload"]);
    }
  });

  it("the board's reload: only once the document is fresh, so a hub that is away means waiting", async () => {
    const { state, reload } = rig({ origins: [NET], fresh: false });
    reload.refused(NET);
    expect(await reload.reloadWhenFresh()).toBe(false);
    expect(await reload.reloadWhenFresh()).toBe(false);
    expect(state.order).toEqual(["refresh", "refresh"]);
    expect(reload.needed()).toBe(true);
    // The hub answers again: one reload.
    state.fresh = true;
    expect(await reload.reloadWhenFresh()).toBe(true);
    expect(state.order.slice(2)).toEqual(["refresh", `reloadedFor=${NET}`, "reload"]);
  });

  it("the board reloads itself once per hub: still refused after the reload means no second one, and a new hub means one more", async () => {
    // The page loaded after the board's reload, and the browser still refuses the hub.
    const { state, reload } = rig({ origins: [NET], reloadedFor: [NET] });
    reload.refused(NET);
    expect(reload.needed()).toBe(true);
    expect(await reload.reloadWhenFresh()).toBe(false);
    expect(state.order).toEqual([]);
    // Another hub is refused too: that is new.
    state.origins = [NET, OTHER];
    reload.refused(OTHER);
    expect(await reload.reloadWhenFresh()).toBe(true);
    expect(state.order).toEqual(["refresh", `reloadedFor=${NET},${OTHER}`, "reload"]);
    // With nothing refused the board asks for nothing.
    const calm = rig({ origins: [NET] });
    expect(await calm.reload.reloadWhenFresh()).toBe(false);
    expect(calm.state.order).toEqual([]);
  });

  it("stuck: the board's reload is spent and the browser still refuses the hub (P5-23)", async () => {
    // Nothing refused, and a hub refused that the board has not reloaded for yet: not stuck.
    const calm = rig({ origins: [NET], reloadedFor: [NET] });
    expect(calm.reload.stuck()).toBe(false);
    const { state, reload } = rig({ origins: [NET] });
    reload.refused(NET);
    expect(reload.stuck()).toBe(false);
    // The board reloads; on the page after it the browser refuses the same hub again.
    expect(await reload.reloadWhenFresh()).toBe(true);
    const after = rig({ origins: [NET], reloadedFor: state.reloadedFor });
    expect(after.reload.stuck()).toBe(false);
    after.reload.refused(NET);
    expect(after.reload.stuck()).toBe(true);
    expect(await after.reload.reloadWhenFresh()).toBe(false);
    // A second hub the board has not reloaded for: one more reload is due, so not stuck.
    after.state.origins = [NET, OTHER];
    after.reload.refused(OTHER);
    expect(after.reload.stuck()).toBe(false);
    // A hub that left the list is no longer waited for.
    const gone = rig({ origins: [], reloadedFor: [NET] });
    gone.reload.refused(NET);
    expect(gone.reload.stuck()).toBe(false);
  });

  it("two presses are one reload", async () => {
    const { state, reload } = rig({ origins: [NET] });
    reload.refused(NET);
    const first = reload.reload();
    const second = reload.reload();
    await first;
    await second;
    expect(state.order.filter((step) => step === "reload")).toHaveLength(1);
  });
});
