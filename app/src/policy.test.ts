// The app under the hub's Content-Security-Policy (P5-23; hub/BCentral.Hub/Http/Middleware.cs:
// `style-src 'self'`, no `unsafe-inline`). A browser under that header refuses a `style`
// attribute written in markup — also one inside the template a component is built from — and
// one set with `setAttribute("style", …)`; what it allows is a class, or a property set through
// the element's style object, which is what Svelte's `style:` directive does
// (svelte/src/internal/client/dom/elements/style.js: `style.setProperty` and the style
// object's own text, never the attribute). So: no `style=` in any component, and no
// `setAttribute("style"` or `cssText` in any source file. The e2e harness holds the other end:
// every context runs under the header, and a refusal fails the run (e2e/support.ts).

import { readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { svelteSource } from "./test-support/svelteSource.ts";

const srcDir = fileURLToPath(new URL(".", import.meta.url));
const self = fileURLToPath(import.meta.url);

function sourceFiles(dir: string): string[] {
  const files: string[] = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      files.push(...sourceFiles(path));
    } else if (/\.(svelte|ts|js|mjs|html)$/.test(entry.name)) {
      files.push(path);
    }
  }
  return files;
}

// A `style` attribute on a tag: `style="…"`, `style='…'` or `style={…}`, after whitespace —
// not `style:prop=` (the directive) and not `font-style=` or `timeStyle=`.
const STYLE_ATTRIBUTE = /(?<=[\s"'}])style\s*=\s*["'{]/;

describe("no inline style reaches the page (P5-23)", () => {
  const files = [...sourceFiles(srcDir), join(srcDir, "..", "index.html")];

  it("the pattern finds a style attribute and leaves the directive alone", () => {
    expect(STYLE_ATTRIBUTE.test('<span class="a" style="width: 1px"></span>')).toBe(true);
    expect(STYLE_ATTRIBUTE.test("<span style={`width: ${w}`}></span>")).toBe(true);
    expect(STYLE_ATTRIBUTE.test("<span\n  style='x'></span>")).toBe(true);
    expect(STYLE_ATTRIBUTE.test('<span style:width="var(--s-1)"></span>')).toBe(false);
    expect(STYLE_ATTRIBUTE.test('<path font-style="italic" />')).toBe(false);
    expect(STYLE_ATTRIBUTE.test('<Time timeStyle="medium" />')).toBe(false);
  });

  it("no component and no document carries a style attribute", () => {
    const components = files.filter((file) => /\.(svelte|html)$/.test(file));
    expect(components.length).toBeGreaterThan(40);
    for (const file of components) {
      // The component's markup: the file without its <script> and <style> blocks and comments.
      const found = STYLE_ATTRIBUTE.exec(svelteSource(readFileSync(file, "utf8")).markup);
      expect(
        found,
        `${relative(srcDir, file)}: a style attribute (use a class or style:prop)`,
      ).toBe(null);
    }
  });

  it("no source file sets the style attribute or the style object's text", () => {
    for (const file of files) {
      if (file === self) {
        continue;
      }
      const source = readFileSync(file, "utf8");
      expect(source, relative(srcDir, file)).not.toMatch(/setAttribute\(\s*["'`]style["'`]/);
      expect(source, relative(srcDir, file)).not.toContain("cssText");
    }
  });

  it("the document has no inline script and no inline style", () => {
    const document = svelteSource(readFileSync(join(srcDir, "..", "index.html"), "utf8"));
    expect(document.styles).toEqual([]);
    // The entry script is there, and every script names a file and holds nothing itself.
    expect(document.scripts.length).toBeGreaterThan(0);
    for (const script of document.scripts) {
      expect(script.open).toContain("src=");
      expect(script.content.trim()).toBe("");
    }
  });

  it("the board says in one line when it is still refused after its reload", () => {
    const board = readFileSync(join(srcDir, "pages/BoardPage.svelte"), "utf8");
    expect(board).toContain("{#if hubReload.stuck()}");
    expect(board).toContain("data-board-refused");
    expect(board).toContain('t("board.stillRefused")');
  });
});
