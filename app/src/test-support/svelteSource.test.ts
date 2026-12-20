// The tests' reader of Svelte sources (P5-38): the blocks it finds, what it leaves as markup,
// and that it throws where a file holds more than it could read.

import { readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { svelteSource } from "./svelteSource.ts";

const srcDir = fileURLToPath(new URL("..", import.meta.url));

function svelteFiles(dir: string): string[] {
  const files: string[] = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      files.push(...svelteFiles(path));
    } else if (entry.name.endsWith(".svelte")) {
      files.push(path);
    }
  }
  return files;
}

const COMPONENT = [
  '<script lang="ts" module>',
  "  export const KIND = 1;",
  "</script>",
  "",
  '<script lang="ts">',
  "  let { open }: { open: boolean } = $props();",
  "</script>",
  "",
  "<!-- the notice -->",
  "{#if open}",
  '  <p class="msg msg-warn">Two are open</p>',
  "{/if}",
  "",
  "<style>",
  "  p {",
  "    margin: 0;",
  "  }",
  "</style>",
  "",
].join("\n");

describe("svelteSource", () => {
  it("finds the script blocks, the style block and the comment, and leaves the markup", () => {
    const source = svelteSource(COMPONENT);
    expect(source.scripts).toEqual([
      { open: '<script lang="ts" module>', content: "\n  export const KIND = 1;\n" },
      {
        open: '<script lang="ts">',
        content: "\n  let { open }: { open: boolean } = $props();\n",
      },
    ]);
    expect(source.styles).toEqual([{ open: "<style>", content: "\n  p {\n    margin: 0;\n  }\n" }]);
    expect(source.comments).toEqual([" the notice "]);
    expect(source.markup).toBe(
      '\n\n\n\n\n{#if open}\n  <p class="msg msg-warn">Two are open</p>\n{/if}\n\n\n',
    );
    expect(source.script).toBe(
      "\n  export const KIND = 1;\n\n\n  let { open }: { open: boolean } = $props();\n",
    );
    expect(source.style).toBe("\n  p {\n    margin: 0;\n  }\n");
  });

  it("a file with no block and no comment is all markup", () => {
    const source = svelteSource('<p class="a">1 < 2</p>\n');
    expect(source.markup).toBe('<p class="a">1 < 2</p>\n');
    expect(source.scripts).toEqual([]);
    expect(source.styles).toEqual([]);
    expect(source.comments).toEqual([]);
    expect(source.script).toBe("");
    expect(source.style).toBe("");
    expect(svelteSource("").markup).toBe("");
  });

  it("what is inside a block is its content, whatever it looks like", () => {
    const source = svelteSource(
      [
        "<script>",
        '  const a = "<!-- not a comment -->";',
        '  const b = "<style>p{}</style>";',
        "</script>",
        "<!-- <script>alert(1)</script> <style>x</style> -->",
        "<style>",
        '  p::after { content: "<!--"; }',
        "</style>",
        "<p>kept</p>",
      ].join("\n"),
    );
    expect(source.scripts).toHaveLength(1);
    expect(source.script).toContain("<!-- not a comment -->");
    expect(source.script).toContain("<style>p{}</style>");
    expect(source.comments).toEqual([" <script>alert(1)</script> <style>x</style> "]);
    expect(source.styles).toHaveLength(1);
    expect(source.style).toContain('content: "<!--";');
    expect(source.markup).toBe("\n\n\n<p>kept</p>");
  });

  it("a > inside a quoted attribute does not end the opening tag", () => {
    const source = svelteSource(
      '<script lang="ts" generics="T extends Record<string, unknown>">\n  let x: T;\n</script>\n<p></p>',
    );
    expect(source.scripts[0]?.open).toBe(
      '<script lang="ts" generics="T extends Record<string, unknown>">',
    );
    expect(source.script).toBe("\n  let x: T;\n");
    expect(source.markup).toBe("\n<p></p>");
  });

  it("a closing tag may carry white space before its >, and is the first one that does close", () => {
    const source = svelteSource("<script>a</script >b<style>c</style\n>d");
    expect(source.script).toBe("a");
    expect(source.style).toBe("c");
    expect(source.markup).toBe("bd");
    // `</scripted>` is not the closing tag; the block runs on to the real one.
    expect(svelteSource("<script>a</scripted>b</script>c").script).toBe("a</scripted>b");
  });

  it("a longer tag name is markup, not a block", () => {
    const text = "<scripted>a</scripted><style-guide>b</style-guide><stylesheet />";
    const source = svelteSource(text);
    expect(source.markup).toBe(text);
    expect(source.scripts).toEqual([]);
    expect(source.styles).toEqual([]);
  });

  it("lists a document's script tags, with and without a body", () => {
    const source = svelteSource(
      [
        "<!doctype html>",
        "<html>",
        "  <head>",
        '    <script type="module" src="/src/main.ts"></script>',
        '    <script src="/a.js" />',
        "  </head>",
        "</html>",
      ].join("\n"),
    );
    expect(source.scripts.map((block) => block.open)).toEqual([
      '<script type="module" src="/src/main.ts">',
      '<script src="/a.js" />',
    ]);
    expect(source.scripts.map((block) => block.content)).toEqual(["", ""]);
    expect(source.styles).toEqual([]);
    expect(source.markup).toContain("<!doctype html>");
  });

  it("throws on a block, a tag or a comment that is not closed", () => {
    expect(() => svelteSource("<p>a</p>\n<script>\n  let a = 1;\n")).toThrow(
      "the <script> block at offset 9 has no </script>",
    );
    expect(() => svelteSource("<style>\n  p { margin: 0; }\n</styl>")).toThrow(
      "the <style> block at offset 0 has no </style>",
    );
    expect(() => svelteSource("<p>a</p><!-- never closed")).toThrow(
      "the comment at offset 8 is not closed",
    );
    expect(() => svelteSource('<script lang="ts')).toThrow(
      "the <script> tag at offset 0 is not closed",
    );
    // A second block that is not closed is not read as markup either.
    expect(() => svelteSource("<script>a</script><p></p><script>b")).toThrow("has no </script>");
    // A closing tag that never gets its > does not close.
    expect(() => svelteSource("<script>a</script")).toThrow("has no </script>");
  });

  it("reads every component of the app: nothing of a file is lost between the parts", () => {
    const files = svelteFiles(srcDir);
    expect(files.length).toBeGreaterThan(40);
    for (const file of files) {
      const text = readFileSync(file, "utf8");
      const source = svelteSource(text);
      const name = relative(srcDir, file);
      // A component has at most a module script and an instance script, and one style.
      expect(source.scripts.length, name).toBeLessThanOrEqual(2);
      expect(source.styles.length, name).toBeLessThanOrEqual(1);
      // Every character of the file is in exactly one part: the markup, a block (with its
      // tags) or a comment (with its marks).
      const blocks = [...source.scripts, ...source.styles];
      const tags =
        source.scripts.length * "</script>".length + source.styles.length * "</style>".length;
      const held =
        source.markup.length +
        blocks.reduce((sum, block) => sum + block.open.length + block.content.length, 0) +
        tags +
        source.comments.reduce((sum, comment) => sum + comment.length + "<!---->".length, 0);
      expect(held, name).toBe(text.length);
      for (const part of [source.markup, ...source.comments]) {
        expect(text, name).toContain(part.split("\n").find((line) => line.trim() !== "") ?? "");
      }
    }
  });
});
