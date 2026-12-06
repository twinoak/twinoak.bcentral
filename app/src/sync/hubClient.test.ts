// One hub over HTTP (P4-06), the rule P4-10 added and P4-18 pins (its report's follow-up): a
// 4xx is an answer (HubRequestError with the hub's code); a 5xx is a failure the failover rule
// counts (HubUnreachableError) — unless the hub itself answered it with one of its codes about
// something else (501 not_a_box, 502 peer_unreachable, 503 no_radio_here / setup_mode, 504
// agent_timeout), which is an answer too; 500 and 503 store_unavailable stay failures, as does
// anything that is not JSON or has no body.

import { describe, expect, it } from "vitest";
import {
  CSRF_HEADER,
  createHubClient,
  HubRequestError,
  HubUnreachableError,
  type FetchLike,
} from "./hubClient.ts";

function answering(status: number, body: unknown | null, headers: Record<string, string> = {}) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch: FetchLike = async (url, init) => {
    calls.push({ url, init });
    if (body === null) {
      return new Response(null, { status, headers });
    }
    return new Response(typeof body === "string" ? body : JSON.stringify(body), {
      status,
      headers: { "Content-Type": "application/json", ...headers },
    });
  };
  return { fetch, calls };
}

async function outcome(status: number, body: unknown | null): Promise<unknown> {
  const client = createHubClient("https://gvf.box.bcentral.dk/", answering(status, body));
  try {
    return await client.get("/box/status");
  } catch (error) {
    return error;
  }
}

describe("the hub client's two errors", () => {
  it("a 4xx with the hub's error body is an answer with its code and details", async () => {
    const refused = await outcome(403, {
      code: "presence_required",
      message: "Press the button.",
      details: { pointer: "" },
    });
    expect(refused).toBeInstanceOf(HubRequestError);
    expect((refused as HubRequestError).status).toBe(403);
    expect((refused as HubRequestError).code).toBe("presence_required");
    expect((refused as HubRequestError).details).toEqual({ pointer: "" });
    const gone = await outcome(404, { code: "not_found", message: "No such id." });
    expect((gone as HubRequestError).code).toBe("not_found");
  });

  it("a 5xx with the hub's own code about something else is an answer, not a failure", async () => {
    for (const [status, code] of [
      [501, "not_a_box"],
      [501, "not_implemented"],
      [502, "peer_unreachable"],
      [503, "no_radio_here"],
      [503, "setup_mode"],
      [504, "agent_timeout"],
    ] as const) {
      const answer = await outcome(status, { code, message: code });
      expect(answer, `${String(status)} ${code}`).toBeInstanceOf(HubRequestError);
      expect((answer as HubRequestError).status).toBe(status);
      expect((answer as HubRequestError).code).toBe(code);
    }
  });

  it("500, store_unavailable, a 5xx without a body, and anything that is not JSON are failures", async () => {
    expect(await outcome(500, { code: "contract_violation", message: "x" })).toBeInstanceOf(
      HubUnreachableError,
    );
    expect(await outcome(503, { code: "store_unavailable", message: "x" })).toBeInstanceOf(
      HubUnreachableError,
    );
    expect(await outcome(502, null)).toBeInstanceOf(HubUnreachableError);
    expect(await outcome(502, "<html>Bad Gateway</html>")).toBeInstanceOf(HubUnreachableError);
    expect(await outcome(200, "<!doctype html>")).toBeInstanceOf(HubUnreachableError);
    // A 4xx without the error body is not a hub either (a captive portal's 403 page).
    expect(await outcome(403, "<html>blocked</html>")).toBeInstanceOf(HubUnreachableError);
  });

  it("a network error is a failure that keeps its cause", async () => {
    const client = createHubClient("https://gvf.box.bcentral.dk", {
      fetch: async () => {
        throw new TypeError("Failed to fetch");
      },
    });
    const failed = await client.get("/healthz").catch((error: unknown) => error);
    expect(failed).toBeInstanceOf(HubUnreachableError);
    expect((failed as HubUnreachableError).cause).toBeInstanceOf(TypeError);
  });

  it("204 and an empty 202 are null answers; the CSRF header and the cookies go on every call", async () => {
    const empty = answering(202, null);
    const client = createHubClient("https://gvf.box.bcentral.dk", empty);
    expect(await client.post("/box/reboot")).toBeNull();
    expect(empty.calls[0]?.url).toBe("https://gvf.box.bcentral.dk/box/reboot");
    expect((empty.calls[0]?.init.headers as Record<string, string>)[CSRF_HEADER]).toBe("1");
    expect(empty.calls[0]?.init.credentials).toBe("include");
    expect(empty.calls[0]?.init.body).toBe("{}");
    const noContent = answering(204, null);
    expect(
      await createHubClient("https://x.example", noContent).delete("/admin/devices/1"),
    ).toBeNull();
    expect(noContent.calls[0]?.init.method).toBe("DELETE");
    const got = answering(200, { ok: true });
    await createHubClient("https://x.example", got).get("/healthz");
    expect((got.calls[0]?.init.headers as Record<string, string>)[CSRF_HEADER]).toBeUndefined();
    expect(got.calls[0]?.init.body).toBeUndefined();
  });
});
