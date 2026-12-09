// No browser context sets the page's Content-Security-Policy aside (P5-23). Until P5-16 every
// end-to-end context did, and the app had never once started the way a box serves it: it stayed
// blank under the real header. This check runs with the e2e lint (`npm run lint` in app/) and
// fails on the option's name anywhere in the repository's code — the Playwright config, the
// specs and their helpers, the scripts that drive a browser, the workflows — so the bypass
// cannot come back by a copied line. Documentation and task files may name it; code may not.
//
// The files are the ones git tracks, plus the untracked ones it does not ignore, so a new spec
// is covered before its first commit.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
// The name is put together here so this file does not hold it.
const WORD = new RegExp(["bypass", "csp"].join(""), "i");
const CODE = /\.(ts|mts|cts|js|mjs|cjs|svelte|json|ya?ml|sh|ps1|py|cs|html)$/;

function git(args) {
  return execFileSync("git", ["-C", root, ...args], { encoding: "utf8" })
    .split("\n")
    .filter((line) => line !== "");
}

export function findings(files, read) {
  const found = [];
  for (const file of files) {
    if (!CODE.test(file)) {
      continue;
    }
    const lines = read(file).split("\n");
    for (let index = 0; index < lines.length; index++) {
      if (WORD.test(lines[index])) {
        found.push(`${file}:${index + 1}: ${lines[index].trim()}`);
      }
    }
  }
  return found;
}

function main() {
  const files = [...git(["ls-files"]), ...git(["ls-files", "--others", "--exclude-standard"])];
  const found = findings(files, (file) => {
    try {
      return readFileSync(path.join(root, file), "utf8");
    } catch {
      // Deleted in the working tree, not yet in the index.
      return "";
    }
  });
  if (found.length > 0) {
    console.error(
      "A browser context must run under the hub's Content-Security-Policy (P5-23); remove the bypass:",
    );
    for (const line of found) {
      console.error(`  ${line}`);
    }
    process.exit(1);
  }
  console.log(`policy: no context bypasses the Content-Security-Policy (${files.length} files)`);
}

if (
  process.argv[1] !== undefined &&
  path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)
) {
  main();
}
