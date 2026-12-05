import { describe, expect, it } from "vitest";
import { canonicalJson, newerWins } from "./canonical.ts";

describe("canonicalJson (RFC 8785)", () => {
  it("sorts members by code point and writes no whitespace", () => {
    expect(canonicalJson({ b: 1, a: "x", Z: true })).toBe('{"Z":true,"a":"x","b":1}');
  });

  it("recurses into arrays and objects and drops undefined members", () => {
    expect(canonicalJson({ list: [{ y: 2, x: 1 }, null], gone: undefined })).toBe(
      '{"list":[{"x":1,"y":2},null]}',
    );
  });

  it("agrees with the hub on a register entry", () => {
    const entry = {
      updatedAt: "2026-10-28T18:05:00Z",
      label: "Hans",
      id: "01JB8ZK3QX9V2M4N6P8R0T2W50",
      createdAt: "2026-10-28T18:00:00Z",
      createdOnDevice: "01JB8ZK3QX9V2M4N6P8R0T2W4Y",
    };
    expect(canonicalJson(entry)).toBe(
      '{"createdAt":"2026-10-28T18:00:00Z","createdOnDevice":"01JB8ZK3QX9V2M4N6P8R0T2W4Y","id":"01JB8ZK3QX9V2M4N6P8R0T2W50","label":"Hans","updatedAt":"2026-10-28T18:05:00Z"}',
    );
  });
});

describe("newerWins", () => {
  const held = { id: "A", label: "Hans", updatedAt: "2026-10-28T18:05:00Z" };

  it("a later updatedAt wins, an earlier one loses", () => {
    expect(newerWins({ ...held, updatedAt: "2026-10-28T18:06:00Z" }, held)).toBe(true);
    expect(newerWins({ ...held, updatedAt: "2026-10-28T18:04:00Z" }, held)).toBe(false);
  });

  it("on the same instant the canonical form that sorts higher wins, both ways", () => {
    // '…"label":"Peter"…' sorts above '…"label":"Hans"…' (P > H); the rule is the same on
    // every peer, so both keep Peter.
    const other = { ...held, label: "Peter" };
    expect(newerWins(other, held)).toBe(true);
    expect(newerWins(held, other)).toBe(false);
    // A space (0x20) sorts below a quote (0x22): "Hans Jensen" loses to "Hans".
    expect(newerWins({ ...held, label: "Hans Jensen" }, held)).toBe(false);
  });

  it("an equal object never replaces itself; spellings of the instant compare as instants", () => {
    expect(newerWins(held, { ...held })).toBe(false);
    expect(newerWins({ ...held, updatedAt: "2026-10-28T18:05:00+00:00" }, held)).toBe(
      "2026-10-28T18:05:00+00:00" > held.updatedAt,
    );
  });
});
