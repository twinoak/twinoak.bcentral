// The placeholders that hold a number and are not named `{n}` (P5-25), each with the reason it
// is no count with plural forms. Every other number in a sentence is `{n}`, and its key has
// `.one` and `.other` (P5-21). `npm run check` refuses a number under any other name (t()'s
// params are CheckedParams), and i18n.test.ts holds this list to the catalogs.
//
// No catalog is imported here, so a pure module (lib/statusChips.ts, lib/sendState.ts) checks
// the params it makes without loading one.
export const NUMBER_PLACEHOLDERS = {
  // Positions and ids: a number that names one thing.
  attempt: "a position (attempt 2 of 5)",
  line: "a position in a file (line 12)",
  otherLine: "a position in a file (on line 12)",
  column: "a position in a file (column 3)",
  seq: "an entry's number in its device's sequence (no. 41)",
  after: "an entry's number in its device's sequence (after no. 40)",
  before: "an entry's number in its device's sequence (before no. 43)",
  pin: "a GPIO pin's number (GPIO 6)",
  schema: "a schema version (schema 4)",
  data: "a schema version (data of schema 5)",
  // Limits and wholes beside a count.
  max: "a limit beside another number (at most 172, attempt 2/5, room for 200)",
  total: "the whole in 'x of total' (Step 2 of 5, 1 of 3 sent)",
  expected: "a second number beside {n}, with no noun of its own (the header has 7)",
  // Parts of a count, or one of several counts in a sentence, with no noun of their own: the
  // form follows {n}, or no word agrees with them.
  shown: "the part of {n} (3 of 40 contacts)",
  known: "the part of {n} (12 of the register's 40 radios)",
  chosen: "a part of a whole after a label (Recipients: 3 of 7 chosen)",
  delivered: "a part of a whole with no noun (2/5 delivered)",
  withRadio: "a part of {n} with no noun of its own (3 with a radio)",
  noRadios: "a part with no noun of its own (2 without)",
  pushed: "one of several counts, with no noun of its own (3 sent)",
  pulled: "one of several counts, with no noun of its own (3 received)",
  pending: "one of several counts after {n} entries, with no noun of its own (2 waiting)",
  failed:
    "one of several counts after {n} entries, with no noun of its own (2 with a bad signature)",
  unsigned: "one of several counts after {n} entries, with no noun of its own (1 unsigned)",
  unknown:
    "one of several counts after {n} entries, with no noun of its own (1 from devices the box does not know)",
  // Measures beside a unit symbol, which has no plural.
  d: "a duration beside its unit symbol (2 d)",
  h: "a duration beside its unit symbol (2 h)",
  m: "a duration beside its unit symbol (5 min)",
  s: "a duration beside its unit symbol (12 s)",
  seconds: "a duration beside its unit symbol (12 s)",
  waited: "a duration beside its unit symbol (12 s)",
  minutes: "a duration beside its unit symbol (5 min)",
  size: "a size beside its unit symbol (12 MB)",
  sf: "a radio parameter (SF 9)",
  cr: "a radio parameter (CR 5)",
  dbm: "a radio parameter beside its unit symbol (22 dBm)",
} as const satisfies Record<string, string>;

export type Params = Record<string, string | number>;

// A number goes into a sentence only as `{n}`, the count that picks the plural form, or under
// one of the names above; under any other name the param must be text.
export type NumberName = "n" | keyof typeof NUMBER_PLACEHOLDERS;
export type CheckedParams<P> = {
  [K in keyof P]: K extends NumberName ? string | number : string;
};

// Params made in one place and rendered in another (the outbox's phase): checked where made,
// rendered with tText().
export function checked<P extends Params>(params: P & CheckedParams<P>): Params {
  return params;
}
