import { execSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import Ajv2020 from "ajv/dist/2020.js";
import standalone from "ajv/dist/standalone/index.js";
import addFormats from "ajv-formats";
import type { Plugin } from "vite";
import { defineConfig } from "vitest/config";
import { svelte } from "@sveltejs/vite-plugin-svelte";
import { VitePWA } from "vite-plugin-pwa";

// Version shown in the UI (lib/version.ts): package.json version, the short commit hash and
// the build time, fixed when the build runs.
function appVersion(): string {
  const pkg = JSON.parse(readFileSync(new URL("./package.json", import.meta.url), "utf8")) as {
    version: string;
  };
  return pkg.version;
}

function appCommit(): string {
  try {
    return execSync("git rev-parse --short=7 HEAD", { stdio: ["ignore", "pipe", "ignore"] })
      .toString()
      .trim();
  } catch {
    // No git in the build environment: GitHub Actions still sets GITHUB_SHA.
    const sha = process.env["GITHUB_SHA"];
    return sha ? sha.slice(0, 7) : "dev";
  }
}

// Every API prefix the hub serves (hub/BCentral.Hub/Http/StaticApp.cs ApiPrefixes), proxied to
// the hub named by VITE_HUB_URL; nothing when the variable is not set.
const HUB_API_PREFIXES = [
  "/auth",
  "/sync",
  "/events",
  "/radio",
  "/peers",
  "/box",
  "/admin",
  "/healthz",
  "/version",
  "/.well-known",
  "/openapi.json",
];

function hubProxy(
  hubUrl: string | undefined,
): Record<string, { target: string; changeOrigin: boolean }> | undefined {
  if (hubUrl === undefined || hubUrl === "") {
    return undefined;
  }
  const target = hubUrl.replace(/\/+$/, "");
  return Object.fromEntries(
    HUB_API_PREFIXES.map((prefix) => [prefix, { target, changeOrigin: true }]),
  );
}

// The contract's validators as a module (P5-16; src/store/schema.ts imports it): ajv compiles
// contract/journal.schema.json here, when Vite builds, serves or tests the app, and hands over
// the validators as source. The browser gets functions, not a compiler: ajv compiles by making
// a function out of a string, which the hub's Content-Security-Policy (`script-src 'self'`,
// no `unsafe-eval`) forbids.
//
// ajv writes the helpers it needs as `require("…")`; each becomes an import of the file. What
// an import of a CommonJS file gives differs — Node hands over `module.exports` as the
// default, a bundle the namespace itself — so `commonJs` takes whichever is the `exports`.
const VALIDATORS_ID = "virtual:journal-validators";
const VALIDATORS_RESOLVED = `\0${VALIDATORS_ID}`;
const SCHEMA_PATH = fileURLToPath(new URL("../contract/journal.schema.json", import.meta.url));

function validatorsSource(): string {
  const schema = JSON.parse(readFileSync(SCHEMA_PATH, "utf8")) as { $id: string };
  const ajv = new Ajv2020({ allErrors: true, code: { source: true, esm: true } });
  addFormats(ajv);
  ajv.addSchema(schema);
  const standaloneCode =
    (standalone as unknown as { default?: typeof standalone }).default ?? standalone;
  const code = standaloneCode(ajv, {
    validateEnvelope: schema.$id,
    validateIncident: `${schema.$id}#/$defs/incident`,
    validateRegisterEntry: `${schema.$id}#/$defs/registerEntry`,
    validateJournalEntry: `${schema.$id}#/$defs/journalEntry`,
  });
  const imports: string[] = [];
  const body = code.replace(/require\("([^"]+)"\)/g, (_match, name: string) => {
    const local = `required${imports.length}`;
    const file = name.endsWith(".js") ? name : `${name}.js`;
    imports.push(
      `import * as ${local}Module from ${JSON.stringify(file)};\nconst ${local} = commonJs(${local}Module);`,
    );
    return local;
  });
  return [
    "const commonJs = (ns) => (ns.default && ns.default.__esModule ? ns.default : ns);",
    ...imports,
    body,
  ].join("\n");
}

function journalValidators(): Plugin {
  return {
    name: "bcentral-journal-validators",
    resolveId(id) {
      return id === VALIDATORS_ID ? VALIDATORS_RESOLVED : null;
    },
    load(id) {
      if (id !== VALIDATORS_RESOLVED) {
        return null;
      }
      this.addWatchFile(SCHEMA_PATH);
      return validatorsSource();
    },
  };
}

export default defineConfig({
  // The hub serves the app at its root (P5-03; the Pages path of phases 0-3 is gone), so the
  // build, the preview and the dev server all live at "/".
  base: "/",
  define: {
    __APP_VERSION__: JSON.stringify(appVersion()),
    __APP_COMMIT__: JSON.stringify(appCommit()),
    __APP_BUILT_AT__: JSON.stringify(new Date().toISOString()),
  },
  plugins: [
    journalValidators(),
    svelte(),
    VitePWA({
      // A new service worker waits until the operator clicks "reload" (lib/updates.svelte.ts);
      // it never takes over under a running staff.
      registerType: "prompt",
      includeAssets: ["icon.svg"],
      manifest: {
        name: "BCentral",
        short_name: "BCentral",
        description: "Communication desk and journal for a local emergency preparedness group",
        lang: "da",
        start_url: ".",
        scope: ".",
        display: "standalone",
        // The bar's surface and the page background (styles/tokens.css --surface, --bg), so
        // the installed app's title bar is the top bar's colour (P2-02).
        theme_color: "#ffffff",
        background_color: "#f4f5f7",
        icons: [
          { src: "icon-192.png", sizes: "192x192", type: "image/png" },
          { src: "icon-512.png", sizes: "512x512", type: "image/png" },
          { src: "icon-512.png", sizes: "512x512", type: "image/png", purpose: "maskable" },
        ],
      },
      workbox: {
        // Precache the whole build, the bundled typeface included, so the installed app
        // opens with no network at all (P2-01: no font request leaves the page).
        globPatterns: ["**/*.{js,css,html,svg,png,ico,webmanifest,woff2}"],
      },
    }),
  ],
  server: {
    // src/store/schema.ts imports contract/journal.schema.json from the repo root, one level
    // above this project; the dev server only serves files inside the allow list.
    fs: { allow: [".."] },
    // The hub for `npm run dev` (P4-06): the API is proxied to VITE_HUB_URL, so the app talks
    // to it on its own origin — the session cookie, the login signature's origin and the
    // event stream all work as in production. Start the hub with BCENTRAL_PUBLIC_URL set to
    // the dev server's origin (http://localhost:5173), since that is what the devices sign.
    proxy: hubProxy(process.env["VITE_HUB_URL"]),
  },
  test: {
    include: ["src/**/*.test.ts"],
    environment: "node",
  },
});
