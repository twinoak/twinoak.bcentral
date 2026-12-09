import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import {
  assertValid,
  validateEnvelope,
  validateIncident,
  validateJournalEntry,
  validateRegisterEntry,
  ValidationError,
} from "./schema.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";

describe("contract schema validators", () => {
  it("accept contract/examples/walkthrough.json and each object in it", () => {
    const walkthrough = loadWalkthrough();
    expect(validateEnvelope(walkthrough)).toBe(true);
    for (const incident of walkthrough.incidents) {
      expect(validateIncident(incident)).toBe(true);
    }
    for (const entry of walkthrough.register) {
      expect(validateRegisterEntry(entry)).toBe(true);
    }
    for (const entry of walkthrough.entries) {
      expect(validateJournalEntry(entry)).toBe(true);
    }
  });

  it("reject an envelope with the wrong format, version or an unknown property", () => {
    const walkthrough = loadWalkthrough();
    expect(validateEnvelope({ ...walkthrough, format: "journal" })).toBe(false);
    expect(validateEnvelope({ ...walkthrough, version: 2 })).toBe(false);
    expect(validateEnvelope({ ...walkthrough, extra: true })).toBe(false);
    expect(validateEnvelope({ ...walkthrough, exportedAt: "yesterday" })).toBe(false);
  });

  it("allow batchId on a message_out only (P1-01)", () => {
    const walkthrough = loadWalkthrough();
    const batchId = "01JB8ZK3QX9V2M4N6P8R0T2X10";
    const byType = (type: string) => walkthrough.entries.find((e) => e.type === type);
    expect(validateJournalEntry({ ...byType("message_out"), batchId })).toBe(true);
    expect(validateJournalEntry({ ...byType("message_out"), batchId: "batch-1" })).toBe(false);
    expect(validateJournalEntry({ ...byType("note"), batchId })).toBe(false);
    expect(validateJournalEntry({ ...byType("message_in"), batchId })).toBe(false);
    expect(validateJournalEntry({ ...byType("status_change"), batchId })).toBe(false);
    expect(validateJournalEntry({ ...byType("correction"), batchId })).toBe(false);
  });

  it("a message_out is the text as typed on every transport; a batch is the radio's only (P3-07, text protocol v2)", () => {
    const walkthrough = loadWalkthrough();
    const mesh = walkthrough.entries.find(
      (e) => e.type === "message_out" && e.transport === "mesh",
    );
    const courier = walkthrough.entries.find(
      (e) => e.type === "message_out" && e.transport === "courier",
    );
    expect(mesh?.text).toBe("Meld status for Nørregade");
    expect(validateJournalEntry(mesh)).toBe(true);
    expect(validateJournalEntry(courier)).toBe(true);
    // Nothing is numbered: a property the schema does not know is refused on any entry.
    expect(validateJournalEntry({ ...mesh, number: 1 })).toBe(false);
    for (const transport of ["phone", "courier", "verbal"]) {
      expect(validateJournalEntry({ ...courier, transport })).toBe(true);
      expect(
        validateJournalEntry({ ...courier, transport, batchId: "01JB8ZK3QX9V2M4N6P8R0T2X10" }),
        transport,
      ).toBe(false);
    }
    // The walkthrough's courier record has no status change referring to it, only a point.
    const referring = walkthrough.entries.filter((e) => e.refersTo === courier?.id);
    expect(referring.map((e) => e.type)).toEqual(["point"]);
  });

  it("the status chain is sent, delivered, given_up (and the incident's and the points' closed / reopened): nothing else (text protocol v2)", () => {
    const walkthrough = loadWalkthrough();
    const sent = walkthrough.entries.find(
      (e) => e.type === "status_change" && e.newStatus === "sent",
    );
    expect(validateJournalEntry(sent)).toBe(true);
    for (const newStatus of ["pending", "sent", "delivered", "given_up", "closed", "reopened"]) {
      expect(validateJournalEntry({ ...sent, newStatus }), newStatus).toBe(true);
    }
    for (const newStatus of ["confirmed", "acknowledged", "lost", ""]) {
      expect(validateJournalEntry({ ...sent, newStatus }), newStatus).toBe(false);
    }
  });

  it("allow drill: true on an incident and nothing but a boolean (P1-05)", () => {
    const [incident] = loadWalkthrough().incidents;
    expect(validateIncident({ ...incident, drill: true })).toBe(true);
    expect(validateIncident({ ...incident, drill: false })).toBe(true);
    expect(validateIncident(incident)).toBe(true);
    expect(validateIncident({ ...incident, drill: "yes" })).toBe(false);
    expect(validateIncident({ ...incident, drill: 1 })).toBe(false);
  });

  it("allow refersTo on a message_out (a reply, P1-02) as the schema already did", () => {
    const walkthrough = loadWalkthrough();
    const out = walkthrough.entries.find((e) => e.type === "message_out");
    const incomingId = walkthrough.entries.find((e) => e.type === "message_in")?.id;
    expect(validateJournalEntry({ ...out, refersTo: incomingId })).toBe(true);
    expect(validateJournalEntry({ ...out, refersTo: "not-a-ulid" })).toBe(false);
  });

  it("allow a point with refersTo and text only, and closed / reopened referring to it (P3-05)", () => {
    const walkthrough = loadWalkthrough();
    const note = walkthrough.entries.find((e) => e.type === "note");
    const base = {
      id: "01JB8ZK3QX9V2M4N6P8R0T2X20",
      incidentId: walkthrough.incidents[0]?.id,
      deviceId: walkthrough.deviceId,
      deviceSeq: 20,
      timestamp: "2026-10-28T19:50:00Z",
      clockTrust: "manual",
      operator: "Thomas",
    };
    const point = { ...base, type: "point", refersTo: note?.id, text: "Ring til forsyningen igen" };
    expect(validateJournalEntry(point)).toBe(true);
    expect(validateJournalEntry({ ...point, text: undefined })).toBe(false);
    expect(validateJournalEntry({ ...point, refersTo: undefined })).toBe(false);
    for (const extra of [
      { transport: "phone" },
      { counterpartyId: walkthrough.register[0]?.id },
      { assigned: true },
      { batchId: "01JB8ZK3QX9V2M4N6P8R0T2X10" },
      { newStatus: "closed" },
      { dedupeKey: "0".repeat(64) },
    ]) {
      expect(validateJournalEntry({ ...point, ...extra }), JSON.stringify(extra)).toBe(false);
    }
    const closed = {
      ...base,
      id: "01JB8ZK3QX9V2M4N6P8R0T2X21",
      deviceSeq: 21,
      type: "status_change",
      refersTo: point.id,
      newStatus: "closed",
      text: "Forsyningen ringede tilbage",
    };
    expect(validateJournalEntry(closed)).toBe(true);
    expect(validateJournalEntry({ ...closed, newStatus: "reopened", text: undefined })).toBe(true);
    expect(
      validateEnvelope({ ...walkthrough, entries: [...walkthrough.entries, point, closed] }),
    ).toBe(true);
  });

  it("check the date-time format", () => {
    const [entry] = loadWalkthrough().entries;
    expect(validateJournalEntry({ ...entry, timestamp: "2026-10-28 19:00" })).toBe(false);
    expect(validateJournalEntry({ ...entry, timestamp: "2026-10-28T19:00:00+02:00" })).toBe(true);
    expect(validateJournalEntry({ ...entry, timestamp: "2026-10-28T19:00:00.000Z" })).toBe(true);
  });

  it("refuse control characters in what people read; tab and line ends in text and notes only (P5-02)", () => {
    const walkthrough = loadWalkthrough();
    const [contact] = walkthrough.register;
    const note = walkthrough.entries.find((e) => e.type === "note");
    for (const field of ["label", "person", "phone", "street", "role"]) {
      expect(validateRegisterEntry({ ...contact, [field]: "Hans Jensen" })).toBe(true);
      for (const bad of ["Hans\u0007", "Hans\u001b[31m", "Hans\u0000", "Hans\u007f"]) {
        expect(validateRegisterEntry({ ...contact, [field]: bad })).toBe(false);
      }
      // A single line: no tab, no line end — not even as the last character.
      for (const bad of ["Hans\tJensen", "Hans\nJensen", "Hans\r\nJensen", "Hans\n"]) {
        expect(validateRegisterEntry({ ...contact, [field]: bad })).toBe(false);
      }
    }
    expect(validateRegisterEntry({ ...contact, notes: "nøgle hos naboen\n\tring først\r\n" })).toBe(
      true,
    );
    expect(validateRegisterEntry({ ...contact, notes: "nøgle\u0008" })).toBe(false);
    expect(validateJournalEntry({ ...note, text: "Vand i kælderen\nnr. 4\t(stor pumpe)" })).toBe(
      true,
    );
    expect(validateJournalEntry({ ...note, text: "Vand\u0007 i kælderen" })).toBe(false);
    expect(validateJournalEntry({ ...note, text: "Vand\u000b i kælderen" })).toBe(false);
    expect(validateJournalEntry({ ...note, operator: "Anne Æ. Østergård" })).toBe(true);
    expect(validateJournalEntry({ ...note, operator: "Anne\n" })).toBe(false);
    expect(validateJournalEntry({ ...note, operator: "An\tne" })).toBe(false);
    expect(validateJournalEntry({ ...note, operator: "Anne\u009b" })).toBe(true);
  });

  it("assertValid throws a ValidationError that names what failed", () => {
    const [entry] = loadWalkthrough().entries;
    expect(() => assertValid(validateJournalEntry, entry, "journalEntry")).not.toThrow();
    let caught: unknown;
    try {
      assertValid(validateJournalEntry, { ...entry, operator: "" }, "journalEntry");
    } catch (error) {
      caught = error;
    }
    expect(caught).toBeInstanceOf(ValidationError);
    if (caught instanceof ValidationError) {
      expect(caught.message).toContain("journalEntry");
      expect(caught.message).toContain("contract/journal.schema.json");
      expect(caught.errors.length).toBeGreaterThan(0);
      // The message is ajv's own wording, made without ajv: "<what><path> <message>".
      expect(caught.message).toMatch(/journalEntry\/operator must /);
    }
  });

  it("no schema is compiled in the browser (P5-16): the validators come compiled from the build, and nothing in src/ brings ajv's compiler along", () => {
    // The hub's Content-Security-Policy has no `unsafe-eval`; ajv compiles with `new Function`.
    const srcDir = fileURLToPath(new URL("..", import.meta.url));
    const files = readdirSync(srcDir, { recursive: true, encoding: "utf8" }).filter(
      (file) => /\.(ts|svelte)$/.test(file) && !file.endsWith(".test.ts"),
    );
    expect(files.length).toBeGreaterThan(100);
    for (const file of files) {
      const text = readFileSync(join(srcDir, file), "utf8");
      // A type from ajv is erased; a value import would bundle the compiler.
      const imports = text.match(/^import (?!type )[^;]*?from "ajv[^"]*";/gm) ?? [];
      expect(imports, file).toEqual([]);
      expect(text, file).not.toMatch(/new Function\(|\beval\(/);
    }
    expect(readFileSync(join(srcDir, "store", "schema.ts"), "utf8")).toContain(
      'from "virtual:journal-validators"',
    );
    // What the build hands over is source that makes no function out of a string either.
    for (const validate of [
      validateEnvelope,
      validateIncident,
      validateRegisterEntry,
      validateJournalEntry,
    ]) {
      expect(typeof validate).toBe("function");
      expect(validate.toString()).not.toMatch(/new Function\(|\beval\(/);
    }
  });
});
