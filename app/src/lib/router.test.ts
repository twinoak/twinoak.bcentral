import { describe, expect, it } from "vitest";
import { hashFor, parseHash } from "./router.svelte.ts";

describe("hash routing", () => {
  // Acceptance (P2-02): there is no home page; `/#/` renders the journal.
  it("the root, no hash and an unknown hash open the journal", () => {
    expect(parseHash("#/")).toBe("journal");
    expect(parseHash("")).toBe("journal");
    expect(parseHash("#")).toBe("journal");
    expect(parseHash("#/home")).toBe("journal");
    expect(parseHash("#/send")).toBe("journal");
  });

  it("every screen round-trips through hashFor", () => {
    for (const route of [
      "settings",
      "journal",
      "queue",
      "register",
      "printRegister",
      "radio",
      "print",
      "handover",
      "styleguide",
      "portal",
      "box",
      "boxStatus",
      "cards",
      "board",
    ] as const) {
      expect(parseHash(hashFor(route))).toBe(route);
    }
    expect(hashFor("printRegister")).toBe("#/register/print");
    // The box portal (P4-10).
    expect(hashFor("boxStatus")).toBe("#/box/status");
    expect(hashFor("cards")).toBe("#/box/cards");
    expect(parseHash("#/box")).toBe("box");
  });

  // The board (P4-13) is the one route with a query: the size for the room.
  it("the board keeps its size query", () => {
    expect(parseHash("#/board")).toBe("board");
    expect(parseHash("#/board?size=xl")).toBe("board");
    expect(parseHash("#/boards")).toBe("journal");
    expect(parseHash("#/journal?size=xl")).toBe("journal");
  });
});
