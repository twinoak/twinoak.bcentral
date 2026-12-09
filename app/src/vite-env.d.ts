/// <reference types="svelte" />
/// <reference types="vite/client" />
/// <reference types="vite-plugin-pwa/client" />

// Injected at build time by `define` in vite.config.ts; read through lib/version.ts.
declare const __APP_VERSION__: string;
declare const __APP_COMMIT__: string;
declare const __APP_BUILT_AT__: string;

// The contract's validators, compiled when the app is built (vite.config.ts, journalValidators;
// P5-16): store/schema.ts gives each its type.
declare module "virtual:journal-validators" {
  import type { ValidateFunction } from "ajv";
  export const validateEnvelope: ValidateFunction;
  export const validateIncident: ValidateFunction;
  export const validateRegisterEntry: ValidateFunction;
  export const validateJournalEntry: ValidateFunction;
}
