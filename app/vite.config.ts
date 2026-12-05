import { execSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { defineConfig } from "vitest/config";
import { svelte } from "@sveltejs/vite-plugin-svelte";
import { VitePWA } from "vite-plugin-pwa";

// The app is deployed to GitHub Pages as a project site, so the production build lives under
// the repository's path. The dev server stays at "/". With a custom domain this becomes "/"
// (deploy/README.md).
const PAGES_BASE = "/twinoak.bcentral/";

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

export default defineConfig(({ command, isPreview }) => ({
  // The built files reference PAGES_BASE, so `vite preview` must serve them there too;
  // only the dev server runs at "/". Open http://localhost:4173/twinoak.bcentral/ after
  // `npm run preview`.
  base: command === "build" || isPreview ? PAGES_BASE : "/",
  define: {
    __APP_VERSION__: JSON.stringify(appVersion()),
    __APP_COMMIT__: JSON.stringify(appCommit()),
    __APP_BUILT_AT__: JSON.stringify(new Date().toISOString()),
  },
  plugins: [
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
}));
