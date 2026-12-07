import js from "@eslint/js";
import ts from "typescript-eslint";
import svelte from "eslint-plugin-svelte";
import prettier from "eslint-config-prettier";
import globals from "globals";
import svelteConfig from "./svelte.config.js";

export default [
  {
    ignores: [
      "dist/",
      "dev-dist/",
      "node_modules/",
      "public/icon-*.png",
      "e2e/test-results/",
      "e2e/playwright-report/",
    ],
  },
  js.configs.recommended,
  ...ts.configs.recommended,
  ...svelte.configs.recommended,
  prettier,
  ...svelte.configs.prettier,
  {
    languageOptions: {
      globals: { ...globals.browser },
    },
  },
  {
    files: ["**/*.svelte", "**/*.svelte.ts"],
    languageOptions: {
      parserOptions: { parser: ts.parser, svelteConfig },
    },
  },
  {
    files: ["scripts/**", "*.config.js", "*.config.ts"],
    languageOptions: {
      globals: { ...globals.node },
    },
  },
  {
    // The end-to-end harness (P5-07), linted from the repository root (`npm run lint:e2e`): node
    // code whose page.evaluate callbacks run in the browser.
    files: ["e2e/**"],
    languageOptions: {
      globals: { ...globals.node },
    },
    rules: {
      // Playwright reads a hook's fixtures off its destructured first parameter: `({}, testInfo)`.
      "no-empty-pattern": "off",
    },
  },
  {
    files: ["src/**/*.test.ts"],
    languageOptions: {
      globals: { ...globals.node },
    },
  },
  {
    rules: {
      // SvelteKit-only rule; this app is plain Vite with hash links.
      "svelte/no-navigation-without-resolve": "off",
      // Fires on every `new Set`/`new Date` in a .svelte.ts file, including non-reactive
      // internals (listener registries, in-flight id sets, timestamps turned into strings).
      // Reactive state here is declared with $state explicitly; the rule adds noise only.
      "svelte/prefer-svelte-reactivity": "off",
      // tasks/CONVENTIONS.md: plain linear async/await, no promise plumbing.
      "no-restricted-syntax": [
        "error",
        {
          selector: 'NewExpression[callee.name="Promise"]',
          message: "No `new Promise` wrappers (tasks/CONVENTIONS.md). Use plain async/await.",
        },
        {
          selector:
            'CallExpression[callee.object.name="Promise"][callee.property.name=/^(all|allSettled|race|any)$/]',
          message:
            "No `Promise.all` or its siblings (tasks/CONVENTIONS.md). A loop that awaits is fine.",
        },
      ],
    },
  },
];
