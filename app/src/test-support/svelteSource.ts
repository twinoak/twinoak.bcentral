// One reader of Svelte sources for the tests that assert on them (P5-38). There is no component
// test harness, so several tests read a `.svelte` file (or index.html) as text and look at its
// markup, its <style> or its <script>. Each of them used to cut the blocks out with a regular
// expression of its own, seven a little different from each other. This is the one place now.
//
// It scans for the positions of the tags: no regular expression decides where a block ends. At
// the top level of the file the next of `<!--`, `<script` and `<style` opens a block; a comment
// runs to `-->`, a script to `</script>` and a style to `</style>` (white space allowed before
// the `>`), and what is inside a block is its content, whatever it looks like — a `<!--` in a
// script is script, a `<script>` in a comment is comment. A block or a comment that is not
// closed throws: a test must not read less than the file holds without saying so.
//
// Nothing here makes text safe for a page, and nothing it returns is rendered.

export interface SvelteBlock {
  // The opening tag as written, from `<` to `>`: `<script lang="ts" module>`.
  open: string;
  // What is between the opening and the closing tag.
  content: string;
}

export interface SvelteSource {
  scripts: SvelteBlock[];
  styles: SvelteBlock[];
  // The text of each comment, without `<!--` and `-->`.
  comments: string[];
  // The file without its <script> blocks, its <style> blocks and its comments.
  markup: string;
  // The contents of the <script> blocks, joined by a line feed ("" when there is none).
  script: string;
  // The contents of the <style> blocks, joined by a line feed ("" when there is none).
  style: string;
}

const COMMENT_OPEN = "<!--";
const COMMENT_CLOSE = "-->";

function isSpace(char: string | undefined): boolean {
  return char === " " || char === "\t" || char === "\n" || char === "\r" || char === "\f";
}

// Whether `<name` at `at` is that tag and not a longer name (`<scripted>`, `<style-guide>`).
function opensTag(text: string, at: number, name: string): boolean {
  if (!text.startsWith(`<${name}`, at)) {
    return false;
  }
  const next = text[at + name.length + 1];
  return next === ">" || next === "/" || isSpace(next);
}

// The index just past the `>` that ends the opening tag at `at`. A `>` inside a quoted
// attribute value (`generics="T extends Record<string, unknown>"`) does not end it.
function endOfOpeningTag(text: string, at: number, name: string): number {
  let quote: string | null = null;
  for (let index = at; index < text.length; index += 1) {
    const char = text[index];
    if (quote !== null) {
      if (char === quote) {
        quote = null;
      }
    } else if (char === '"' || char === "'") {
      quote = char;
    } else if (char === ">") {
      return index + 1;
    }
  }
  throw new Error(`svelteSource: the <${name}> tag at offset ${at} is not closed`);
}

// The closing tag of a block whose content starts at `from`: where `</name` begins and the
// index just past its `>`.
function closingTag(
  text: string,
  from: number,
  name: string,
  opened: number,
): { start: number; end: number } {
  const close = `</${name}`;
  let start = text.indexOf(close, from);
  while (start !== -1) {
    let index = start + close.length;
    while (isSpace(text[index])) {
      index += 1;
    }
    if (text[index] === ">") {
      return { start, end: index + 1 };
    }
    start = text.indexOf(close, start + close.length);
  }
  throw new Error(`svelteSource: the <${name}> block at offset ${opened} has no </${name}>`);
}

// The offset of whichever of the three openers comes first at or after `from`, or -1.
function nextOpener(text: string, from: number): number {
  let index = text.indexOf("<", from);
  while (index !== -1) {
    if (
      text.startsWith(COMMENT_OPEN, index) ||
      opensTag(text, index, "script") ||
      opensTag(text, index, "style")
    ) {
      return index;
    }
    index = text.indexOf("<", index + 1);
  }
  return -1;
}

export function svelteSource(text: string): SvelteSource {
  const scripts: SvelteBlock[] = [];
  const styles: SvelteBlock[] = [];
  const comments: string[] = [];
  const kept: string[] = [];
  let position = 0;
  for (;;) {
    const at = nextOpener(text, position);
    if (at === -1) {
      kept.push(text.slice(position));
      break;
    }
    kept.push(text.slice(position, at));
    if (text.startsWith(COMMENT_OPEN, at)) {
      const end = text.indexOf(COMMENT_CLOSE, at + COMMENT_OPEN.length);
      if (end === -1) {
        throw new Error(`svelteSource: the comment at offset ${at} is not closed`);
      }
      comments.push(text.slice(at + COMMENT_OPEN.length, end));
      position = end + COMMENT_CLOSE.length;
      continue;
    }
    const name = opensTag(text, at, "script") ? "script" : "style";
    const contentStart = endOfOpeningTag(text, at, name);
    const open = text.slice(at, contentStart);
    if (open.endsWith("/>")) {
      // Written as an empty element: a block with no content.
      (name === "script" ? scripts : styles).push({ open, content: "" });
      position = contentStart;
      continue;
    }
    const close = closingTag(text, contentStart, name, at);
    (name === "script" ? scripts : styles).push({
      open,
      content: text.slice(contentStart, close.start),
    });
    position = close.end;
  }
  return {
    scripts,
    styles,
    comments,
    markup: kept.join(""),
    script: scripts.map((block) => block.content).join("\n"),
    style: styles.map((block) => block.content).join("\n"),
  };
}
