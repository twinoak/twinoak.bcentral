// The password hashes of a local stack (P4-21; its own file since P5-07): the three fixture
// passwords of support.ts, hashed one by one by the hub image's own `hash-password` (the password
// on its stdin, never an argument), and written to a compose project directory's .env, which
// compose reads for `${E2E_STAFF_HASH}` and the other two. `*.env` is ignored by git, so no hash
// literal is in the tree. Each value is single-quoted: a hash is `$`-separated fields, and
// compose's .env parser expands `$name` in an unquoted or double-quoted value but leaves a
// single-quoted one as it is.
//
// e2e/run.mjs writes e2e/.env with it on every run; `npm run hub:hashes` at the root writes
// hub/dev/.env for hub/dev/docker-compose.yml.
//
// The passwords are imported from support.ts, a TypeScript file: node strips its types (22.18+).
import { spawnSync } from "node:child_process";
import { writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { ADMIN_PASSWORD, SETUP_PASSWORD, STAFF_PASSWORD } from "./support.ts";

const HASH_NAMES = [
  ["E2E_STAFF_HASH", STAFF_PASSWORD],
  ["E2E_ADMIN_HASH", ADMIN_PASSWORD],
  ["E2E_SETUP_HASH", SETUP_PASSWORD],
];

// Writes `file` and returns the exit status with the hashes by name.
export function writeHashes(file) {
  const hashes = {};
  for (const [name, password] of HASH_NAMES) {
    const result = spawnSync("docker", ["run", "--rm", "-i", "bcentral-hub:e2e", "hash-password"], {
      input: `${password}\n`,
      encoding: "utf8",
      stdio: ["pipe", "pipe", "inherit"],
    });
    const hash = (result.stdout ?? "").trim();
    if (
      result.status !== 0 ||
      !/^pbkdf2-sha256\$[0-9]+\$[A-Za-z0-9+/=]+\$[A-Za-z0-9+/=]+$/.test(hash)
    ) {
      console.error(`hash-password did not print a hash for ${name} (exit ${result.status ?? 1})`);
      return { status: 1, hashes };
    }
    hashes[name] = hash;
  }
  const lines = HASH_NAMES.map(([name]) => `${name}='${hashes[name]}'`);
  writeFileSync(
    file,
    `# Written by e2e/hashes.mjs (P4-21): the hashes of the fixture passwords in e2e/support.ts, read\n# by the compose file beside this one. Ignored by git (*.env); never real ones.\n${lines.join("\n")}\n`,
  );
  return { status: 0, hashes };
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const file = process.argv[2];
  if (file === undefined) {
    console.error("usage: node e2e/hashes.mjs <file.env>");
    process.exit(2);
  }
  const { status } = writeHashes(path.resolve(file));
  if (status === 0) {
    console.log(`the fixture passwords' hashes are in ${file}`);
  }
  process.exit(status);
}
