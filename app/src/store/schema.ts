// The contract schema as validators. Every write to the journal store goes through one of these
// (tasks/CONVENTIONS.md); a failure throws ValidationError and nothing is stored.
//
// The validators are compiled from contract/journal.schema.json when the app is built — by ajv,
// in vite.config.ts (`virtual:journal-validators`), for the build, the dev server and the tests
// alike — and not in the browser (P5-16): ajv compiles a schema by making a function out of a
// string, which the hub's Content-Security-Policy (`script-src 'self'`, no `unsafe-eval`)
// forbids, so a page that compiled its own never started in a browser that enforces the policy.

import type { ErrorObject, ValidateFunction } from "ajv";
import * as validators from "virtual:journal-validators";
import type { Envelope, Incident, JournalEntry, RegisterEntry } from "./types.ts";

export const validateEnvelope = validators.validateEnvelope as ValidateFunction<Envelope>;
export const validateIncident = validators.validateIncident as ValidateFunction<Incident>;
export const validateRegisterEntry =
  validators.validateRegisterEntry as ValidateFunction<RegisterEntry>;
export const validateJournalEntry =
  validators.validateJournalEntry as ValidateFunction<JournalEntry>;

// ajv's own errorsText, which needs no ajv: "<what><path> <message>", comma-separated.
function errorsText(what: string, errors: readonly ErrorObject[]): string {
  if (errors.length === 0) {
    return "No errors";
  }
  return errors.map((error) => `${what}${error.instancePath} ${error.message ?? ""}`).join(", ");
}

export class ValidationError extends Error {
  readonly errors: readonly ErrorObject[];

  constructor(what: string, errors: readonly ErrorObject[]) {
    super(`${what} does not match contract/journal.schema.json: ${errorsText(what, errors)}`);
    this.name = "ValidationError";
    this.errors = errors;
  }
}

export function assertValid<T>(
  validate: ValidateFunction<T>,
  data: unknown,
  what: string,
): asserts data is T {
  if (!validate(data)) {
    throw new ValidationError(what, validate.errors ?? []);
  }
}
