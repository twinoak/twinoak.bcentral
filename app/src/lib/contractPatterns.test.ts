// The contract's patterns in this engine (P5-17): contract/fixtures/patterns-hostile.json is a
// list of schema name, value, accept or refuse. The hub's tests run it through .NET, the box
// agent's through Python, this one through JavaScript — the pattern as the contract spells it,
// and the copies this app carries (boxConfig.ts, settings.svelte.ts). No pattern of the contract
// ends in `$`, which means the end of the string here and "or before a final line feed" there.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import schema from "../../../contract/journal.schema.json";
import {
  APN_PATTERN,
  ASSOCIATION_NAME_PATTERN,
  BOX_NAME_PATTERN,
  CERT_EMAIL_PATTERN,
  CERT_TOKEN_PATTERN,
  PAIRING_CODE_PATTERN,
  PAIRING_URL_PATTERN,
  PASSPHRASE_PATTERN,
  SSH_KEY_PATTERN,
  SSID_PATTERN,
  TIMEZONE_PATTERN,
} from "./boxConfig.ts";
import { ULID_PATTERN } from "./settings.svelte.ts";

interface HostileCase {
  schema: string;
  value: string;
  expect: "accept" | "refuse";
}

const fixture = JSON.parse(
  readFileSync(
    new URL("../../../contract/fixtures/patterns-hostile.json", import.meta.url),
    "utf8",
  ),
) as { cases: HostileCase[] };

const api = readFileSync(
  new URL("../../../contract/sync-api.openapi.yaml", import.meta.url),
  "utf8",
)
  .replaceAll("\r\n", "\n")
  .split("\n");

function indentOf(line: string): number {
  return line.length - line.trimStart().length;
}

// The lines of the mapping that starts at `key:` — the first such line after `from` that is
// indented deeper than `above` — up to the next line indented no deeper than the key.
function block(from: number, to: number, key: string, above: number): [number, number] {
  for (let i = from; i < to; i++) {
    const line = api[i] ?? "";
    if (line.trim() === `${key}:` && indentOf(line) > above) {
      const indent = indentOf(line);
      let end = i + 1;
      while (end < to) {
        const next = api[end] ?? "";
        if (next.trim() !== "" && indentOf(next) <= indent) {
          break;
        }
        end++;
      }
      return [i, end];
    }
  }
  throw new Error(`${key} is not in the contract`);
}

// "BoxName" or "BoxConfig.association.name": a component schema, then its properties by name;
// the pattern is the first one inside. This app has no YAML parser and does not need one here.
function apiPattern(name: string): string {
  const schemas = api.indexOf("  schemas:");
  expect(schemas, "components.schemas").toBeGreaterThan(0);
  let [start, end] = [schemas, api.length];
  let above = 2;
  for (const segment of name.split(".")) {
    [start, end] = block(start + 1, end, segment, above);
    above = indentOf(api[start] ?? "");
  }
  for (let i = start + 1; i < end; i++) {
    const match = /^\s+pattern: (".*")$/.exec(api[i] ?? "");
    if (match !== null) {
      return JSON.parse(match[1] ?? "") as string;
    }
  }
  throw new Error(`${name} has no pattern in the contract`);
}

type SchemaNode = { pattern?: string; $ref?: string; properties?: Record<string, SchemaNode> };

function journalPattern(name: string): string {
  const defs = schema.$defs as unknown as Record<string, SchemaNode>;
  const [first, ...rest] = name.split(".");
  let node: SchemaNode | undefined = defs[first ?? ""];
  for (const segment of rest) {
    node = node?.properties?.[segment];
  }
  for (let hops = 0; node !== undefined && hops < 4; hops++) {
    if (node.pattern !== undefined) {
      return node.pattern;
    }
    if (node.$ref === undefined) {
      break;
    }
    node = defs[node.$ref.replace("#/$defs/", "")];
  }
  throw new Error(`journal:${name} has no pattern in the contract`);
}

function patternOf(name: string): RegExp {
  // JSON Schema: the pattern is searched for, not anchored; no flags.
  return new RegExp(
    name.startsWith("journal:") ? journalPattern(name.slice("journal:".length)) : apiPattern(name),
  );
}

// The copies the app carries, by the fixture's names.
const copies: Record<string, RegExp> = {
  BoxName: BOX_NAME_PATTERN,
  Ssid: SSID_PATTERN,
  Passphrase: PASSPHRASE_PATTERN,
  Apn: APN_PATTERN,
  Timezone: TIMEZONE_PATTERN,
  "BoxConfig.association.name": ASSOCIATION_NAME_PATTERN,
  "BoxConfig.certificate.token": CERT_TOKEN_PATTERN,
  "BoxConfig.certificate.email": CERT_EMAIL_PATTERN,
  "BoxConfig.ssh.authorizedKey": SSH_KEY_PATTERN,
  "PairRequest.url": PAIRING_URL_PATTERN,
  "PairRequest.code": PAIRING_CODE_PATTERN,
  "journal:ulid": ULID_PATTERN,
};

describe("the contract's patterns in JavaScript", () => {
  it("the hostile values are judged as the fixture says", () => {
    expect(fixture.cases.length).toBeGreaterThanOrEqual(150);
    const wrong: string[] = [];
    const compiled = new Map<string, RegExp>();
    for (const one of fixture.cases) {
      let pattern = compiled.get(one.schema);
      if (pattern === undefined) {
        pattern = patternOf(one.schema);
        compiled.set(one.schema, pattern);
      }
      if (pattern.test(one.value) !== (one.expect === "accept")) {
        wrong.push(`${one.schema} ${JSON.stringify(one.value)}: expected ${one.expect}`);
      }
    }
    expect(wrong).toEqual([]);
    for (const name of ["Device.name", "journal:incident.name", "journal:incident.createdBy"]) {
      expect(compiled.has(name), name).toBe(true);
    }
  });

  it("the copies this app carries are the contract's and judge the same values the same way", () => {
    const wrong: string[] = [];
    for (const [name, copy] of Object.entries(copies)) {
      // A RegExp's source escapes the slash, a JSON string does not.
      const contract = name.startsWith("journal:")
        ? journalPattern(name.slice("journal:".length))
        : apiPattern(name);
      expect(copy.source.replaceAll("\\/", "/"), name).toBe(contract);
      const cases = fixture.cases.filter((one) => one.schema === name);
      expect(cases.length, name).toBeGreaterThan(1);
      for (const one of cases) {
        if (copy.test(one.value) !== (one.expect === "accept")) {
          wrong.push(`${name} ${JSON.stringify(one.value)}: expected ${one.expect}`);
        }
      }
    }
    expect(wrong).toEqual([]);
  });

  it("no pattern of either contract file ends in a bare $", () => {
    const patterns = api
      .map((line) => /^\s+pattern: (".*")$/.exec(line))
      .filter((match) => match !== null)
      .map((match) => JSON.parse(match[1] ?? "") as string);
    const journal = [...JSON.stringify(schema).matchAll(/"pattern":("(?:[^"\\]|\\.)*")/g)].map(
      (match) => JSON.parse(match[1] ?? "") as string,
    );
    expect(patterns.length).toBe(31);
    expect(journal.length).toBe(10);
    for (const pattern of [...patterns, ...journal]) {
      expect(pattern.endsWith("$"), pattern).toBe(false);
      expect(pattern === "^https://" || pattern.endsWith("(?![\\s\\S])"), pattern).toBe(true);
    }
  });
});
