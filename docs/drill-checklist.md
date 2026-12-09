# Drill checklist

The lines the association walks through before a drill or when the kit is taken out for real.
Written by P4-11 (2026-12-06) around the one operational rule the box's certificate adds
(`docs/architecture-v2.md`, "Certificate"; `contract/sync-protocol.md`, "Box lifecycle"); the
other lines are what the rest of the design already assumes. The staff guide (`app/README.md`)
says the same in the staff's words.

## Before the drill (the week before)

- [ ] **The box has been online within the last 60 days.** Its certificate is valid for 90 days
      and renews itself whenever the box has an uplink; a box that has been in the cupboard for
      more than 60 days may be days from the edge. Plug the uplink in at home for an evening and
      check Settings → Box → Certificate: the days left should read above 60 afterwards.
- [ ] **The certificate card shows no warning.** Under 14 days left is a yellow chip in the top
      bar; expired or missing is red. Red means every browser refuses `https://<name>` until the
      box has been online again and has renewed — a laptop can still reach the internet hub
      meanwhile, but not the box's radio.
- [ ] **The internet hub answers** (`https://hub.bcentral.dk/healthz`) and Settings → Box → Peers
      shows the last sync as recent.
- [ ] **Both cards are current** (each is dated): the kit card in the kit — the staff password, the
      wifi passphrase and the box's address on it are the ones in use — and the admin card in its
      sealed envelope, away from the kit — the admin password and the backup key are the ones in
      use (a password change prints the card it changed; a new backup key prints the admin card).
- [ ] **The backup stick is in the box's black USB port**, and Settings → Box → Backups shows a
      good copy from the last 8 days (no backup chip in the top bar).
- [ ] **The internet hub's backup key is where the association said it would be.** Its private
      half (`bcentral-backup-key.txt`, `deploy/README.md` §6) is the only way to read the internet
      hub's nightly copies; it is not the box's backup key on the admin card. Held by:
      ______________________, kept at: ______________________ (the association fills both in
      once, open question 3.16). Ask that person to show it — on paper or offline, never on the
      host.
- [ ] **The companion radio is charged and paired**, and the register holds every field radio.
- [ ] **Paper**: the whiteboard, the register printout and the "first 30 minutes" sheet are in the
      kit (`README.md`, "What it is not").

## At the table

- [ ] The box is on, its wifi is up, one laptop reaches `https://<name>` without a warning.
- [ ] The radio chip reads connected; a test message to one field radio comes back `delivered`.
- [ ] An incident is open; the operator name is set on every device.

## After the drill

- [ ] Print the journal, or export it; the box's data partition is the copy of record.
- [ ] Close the incident.
- [ ] Put the box back with its uplink reachable, or note the date: the 60 days start now.

## Once a year

- [ ] **Each box's deSEC token is replaced** (open question 3.19: a deSEC token never expires by
      itself). On the admin workstation, with the management token: make a new token for the box
      with the same one policy `deploy/box-add.sh` gives it (write `_acme-challenge.<short>` TXT,
      everything else denied; `box-add.sh --dry-run` prints the requests), named
      `box-<short>-<year>`. Type it under Settings → Box → Certificate and press Apply; after the
      box's next renewal the card's last renewal line says ok. Then delete the old token at deSEC.
      A token that may have been seen by someone else is replaced the same way at once.

## If the certificate has expired

Browsers refuse the box until it has been online and renewed, and nothing on a laptop or iPad can
fix that. Give the box an uplink (the house's wifi, a cable, a phone's tethering); within a few
minutes of the uplink coming up the box fetches a new certificate and the chip turns grey. If it
does not, Settings → Box → Certificate on the box shows the last renewal's result, and the
internet hub works for the journal in the meantime (the radio does not).
