// Plain JSON i18n with a tiny t(). en.json is the reference; da.json must have every key
// (i18n.test.ts fails otherwise). The current language is rune state, so t() calls in
// templates re-render when the language changes.

import en from "./en.json";
import da from "./da.json";
import { readStorage, writeStorage } from "../lib/storage.ts";
import type { CheckedParams, Params } from "./numberPlaceholders.ts";

export type Language = "en" | "da";

export const languages: readonly Language[] = ["da", "en"];
export const FALLBACK_LANGUAGE: Language = "da";

const STORAGE_KEY = "bcentral.language";

const catalogs: Record<Language, Record<string, string>> = { en, da };

export function isLanguage(value: unknown): value is Language {
  return value === "en" || value === "da";
}

// First browser language we have a catalog for, else Danish.
export function detectLanguage(browserLanguages: readonly string[]): Language {
  for (const tag of browserLanguages) {
    const base = tag.toLowerCase().split("-")[0];
    if (isLanguage(base)) {
      return base;
    }
  }
  return FALLBACK_LANGUAGE;
}

function initialLanguage(): Language {
  const stored = readStorage(STORAGE_KEY);
  if (isLanguage(stored)) {
    return stored;
  }
  if (typeof navigator === "undefined") {
    return FALLBACK_LANGUAGE;
  }
  return detectLanguage(navigator.languages ?? []);
}

let current: Language = $state(initialLanguage());

export function language(): Language {
  return current;
}

export function setLanguage(next: Language): void {
  current = next;
  writeStorage(STORAGE_KEY, next);
}

// A number goes into a sentence only as `{n}`, the count that picks the plural form, or under
// one of the names in numberPlaceholders.ts, each a number that is not a count (P5-25).
// `npm run check` refuses any other name with a number: the param must be text there.
export { checked, type CheckedParams, type NumberName, type Params } from "./numberPlaceholders.ts";

function lookup(key: string): string | undefined {
  return catalogs[current][key] ?? catalogs.en[key];
}

// Plural forms (P5-21): a key may have the variants `<key>.one` and `<key>.other`. With a
// number `n` in the params, `.one` is taken when n is exactly 1 and `.other` for every other
// number; the bare key when the catalogs have neither. Danish and English have exactly these
// two forms.
export function pluralVariant(n: number): "one" | "other" {
  return n === 1 ? "one" : "other";
}

function templateFor(key: string, params?: Params): string | undefined {
  const n = params?.["n"];
  if (typeof n === "number") {
    const variant = lookup(`${key}.${pluralVariant(n)}`);
    if (variant !== undefined) {
      return variant;
    }
  }
  return lookup(key);
}

// Looks the key up in the current language, then English, then returns the key itself.
// `{name}` placeholders are replaced from params; unknown placeholders are left as they are.
export function t<P extends Params>(key: string, params?: P & CheckedParams<P>): string {
  return render(key, params);
}

// A key and its params made in one place and rendered in another (a status chip's text, the
// outbox's phase): the maker checks the params (checked(), or a generic like statusChips'
// text()), the renderer calls tText().
export function tText(text: { key: string; params?: Params }): string {
  return render(text.key, text.params);
}

function render(key: string, params?: Params): string {
  const template = templateFor(key, params) ?? key;
  if (!params) {
    return template;
  }
  return template.replace(/\{(\w+)\}/g, (match: string, name: string) => {
    const value = params[name];
    return value === undefined ? match : String(value);
  });
}

// Whether a catalog — the current language's or the English one — has a sentence for the key.
// A key with plural forms counts by its `.other` variant.
export function hasText(key: string): boolean {
  return lookup(key) !== undefined || lookup(`${key}.other`) !== undefined;
}

// The key's sentence when a catalog has one, else `fallback` as it is (P5-19): a code the box
// sends that this app has no words for is shown in the box's own words, never as a key.
export function tOr<P extends Params>(
  key: string,
  fallback: string,
  params?: P & CheckedParams<P>,
): string {
  return hasText(key) ? render(key, params) : fallback;
}
