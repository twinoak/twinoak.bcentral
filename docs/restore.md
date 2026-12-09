# Restore: a spare box takes over from the backup stick

Written by P5-12 (2026-12-09). The box copies its data to a USB stick (`box/README.md`,
"Backups"; `contract/sync-protocol.md`, "Backups and takeover"). This page is what to do when
the box is dead — dropped, drowned, stolen, or simply not starting — and a spare one is on the
table. It is written to be followed by someone who has never done it, in the order it is
written. Nothing here needs the internet.

## What you need

- **The spare box**, flashed with the same release as the dead one or a newer one, never set up
  (or factory-reset). A spare that runs an *older* release than the one that wrote the copy
  refuses the copy and says so; flash it with the current image first (`box/build.md`).
- **The backup stick** from the dead box. It is the only thing of the old box that is needed.
- **The admin card** (A6, printed when the box was set up; kept apart from the kit). It carries
  the **backup key** as a QR code and as text beginning `AGE-SECRET-KEY-1`, and the setup
  passphrase (the setup wifi's passphrase and the setup login). Without the key nothing on the
  stick can be read — by you, by the box, or by whoever finds the stick. The card also has
  these steps in short.
- A laptop, tablet or phone with a browser.

About ten minutes, most of it waiting.

## The steps

1. **Switch the dead box off and leave it off.** If it is merely unreliable, unplug it. After
   the takeover it must not come back as it was: see "The old box" below.
2. **Plug the stick into the spare box**, in the black USB port (the panel socket marked for
   it, `docs/box-hardware.md`; never a blue port), and **switch the spare on**. Wait for its light to show setup mode
   (about a minute).
3. **Join the wifi `BCentral-setup`** with the setup passphrase on the admin card and open
   **`http://192.168.4.1`**. The browser warns that the page is not secure: that is expected on
   the setup wifi, and it is why the next steps are built as they are.
4. **Press the button on the box.** The page says the button was pressed. You have ten
   minutes. Type the setup passphrase from the admin card and log in to the box.
5. On the first screen choose **Take over from a backup stick** — not "Set up a new box". The
   page lists the copies on the stick, newest first, each with its time, its box name, how
   many journal entries it holds and its size.
6. **Pick the newest copy** (it is chosen already) unless you know why you want an older one.
7. **Give the backup key**: type the line beginning `AGE-SECRET-KEY-1` from the admin card
   (spaces, line breaks and lower case are forgiven), or read the card's QR code with a
   phone's camera — it shows the same line as text — and paste it. The page cannot use the
   camera itself: a browser gives a page on plain HTTP no camera. The key is encrypted in
   your browser to a key the box made a moment ago for this one takeover; it does not cross
   the wifi in the clear, and the box does not keep it.
8. **Press Take over.** The box now, in this order:
   1. checks everything and changes nothing: the key opens every file of the copy, every file
      is byte for byte what the copy's manifest says, the store is whole, and this box's
      software can open it. If one check fails it says which file and why, and the spare is
      exactly as it was — see "When it refuses";
   2. puts the dead box's data in place: the journal, the register, every enrolled device, the
      passwords, the wifi, the certificate;
   3. gives itself a **new identity** as the association's box and marks the dead box's
      identity revoked. Nothing else is revoked: every laptop, tablet and phone that was
      enrolled is still enrolled;
   4. restarts as the dead box: same wifi name and passphrase, same address
      (`https://<name>.box.<domain>`), same passwords.
9. **Join the staff wifi again** (your device does it by itself when the setup wifi goes away)
   and open the box's address. Devices that were enrolled open the journal as before, with no
   new code and no warning.

The setup page says when the copy was accepted and what the journal may be missing; it cannot
follow the box to its new address (the setup wifi goes away), so it says "done" once the box
has left setup mode or stopped answering there. On the box itself, **Settings → Box → Box
status** shows the outcome in its Backup card: "Took over", "From the copy of *time*".

## What may be missing

The journal on the spare is the journal **as of the copy's time**. What was written on the old
box after that:

- is **there** if the old box had an internet connection and synced it: the spare fetches it
  from the internet hub at its first sync, by itself;
- is **missing** otherwise. The page names the copy's time. Re-enter what was written after it
  from the paper log (`README.md`, "What it is not"): the whiteboard and the paper sheet are
  the record for that gap.

What the laptops and tablets had written but not yet synced is not lost: each device still
holds its own entries and sends them to the spare as to the old box.

## The old box

The spare is the association's box now; the dead one is a stranger with a revoked identity.

- **With an internet connection** the spare tells the internet hub at its first sync, proving
  with the old box's key that it is the successor. From that moment the internet hub refuses
  the old box. The box status page's Backup card shows "Internet hub told: yes" when that has
  happened.
- **If the old box is ever switched on again**, factory-reset it before anything else — with
  the spare switched off for those minutes, join its wifi, open Settings → Box → Factory reset
  as an admin and press its button; or flash it again (`box/build.md`). Until then it is a second box with the same wifi name, the same certificate and a
  journal that goes nowhere.
- If the spare meets the old box's identity in a sync after the takeover, the top bar shows a
  red chip, **"Old box is back"**, and the box status page says when it was seen. Find the old
  box and switch it off.
- The same chip shows when the old box is merely **switched on beside the spare**, with no
  internet connection at all (P5-19): for 14 days after a takeover the spare listens on its
  second wifi adapter every five minutes for the old box's access point: the address (BSSID)
  the copy carries in its `manifest.json`, sending the box's network name. A neighbour's
  network that merely has the same name raises nothing (P5-24). The box status page then names
  the time and that access point's address. It needs the second adapter to be free to scan; a
  spare without it, an old box switched on after the 14 days, or a copy made before the
  manifest carried the address (the status page says "Old box watched for on the wifi: no") is
  not seen this way.

## Afterwards

- Leave the stick in the spare: it is the spare's backup stick now, and the next copy joins the
  old ones. Check Settings → Box → Backups an hour later: a new copy, or "nothing to do".
- The two cards stay valid: same passwords, same backup key. If the admin card was used in a
  place where it may have been photographed, make a new backup key (Settings → Box → Backups →
  New backup key) and print the two cards at once — the key is shown that one time, and the
  passwords are blanks on those cards, to be written in by hand; old copies stay readable
  with the old key only, so keep the old card until they have aged out.
- Order or build the next spare.

## When it refuses

Every refusal leaves the spare unchanged. The message names the file.

| The message says | It means | Do |
| --- | --- | --- |
| *the backup key does not open it* | the key is not the one this copy was encrypted to | check the card is this association's and the current one; type it instead of scanning |
| *the SHA-256 is not the manifest's* | the file on the stick is damaged or was changed | pick the next older copy |
| *it is not complete (no .done)* | the stick was pulled while that copy was written | pick the next older copy |
| *the store fails its integrity check* | the copy opened, and the database in it is broken | pick the next older copy |
| *this box's hub cannot open it … written by a newer version* | the spare runs older software than the dead box did | flash the spare with the current image, start again |
| *names another association* | the stick, the manifest and the store do not belong together | this is not your stick, or it was tampered with; do not use it |
| *it is in a blue (USB 3) port and runs at SuperSpeed* (status `refused: superspeed`) | the stick is in a blue port; the box reads and writes nothing there, because USB 3 disturbs its radios | move the stick to a black port and start again |
| *the one-time key … has expired* | more than ten minutes passed since the page listed the copies | reload the page, press the button again |
| *Press the button on the box…* | the ten minutes after the press are over | press it again |
| *the hub's identity … was not rotated*, *the hub … did not stop* (shown as "The takeover failed") | the copy was good and the box could not finish; see below | read the stick again and take over again; if it fails twice, factory-reset the spare and start over |

The checks all happen before anything is written.

### A power cut during the takeover

Since P5-19 the spare never holds part of a copy. The takeover decrypts and checks the copy
into a staging directory on the box's own disk (`/data/.takeover-<stamp>/`), rotates the
identity there, and only then switches: it writes a marker (`/data/.takeover.json`) that lists
the renames, does them one by one, and removes the marker. What a power cut — or the stick
pulled out — leaves depends on one thing only, whether the marker was written:

| The power went | The spare comes back | Do |
| --- | --- | --- |
| while it checked and staged the copy (most of the time a takeover takes) | **as it was**: in setup mode, its own data untouched; the page says *the takeover was cut off before anything was switched; this box is as it was* | start again from step 4 |
| after the marker was written, at any of the renames | **as the restored box**: at boot, before anything else reads `/data`, `box-data` finishes the list from the step it had reached | nothing; join the staff wifi as in step 9 |
| after the last rename | **as the restored box** | nothing |

There is no moment in between: the box is never half the old one and half the new one when
its services start. The stick is not needed for the second and third row — everything the
switch moves is on the box's disk by then — so a stick pulled during the switch changes
nothing. What the spare held before (a spare in setup mode holds next to nothing) is kept in
`/data/.before-takeover-<stamp>/` until the restored box has started healthy once — the hub
runs and names the association of the copy — and is deleted then, with the emptied staging.

If a spare does not come back in one of those two states (a disk that lost more than the
power, say), it is a spare: flash it again (`box/build.md`) and take over again.

If no copy on the stick is accepted, set the spare up as a new box (`box/README.md`) and pair
it with the internet hub: the journal the internet hub holds comes back with the first sync,
and every device enrols again with a code.

## Reading a copy without a box

A copy can be read on any computer with [`age`](https://age-encryption.org) and the hub's
image — to check a stick, or to get at the journal when there is no spare. The backup key is
the line from the admin card, saved in a file that you delete afterwards.

```sh
cd /media/stick/BCENTRAL-BACKUP/gvf/20261209T181500Z-activity    # one copy
cat manifest.json                                                 # what it holds; not encrypted
sha256sum store.sqlite.age journal-export.json.age box.age        # compare with manifest.json

age --decrypt --identity ~/backup-key.txt --output /tmp/journal-export.json journal-export.json.age
age --decrypt --identity ~/backup-key.txt --output /tmp/restore/bcentral.sqlite store.sqlite.age

# Every entry's signature, checked against the devices the export carries:
docker run --rm -v /tmp:/work ghcr.io/twinoak/bcentral-hub:<version> verify /work/journal-export.json
# What the store holds, as the box counted it when it made the copy (compare with manifest.json):
docker run --rm -v /tmp/restore:/data ghcr.io/twinoak/bcentral-hub:<version> backup-info --data /data
```

`journal-export.json` is the same file as the app's export: any BCentral client imports it
(Settings → Import). `box.age` is a tar of the box's own configuration (`box/README.md` lists
it); it is only of use to a box.

Delete `~/backup-key.txt` and the decrypted files when you are done.
