# Making a release

The maintainer's steps, from a green `main` to a flashed box. A version tag starts
`.github/workflows/release.yml`, which tests, builds, signs and publishes both images; the rest is
reading, checking and one commit. Needs `git`, `gh` (logged in) and Docker, in a bash shell.

**Do the rehearsal (below) once before the first release.** The workflow has never run on GitHub.

**Before the first release: protect the tags.** Every box offers its admin whatever this workflow
signs, and the workflow signs whatever a `v*` tag holds (`docs/security.md`, "On the box"). On
GitHub: the repository's Settings → Rules → Rulesets → New tag ruleset, target `v*`, restrict
creations, updates and deletions, with the maintainer as the only bypass actor. Check it once
from another account or with a token that is not the maintainer's: `git push origin v9.9.9-test`
must be refused.

## The steps

1. **Green `main`.** Push `main` and wait for its four workflows; the release does not run the app's
   tests or the e2e harness again.

   ```
   git switch main && git pull && git push
   gh run list --branch main --limit 4        # App, Box, E2E, Hub: all success, on the commit to release
   ```

2. **Tag.** A tag with a hyphen (`-rc.1`) becomes a pre-release.

   ```
   TAG=v1.0.0-rc.1
   git tag -a "$TAG" -m "BCentral $TAG" && git push origin "$TAG"
   ```

3. **Wait.** The box image takes the longest; its job gives up after three hours.

   ```
   gh run list --workflow release.yml --limit 1
   gh run watch <run id> --exit-status
   ```

   A job that fails stops those after it, and no GitHub release is made. Something that failed by
   chance: `gh run rerun <run id> --failed`. Something that needs a fix: fix it on `main` and tag the
   next candidate (`-rc.2`); a tag that was pushed is not moved.

4. **Read the digest and verify both signatures.** The notes hold the `BCENTRAL_HUB_IMAGE=` line.

   ```
   gh release view "$TAG"
   gh release download "$TAG" --dir "release-$TAG" && cd "release-$TAG"
   tail -1 verify-image.txt                   # verify-image: all passed
   grep BCENTRAL_HUB_IMAGE_DIGEST verify-image.txt
   ```

   The release also carries the box's update — `bcentral-box-<version>.update.tar`, its
   `.sigstore.json`, its `.sha256` and `bcentral-box-<version>.update.json` — which is what a
   running box installs from its portal (`box/build.md`, "Two slots and updates"). Verify it the
   same way as the image, with the bundle's two file names; a box does exactly this before it
   writes anything. A release without those files is not offered by any box.

   The last line shows the digest the box carries, and it must be the one in the notes. Then the hub
   image as `deploy/README.md` says ("Verifying the signature") and the box image as `box/build.md`
   says ("Write the image to the NVMe"). If the hub image cannot be read without a login, the
   package is private: on GitHub, the organisation's Packages → `bcentral-hub` → Package settings →
   Change visibility → Public. The internet hub pulls it without a login.

5. **The digest into `deploy/`.** Put the line from the notes in `deploy/env.example` on `main` and
   commit it:

   ```
   git commit -m "deploy: the hub image of v1.0.0-rc.1" deploy/env.example
   ```

6. **The record.** Run URL, digest and the result lines of `verify-image.txt` go into
   `docs/manual-acceptance.md`, section 1.

7. **Deploy and flash.** The internet hub: `deploy/README.md` (a new host, or "Upgrading"). The box:
   `box/build.md`, "Write the image to the NVMe", then `docs/manual-acceptance.md` from section 2.

## The rehearsal: `v0.0.0-test`

The same workflow on a tag that is thrown away. Two things are public while it lasts, the GitHub
pre-release and the image on GHCR. One stays for good: the three signatures (the hub image, the
box image, the box's update) in Sigstore's log, which
name the repository, the workflow and the tag. Pushing the tag also publishes every commit it
contains.

A rehearsal that failed is not repaired on its tag: the fix goes to `main` and the rehearsal is
tried again with the next tag (`v0.0.0-test.2`, then `.3`). The failed tag, its hub image version
on GHCR and its signatures stay until the clean-up, which then removes every rehearsal tag and
version (the first run, 2026-12-18, failed in `box/verify-image.sh`: P5-33).

Run steps 1 to 4 with `TAG=v0.0.0-test` (and `VERSION=0.0.0-test` in `box/build.md`'s command), then
clean up (once for each rehearsal tag):

```
gh release delete v0.0.0-test --cleanup-tag --yes      # the release and the tag on GitHub
git tag -d v0.0.0-test
```

The image: on GitHub, the organisation's Packages → `bcentral-hub` → Package settings → Delete this
package. That is right only while the rehearsal is all the package holds; after a real release,
delete the versions the rehearsal's run pushed, one by one, and nothing else.
