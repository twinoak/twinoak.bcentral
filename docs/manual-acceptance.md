# Manual acceptance of phases 4 and 5a

Written 2026-12-07 (P5-00) from the "manual check pending" lines of the phase-4 reports, in the
order the maintainer meets them. Each line has a command to run or a field to write down
(`Record:`). The id in brackets is the report the line closes: copy the result into the *Verify*
section of `tasks/phase-N/reports/<id>.md` (`phase-4` for a `P4-` id, `phase-5` for a `P5-` id).
Phase 5a's pending checks joined on 2026-12-09 (P5-14), in the sections they belong to; the
sections run in the order the maintainer meets them, and the lost box is the last. The fourth
round's (P5-23 … P5-27: Safari on an iPad, `provision.sh` and the old-box watch on a real box, a
copy without `apBssid`) joined on 2026-12-10 (P5-28); the fifth round's (P5-29: a note as the
iPad's Safari goes; P5-30: the hub's stop under Docker) on 2026-12-18 (P5-31); the sixth round's
(P5-34: the hub image recorded and found again; P5-35: the wizard across its own wifi swap;
P5-36: the 4.26" panel; P5-37: the boot without noise, the firmware from an SD card, a box before
the internet hub) on 2026-12-19 (P5-37). The first boot of 2026-12-19 on box `test1` ran parts
of sections 2, 3 and 6 by hand; its results are in `tasks/phase-5/FOLLOWUPS.md`, and the lines
stay open for the next box.

Never record a token, a pairing code, a password or a passphrase. The examples use the box name
`test` and the domain `bcentral.dk`. "On the box" means over SSH (`ssh box@192.168.4.1`), which is
off until it is turned on under Settings → Box; "on the workstation" is the admin's own machine.

## 1. Before the box

- [ ] [P4-07] On the workstation: `gh run list --workflow e2e.yml --branch main --limit 3`.
      Record: green or red, minutes of the first cold run.
- [ ] [P4-22] `gh run list --workflow hub.yml --branch main --limit 3`.
      Record: green or red on the GitHub runner.
- [ ] [P5-09] The rehearsal, then the release candidate: `docs/release.md`.
      Record: both run URLs, the hub digest, the last line of each `cosign` command.
- [ ] [P4-08, P4-19] The box image that release built (the local build is in `box/build.md`).
      Record: run URL, build minutes, image size, the result lines of `verify-image.txt`.
- [ ] [P4-11] The internet hub from an empty host: `deploy/README.md`, steps 1–6, with a clock.
      Record: minutes, host OS version, any step that did not work as written.
- [ ] [P4-11] The restore drill: `deploy/README.md`, step 7.
      Record: the two `identity` outputs (they must be equal).
- [ ] [P4-11] Delegate `box.bcentral.dk` to deSEC (`deploy/README.md`, step 8), then
      `dig +short NS box.bcentral.dk`. Record: the two nameservers, the date.
- [ ] [P4-11] `export DESEC_MANAGE_TOKEN=…`, then `deploy/box-add.sh test`; keep the DNS token for
      the wizard. Record: the date, and any step that failed.
- [ ] [P4-11] `dig +short A test.box.bcentral.dk`. Record: the address (expected `192.168.4.1`).
- [ ] [P5-37] Only for a box set up before the internet hub exists: `deploy/box-add.sh test --no-pairing`
      instead of the line above it (`deploy/README.md`, step 8). Record: that it said "no pairing
      code (--no-pairing)", asked for no ssh, and that the wizard finished with the pairing field
      empty; later, the code from `ssh hub.bcentral.dk sudo bcentral box add test` typed under
      Settings → Box.

## 2. Flash and first boot

- [ ] [P4-08] Check the checksum and the signature (`box/build.md`, "Write the image to the NVMe"), then write the image to the NVMe with Raspberry
      Pi Imager, no customisation. Record: image version, imager version.
- [ ] [P4-08] Boot with no SD card. Record: seconds from power to `BCentral-setup` on the air
      (about two minutes expected), the LED's pattern (slow blink expected).
- [ ] [P5-33] The hub image's load from the gzip archive on that first boot:
      `journalctl -b -u box-hub-image` and `systemctl show box-hub-image -p ExecMainStartTimestamp -p ExecMainExitTimestamp`.
      Record: the seconds between the two, and whether the lines say "loaded and verified". Then
      `sudo apt-mark showhold`. Record: the list (docker-ce, docker-ce-cli, docker-compose-plugin
      and four linux-image packages expected).
- [ ] [P5-34] The same journal shows `box-hub-image: verifying …` before the load, and the record
      `sudo cat /data/box/hub-image.loaded` exists. Reboot, then `journalctl -b -u box-hub-image`
      again. Record: whether the second boot says `present (…)` and did not load.
- [ ] [P5-37] Boot without noise: `systemctl --failed`, `systemctl status systemd-remount-fs`,
      `journalctl -b | grep -i udev-settle`. Record: the failed units (none expected), whether
      systemd-remount-fs says its condition was not met (skipped, on the overlay root), and any
      "systemd-udev-settle.service is deprecated" line (none expected). Then `ls /var/lib/apt/lists`
      (`lock` and `partial` only) and `df -m /media/root-ro` (the lower root's used MiB).
- [ ] [P5-37] The firmware settings from an SD card, as `box/build.md` ("From an SD card") writes
      them, then `sudo box-eeprom check` on the box. Record: the values before and after, whether
      each step worked as written, and `box-firstboot`'s line on a new box afterwards.
- [ ] [P4-08] From a laptop on `BCentral-setup`: `curl -s http://192.168.4.1/healthz`.
      Record: the answer, and whether `http://192.168.4.1` shows the wizard.

## 3. Wizard and first device, from an iPad

The wizard is run **with a pairing code** (P5-15): mint it first, as section 4's second line
says, and type it in the wizard's "Internet hub" step. The box is paired before it is taken into
use; section 4 checks what the pairing did.

- [ ] [P4-10] The whole path with a clock: join `BCentral-setup`, wizard, apply, join the staff
      wifi, print the two cards. Record: minutes (ten is the goal), iPad model, iPadOS version.
- [ ] [P4-18] Press the box's button while the welcome step is open. Record: seconds until the step
      says the button was pressed, and whether the password field was disabled until then.
- [ ] [P4-10] Safari on plain `http://192.168.4.1`. Record: anything it blocked or warned about.
- [ ] [P4-10] The move from `BCentral-setup` to the staff SSID. Record: whether the iPad needed
      help to switch, and what the wizard said meanwhile.
- [ ] [P5-35] Apply from a phone on `BCentral-setup`, let it rejoin the staff wifi, and keep the
      same tab open. Record: whether that tab reached the done step and the TXT record (manual
      provider) on its own, and the seconds it took. Then reload: the done step again, marked as
      resumed, with "Set up again". After the certificate: whether the tab says the box is in
      operational mode and links to `https://test.box.bcentral.dk`.
- [ ] [P4-10, P5-12] Print the two cards from the iPad. Record: printer, readable or not, and
      whether each card fits one A6 page.
- [ ] [P4-18] Open `https://test.box.bcentral.dk` and use "Enrol this device" with the admin
      password. Record: minutes from apply until the certificate was there, the result.
- [ ] [P4-18] Let a laptop in with a code from the first device. Record: the result.

### The app in Safari on the iPad (P5-23)

The e2e's smoke spec runs the app in Playwright's WebKit under the box's real header. It cannot
show these five, which need a real iPad, its Safari and a real box.

- [ ] [P5-23] Add `https://test.box.bcentral.dk` to the home screen and use the app from there for a
      day: open it, close it, open it with the box's wifi off and on. Record: iPadOS version,
      whether it opens offline, whether a new build's "Reload" notice comes after an update.
- [ ] [P5-23] Leave the iPad without opening the app for a week, then open it on the box's wifi.
      Record: whether the journal, the enrolment and the refused list were still there, or iPadOS
      had evicted the site's storage (the app asks the browser to keep it; the storage chip says
      whether it did).
- [ ] [P5-23] Write a note and send a radio message with the on-screen keyboard, portrait and
      landscape. Record: whether the field and the Send button stay in view above the keyboard,
      and any control that needs a hover to be found.
- [ ] [P5-23] The same iPad with a content blocker on, with iCloud Private Relay on, with Lockdown
      Mode on, and (if the association uses one) under a managed-device profile. Record: for each,
      whether the app logs in, syncs and keeps its live chip.
- [ ] [P5-23] Safari's own rules on the session: Settings → Safari → Prevent Cross-Site Tracking on,
      then use the app across a day and across the move from the box to the internet hub
      (section 9). Record: whether Safari ever asked for the staff password again, and whether the
      internet hub's session survived.
- [ ] [P5-29] Write a note in Safari and, within a second, lock the iPad; again and switch to
      another app; again and close the tab. Playwright's WebKit runs no `pagehide` when it closes a
      page, which Safari does, so the e2e cannot show these. Record: for each of the three, whether
      the note reached the box (the laptop's journal shows it) before the iPad was opened again.

## 4. Pairing: the same association id on both hubs

Each hub mints its own association id at its first start, so a fresh box and the internet hub
begin as two associations. The id travels with the pairing (P5-15): a box that holds no journal
entry, no operation and no register entry takes the internet hub's id when it is paired, and the
internet hub's id never changes. Nobody copies an id from one machine to the other, and nobody
edits `hub.env`. An association id is not a secret. These steps have not been run on hardware.

- [ ] [P5-15] Before the wizard, on the workstation:
      `curl -s https://hub.bcentral.dk/.well-known/bcentral-hub.json`.
      Record: the internet hub's `associationId`.
- [ ] [P5-15] `ssh hub.bcentral.dk sudo bcentral box add test` (the code lives 24 hours), then run
      the wizard of section 3 and type the code in its "Internet hub" step.
      Record: the id in the line `box add` printed (the same as above), and what the wizard's last
      step said about the pairing (expected: paired with hub, the box took its association id).
- [ ] [P5-15] Once the box answers on its name:
      `curl -s https://test.box.bcentral.dk/.well-known/bcentral-hub.json`.
      Record: the box's `associationId` (it must be the internet hub's), and its `hubId`.
- [ ] [P5-15] Turn SSH on under Settings → Box (paste a public key), then on the box:
      `sudo docker logs bcentral-hub 2>&1 | grep -E 'for association|left for'`.
      Record: the id the box minted at its first start, and the line that says it left it.
- [ ] [P5-15] Settings → Box, the card "Hubs", with the internet hub's address in the field.
      Record: whether the card shows any association id (expected: none, the ids are equal), and
      the peer row's name and address.
- [ ] [P4-12] Write a note on the box, then `ssh hub.bcentral.dk sudo bcentral box list` and log in
      on `https://hub.bcentral.dk` with the association's staff password.
      Record: seconds until the note was there, the chip's text.

A box set up without a code is paired later under Settings → Box, with a code from
`bcentral box add`; the card says before Pair what the pairing will do. The devices let in before
the pairing keep their ids, keys and sessions.

- [ ] [P5-15] Only if a box was set up without a code: pair it under Settings → Box **before** an
      operation is opened or a radio is added to the register. Record: the card's sentence before
      Pair (both ids, "the box will join"), and whether any device had to log in again (expected:
      none).

### A box that already has a journal

Such a box keeps its id: the pairing is refused (`association_mismatch`), the card shows both ids,
and the code is not spent. There are two ways out, and neither is run for a fresh box.

1. **The box starts again.** Export the journal (Settings → Box asks for a fresh export),
   factory-reset the box, run the wizard with a pairing code. The exported journal stays a file.
2. **The internet hub takes the box's id, by hand** — only for an internet hub that holds no
   journal and no other box, because the procedure deletes its store:
   - on the workstation: `curl -s https://test.box.bcentral.dk/.well-known/bcentral-hub.json`, and note
     its `associationId`;
   - on the internet hub host: `sudo bcentral box list`. **Go on only if no box is paired and the
     hub holds no journal**;
   - `cd /opt/bcentral && sudo docker compose down && sudo docker volume rm bcentral_hub-data`, put
     `BCENTRAL_ASSOCIATION_ID=<the box's id>` in `hub.env` (it is read at a hub's first start
     only), then `sudo docker compose up -d` and
     `sudo docker compose logs hub | grep 'for association'`: the id in the log is the box's;
   - `ssh hub.bcentral.dk sudo bcentral box add test`, and type the fresh code under
     Settings → Box.

- [ ] [P4-11] Only if the by-hand way was needed. Record: the two ids before, the id in the
      internet hub's log after, seconds until the box was paired.

## 5. The box from the inside

- [ ] [P4-19] `lsusb`. Record: the two wifi ids (`0bda:0811` or `0e8d:7610`), the T096's vendor and
      product id (vendor `239a` expected).
- [ ] [P4-19] `sudo dmesg | grep -E 'rtw88|mt76'` and `lsmod | grep -E '8821au|8812au|88XXau'`.
      Record: the drivers that bound; any out-of-tree module (`rtw88_8821au` is the in-tree one).
- [ ] [P4-19] `sudo jq '.interfaces[] | {name, driver}' /data/status.json`. Record: the output.
- [ ] [P4-19] `sudo jq .ap /data/status.json` and `iw dev wlan-ap info`.
      Record: band and channel (5 GHz, 36 expected), width.
- [ ] [P4-08] `ls -l /dev/meshcore` and `journalctl -b -u ModemManager`.
      Record: the target device, whether ModemManager touched it.
- [ ] [P4-08] `findmnt /`, `findmnt /data`, `cat /proc/cmdline`. Record: root type and options.
- [ ] [P4-08] `sudo touch /x`, `sudo touch /data/x`, reboot, `ls -l /x /data/x`. The report expects
      the write to `/` to fail; on a tmpfs overlay it may succeed and be gone after the reboot.
      Record: what happened to each file.
- [ ] [P4-08] `df -h /data` and `swapon --show`. Record: size of `/data` (the rest of the disk),
      swap (none).
- [ ] [P4-08] Pull the power while a note is being written, boot, then `journalctl -b | grep -i fsck`.
      Record: the fsck lines, whether every acknowledged entry was there.
- [ ] [P4-08] `sudo box-eeprom check`, `sudo box-eeprom apply`, reboot.
      Record: EEPROM version before and after.
- [ ] [P4-09] Choose an existing WLAN as uplink in the portal and apply; from a laptop on the box's
      wifi: `curl -sI https://example.org`. Record: seconds until the uplink was up, the status line.
- [ ] [P4-09] Unplug the uplink adapter; `sudo jq .uplink /data/status.json` on the box and
      `dig +short @192.168.4.1 test.box.bcentral.dk` on the laptop. Record: seconds until
      `up: false` (the report says 2; the agent writes every 10), the address.
- [ ] [P4-09] `vcgencmd get_throttled`, `sudo nvme smart-log /dev/nvme0n1`,
      `sudo hostapd_cli -i wlan-ap all_sta`. Record: each output beside what the status page shows.
- [ ] [P4-09] Plug in a phone with USB tethering; `nmcli device status`.
      Record: phone, interface name, whether the tethering profile matched.
- [ ] [P5-05] After the first boot and again after a second one:
      `systemctl is-enabled ssh avahi-daemon bluetooth apt-daily.timer`,
      `systemctl list-units --state=failed` and `journalctl -b | grep -i 'first boot'`.
      Record: each unit's word both times (disabled or masked expected), the failed units (none
      expected — nothing waiting for `first-boot-complete.target`), the `first boot` lines.
- [ ] [P5-05] `swapon --show` and `sudo jq .system.swapBytes /data/status.json`.
      Record: the output (nothing expected) and the number (0 expected).
- [ ] [P5-05] The reconcile: with a wifi uplink applied, `sudo nmcli connection down box-uplink-wifi`,
      then `sudo jq '.uplink | {up, reconcileCount, reconciledAt, reconcileReason}' /data/status.json`
      every 20 s. Record: seconds until the uplink is back, the count (1) and the reason; and the
      count on a healthy box after a day (0 expected).
- [ ] [P5-05] With an uplink: `sudo box-apt update`, then `sudo nft list chain inet bcentral apt`,
      then a plain `sudo apt-get update`. Record: `box-apt` succeeded, the chain is empty afterwards,
      the plain `apt-get` timed out on port 80.
- [ ] [P5-18] `box-apt` killed: in one SSH session `sudo box-apt update`; in a second, while it
      runs, `sudo nft list chain inet bcentral apt`, then
      `sudo pkill -9 -f 'systemd-run --unit=box-apt.service'` and, at once and a second later,
      `sudo nft list chain inet bcentral apt` and `systemctl is-active box-apt.service`.
      Record: the rule `tcp dport 80 accept` before the kill, the empty chain within a second
      after it, the unit's word (`inactive` expected), and that no `apt-get` is left
      (`pgrep -a apt-get`). The same once more with Ctrl-C instead of the kill.
- [ ] [P5-24] `provision.sh` on a live, provisioned box (`box/build.md`, "Re-provision": overlay
      off, reboot, `sudo /usr/lib/bcentral/src/provision.sh`), with `sudo nft list chain inet
      bcentral apt` in a second session while it runs. Record: the chain holds `tcp dport 80
      accept` only while the script's `apt-get` runs and is empty when it ends, and the script
      ended without an error.
- [ ] [P5-18] The firewall's set after a reload: with a wifi uplink applied and a phone on the
      AP with a page open, `sudo systemctl reload nftables`, then
      `sudo nft list set inet bcentral uplink` at once and
      `sudo jq '.uplink | {reconcileCount, reconciledAt, reconcileReason}' /data/status.json`
      every 20 s. Record: the empty set at once, seconds until the interface is back in it (60 at
      most), the reason (`firewall set: held nothing, wlan-up put back` expected), and that the
      phone reaches the internet again.
- [ ] [P5-18] The LED after a press: press the button once with a stopwatch running. Record:
      seconds until the LED shows the `presence` pattern (about 3 expected, 12 before P5-18).
- [ ] [P5-05] The LED's eight patterns by eye: `powering_off`, `presence`, `error`, `setup`,
      `on_battery` (pull the plug), `cert_soon`, `no_uplink`, `operational`, each beside
      `sudo jq .led /data/status.json`. Record: the word and what the LED did, for each one seen.
- [ ] [P5-05] Ethernet fallback: no AP adapter plugged in, a laptop on the cable;
      `ip -4 addr show eth0` at once, after the profile's 20 s DHCP timeout and after ten minutes.
      Record: whether `eth0` gets and keeps its `169.254.x.y` address (NetworkManager may take it
      down with a failed DHCP; raspi-config pairs `link-local` with an endless timeout), and
      whether the portal answers on it. (Since P5-32 a box without an AP adapter puts the AP on
      its built-in wifi and `box-fallback` does not start; this line is then checked with
      `dtoverlay=disable-wifi` added to `config.txt` for the test and taken out after.)
- [ ] [P5-32] The built-in wifi's platform path: no adapter in either port, boot, then
      `udevadm info -q property /sys/class/net/wlan-ap | grep -E 'ID_PATH=|INTERFACE='` and
      `cat /run/bcentral/ap-radio`. Record: the `ID_PATH` (`platform-1001100000.mmc` is what
      `box/udev/72-bcentral-wifi-builtin.rules` expects; another value goes into that rule and
      `box/check.sh`), and `built-in` in the file.
- [ ] [P5-32] hostapd on the built-in wifi: same boot, `systemctl status box-hostapd`,
      `iw dev wlan-ap info` and a phone joining the staff wifi. Record: whether it came up on
      5 GHz channel 36 (or 2.4 GHz channel 6, with the reason — the phy's channel list, or
      hostapd's last lines), and the portal's status card's "Wifi from" row saying "The Pi's
      built-in wifi: at most 8 devices, …".
- [ ] [P5-32] The client limit: join as many devices as are at hand to the built-in AP.
      Record: how many joined, and for the ninth (if there are nine) what the device said and
      `journalctl -u box-hostapd` said.
- [ ] [P5-32] Range on the built-in wifi with the enclosure's lid closed: walk away with a
      phone on the staff wifi and the portal open. Record: the distance at which the page
      stops loading, indoors and outdoors, beside the same walk with an adapter in the AP port.
- [ ] [P5-32] Ethernet uplink on a home router, the AP on the built-in wifi: the cable from
      the router to the box, uplink kind Ethernet in the portal. Record: the address `eth0` got
      by DHCP, a phone on the staff wifi reaching a website, and the same phone **not** reaching
      the router's own page or another device on the router's LAN.
- [ ] [P5-32] An adapter into the AP port and reboot: with the box running on the built-in
      wifi, plug an adapter into the AP port and `sudo reboot`. Record: `cat
      /run/bcentral/ap-radio` (`adapter`), `rfkill list` (the built-in's `phy` soft blocked),
      `ip link show wlan-builtin` (down), and the status card no longer showing the built-in line.

## 6. Certificate and domain

- [ ] [P4-11] On the box's wifi:
      `openssl s_client -connect test.box.bcentral.dk:443 -servername test.box.bcentral.dk </dev/null | openssl x509 -noout -serial -enddate -issuer`.
      Record: serial, end date, issuer.
- [ ] [P4-11] Remove the uplink and open `https://test.box.bcentral.dk` on a laptop and an iPad.
      Record: certificate accepted or not on each, the days left on the status page.
- [ ] [P4-11] `sudo ls -lR /data/lego` on the box and `sudo ls -la /opt/bcentral /etc/bcentral` on
      the internet hub. Record: owner and mode of the key on the box; that the hub has no DNS
      credential and no box key.
- [ ] [P4-18] Press **Renew now** with the uplink in. Record: seconds until the rows changed, the
      new end date.

## 7. Radio on USB, with a phone

The phone is paired with a second MeshCore radio. Use an operation that is **not** a drill.

- [ ] [P4-04] `sudo docker logs bcentral-hub 2>&1 | grep -E 'companion:|contacts:|clock'`.
      Record: board, firmware, port, protocol version, clock difference.
- [ ] [P4-05] The radio page's contact line. Record: known, registered, max; whether a contact added
      in the register is on the radio with the right name.
- [ ] [P4-05] Send a message from the iPad. Record: seconds to `delivered`, whether the text arrived
      exactly as typed.
- [ ] [P4-07] The same message on the other screens. Record: seconds from the phone receiving it to
      `delivered` on all three (the harness allows 2 s; is that right on the Pi?).
- [ ] [P4-00] Reply "R1" from the phone. Record: seconds until it shows, and that it is an ordinary
      incoming row that changes no status.
- [ ] [P4-00] Turn the field radio off and send. Record: minutes until given up, the actions offered
      (Retry and Correct; Give up while pending or sent), its place on the handover.
- [ ] [P4-05] `python3 -c "print('a'*159)"`, send the text. Record: delivered or the failure's text.
- [ ] [P4-05] `python3 -c "print('a'*160)"`, send the text. Record: delivered or the failure's text
      (today `send failed: payload is 173 bytes, max 172` is expected).
- [ ] [P4-04] Unplug the companion, wait, plug it in. Record: the chip's reason (`unplugged` or
      `lost`), seconds until connected again, whether the hub container restarted
      (`sudo docker ps --filter name=bcentral-hub`).
- [ ] [P4-14] Assign the field radio to a point and send from the phone;
      `sudo docker logs bcentral-hub 2>&1 | grep message_in | tail -3`.
      Record: the `[points …]` part, seconds until the laptop's point filter shows the line.
- [ ] [P5-30] With the radio connected, `time sudo docker restart bcentral-hub`, then
      `sudo docker logs bcentral-hub 2>&1 | grep -E 'held|the radio heard' | tail -5`. The inbox's
      last try at a stop can wait 10 s at the store's gate, and Docker's default grace before a
      kill is 10 s; no test ran the hub under Docker's stop. Record: the seconds the restart took,
      and any line about held messages.

## 8. Time under the sky

- [ ] [P4-15] Outdoors, no uplink, after a cold boot: `chronyc tracking` and `chronyc sources`.
      Record: board, firmware, minutes from boot until `GNSS` is the reference (5 at most expected).
- [ ] [P4-15] `sudo jq .time /data/status.json`. Record: `source` (`gnss`), `gnssOffsetMs` at boot
      and once every ten minutes for an hour.
- [ ] [P4-15] Write a note, export the journal, find the note in the file.
      Record: its `clockTrust` (`ntp` expected), the clock chip's colour.
- [ ] [P4-15] Plug the uplink in; `chronyc sources`. Record: minutes until NTP is preferred,
      `gnssOffsetMs` (within a second).
- [ ] [P4-15] Indoors, no uplink; `sudo jq .time /data/status.json`.
      Record: minutes until `source` is `rtc`.
- [ ] [P4-15] `ls -l /run/chrony.meshcore.sock`. Record: owner and mode.
- [ ] [P5-18] With the companion as a source: `chronyc -c -m sources tracking` beside
      `sudo jq .time /data/status.json`. Record: the answer's lines (one for each source, then
      tracking's as the last), the status's `source`, `stratum`, `offsetMs` and `gnssOffsetMs`,
      and the sign of the GNSS line's offset beside the sign of `companionOffsetSeconds` (in the check
      container chrony printed −0.400 for a companion 0.4 s ahead of the box; since P5-24 the
      status turns chrony's sign, so `gnssOffsetMs` and `companionOffsetSeconds` are both positive
      for a companion that is ahead — record that they agree).
- [ ] [P5-06] The T096's firmware: `sudo docker logs bcentral-hub 2>&1 | grep -E "companion:|gnss:"`.
      Record: firmware version and protocol (14 or more expected), every `gnss:` line with its time
      (`fix, not yet settled`, then `fix; the companion's clock is GNSS time` a minute later, is
      expected outdoors; `the firmware does not report a fix` means the build is too old or its
      CLI has no `gps` commands — record the reason in the brackets).
- [ ] [P5-06] `gps fix` sent to the companion's CLI (the firmware's `docs/companion_cli.md`: from
      1.18, over the companion protocol or over the mesh — with whichever client the kit has)
      outdoors, indoors, and with the GNSS switched off. Record: the three reply lines, character
      for character, the position blanked (the hub's parser is written from the firmware source,
      not from a capture; a line it does not know is logged as `gnss: answer to … dropped`).
- [ ] [P5-06] `gps` on the same CLI. Record: the line (`> on, active, … continuous` expected; if
      it says `> off`, send `gps on` once and note it on the kit's paper).
- [ ] [P5-06] A box with no RTC battery (pull the ML2020), no uplink, cold boot outdoors:
      `date -u` at once, then `chronyc tracking` and `sudo jq .time /data/status.json` every
      minute. Record: the date the box woke with, minutes until `gnssFix` is `true`, minutes
      until `source` is `gnss`, and the `System clock wrong by … seconds` line of
      `journalctl -u chrony` (the step).

## 9. The laptop taken home

- [ ] [P4-06] Enrol an iPad with a code read aloud across the table and send a radio message from
      it. Record: the result.
- [ ] [P4-06] Take an enrolled laptop off the box's wifi and onto the internet.
      Record: seconds until it says "via internet hub", and that it asked only for the staff password.
- [ ] [P4-06] Write a note at home. Record: seconds until it is on the box.
- [ ] [P5-27] Two tablets, no operation open: take one off the box's wifi, create an operation of
      the same name on each, bring the second back. Record: seconds until both show the line
      "2 indsatser er åbne" with both times, which one the board shows (the one created first),
      and that the line is gone on both when one is closed.

## 10. The projector

- [ ] [P4-13] `https://test.box.bcentral.dk/#/board`, then "Open the board, extra large", read from
      6 m. Record: projector resolution, the size chosen, readable or not, rows shown.
- [ ] [P4-13] `curl -s -D - -o /dev/null https://test.box.bcentral.dk/auth/me | grep -i '^date'`
      beside the board's clock. Record: the difference in seconds.

## 11. The deployed hub, the headers and the ports

- [ ] [P4-17] `deploy/check-headers.sh https://hub.bcentral.dk`. Record: the output.
- [ ] [P4-17] On the box's wifi: `deploy/check-headers.sh https://test.box.bcentral.dk --code <6 digits>`,
      then revoke the throwaway device in the portal. Record: the output without the code.
- [ ] [P4-17] SSH turned off, on the box's wifi: `sudo nmap -sS -sU --top-ports 100 192.168.4.1`.
      Record: the open ports. Expected: TCP 53, 80, 443; UDP 53, 67 and 123 (the box is the table's
      time server). A dropped UDP port reads `open|filtered`.
- [ ] [P4-17] From the uplink's network: `sudo nmap -Pn -sS -sU --top-ports 100 <the box's uplink address>`.
      Record: the open ports (none expected).
- [ ] [P5-04] On the internet hub host:
      `cd /opt/bcentral && sudo docker compose logs hub | grep 'host clock'`.
      Record: the lines (`host clock: synchronised (hub clockTrust ntp)` expected, under the hub
      image's own user and the host's timesyncd; the check was only run as root in a container).

## 12. The repository

- [ ] [P4-20] `deploy/check-repo-settings.sh`. Record: the six lines (P5-22 added the dependency graph, P5-38 code scanning's default setup with the languages it covers).
- [ ] [P5-22] The Actions list after a `tasks: run log - …` push: one "Secrets" run, no App, Hub, Box or E2E run.
- [ ] [P4-20] Settings → Pages → Source: None; delete the `github-pages` environment; then
      `gh api repos/twinoak/twinoak.bcentral/environments --jq '.environments[].name'`.
      Record: the output (no `github-pages`).
- [ ] [P4-21] Close secret-scanning alert 1, the hashes of two fixture passwords that guard nothing
      outside the e2e stack:
      `gh api -X PATCH repos/twinoak/twinoak.bcentral/secret-scanning/alerts/1 -f state=resolved -f resolution=used_in_tests`.
      Record: the date.

## 13. Questions the hardware answers

The numbers are `docs/open-questions.md` §3.

- [ ] [P4-05, 3.5] From section 7's two sends. Record: the longest text that got through, and so
      whether the limit or the hub's `MaxFrameLength` changes.
- [ ] [P4-15, 3.18] From section 8. Record: whether the T096 sets its clock from the fix, whether it
      also sets it backwards, and the command that reports the fix (P5-06 looks it up).
- [ ] [P4-09] UPS fuel gauge: `sudo i2cdetect -y 1`, `sudo i2cget -y 1 0x36 0x08 w`.
      Record: address (`0x36`), version (not zero).
- [ ] [P4-09] `sudo jq .power /data/status.json` on mains at 100 %, then one and five minutes after
      mains is pulled. Record: charge and `source` each time, any charger state the HAT reports.
- [ ] [P4-08] The HAT under load: `vcgencmd get_throttled` with both adapters and the radio active.
      Record: the value, the HAT's measured continuous output (5 V/5 A needed).
- [ ] [P4-09] `sudo poweroff` on battery. Record: whether the HAT cuts or keeps the 5 V with
      `POWER_OFF_ON_HALT`, and how the box starts again.
- [ ] [P4-08] The power button while running. Record: what one press, a second press and a long
      press each do (the wizard's text follows from it).
- [ ] [P4-19] Netplan: after an uplink apply, `ls -l /etc/netplan/` and `nmcli connection show`;
      again after a reboot and after a second apply. Record: files written, whether the uplink
      survived both.
- [ ] [P4-08] udev paths: `for i in /sys/class/net/wl*; do udevadm info -q property "$i" | grep -E '^(ID_PATH|INTERFACE)='; done`,
      then swap the two plugs, reboot and run it again. Record: the two `ID_PATH` values for
      `box/udev/70-bcentral-wifi.rules`, and whether the names followed the ports.
- [ ] [P4-19] `systemd-analyze blame | head -20` on a second boot. Record: first-boot units that run
      again under the overlay.
- [ ] [P4-19] `lsinitramfs /boot/firmware/initramfs_2712 | grep -i resize`. Record: what would read
      the `resize` word.
- [ ] [P5-05] On the first boot of a freshly flashed box: `cat /proc/cmdline` and
      `journalctl -b -g resize`. Record: whether `resize` is on the command line (it should not
      be), and which unit or script, if any, consumed it (`box/build.md` marks this as pending).
- [ ] [P4-08] Firefox on the setup wifi. Record: version, and whether it accepts the probe body
      `success` without a newline.

## 14. Updating the box (P5-11)

Needs a Pi 5 flashed from a release image and two more releases on GitHub (`docs/release.md`;
test tags will do: `v0.0.1-test`, `v0.0.2-test`), and the tag ruleset in place. Done before
section 17, which ends the box.

- [ ] [P5-11] The release workflow on a test tag. Record: the run URL, and that the release
      carries `….update.tar`, `….update.tar.sigstore.json`, `….update.tar.sha256` and
      `….update.json`; `cosign verify-blob` on the bundle as `docs/release.md` step 4 says.
- [ ] [P5-11] First boot of the flashed NVMe: `sudo box-slot status`, `lsblk -o NAME,PARTLABEL,SIZE`,
      `cat /proc/cmdline`. Record: six partitions, slot a, `data` grown to the disk — the Pi 5
      bootloader read `autoboot.txt` from a GPT disk on NVMe.
- [ ] [P5-11] Settings → Box → Updates as an admin. Record: the running version and slot, the
      list, and that a staff device sees no Updates card.
- [ ] [P5-11] Install the newer release. Record: the progress lines, the minutes the box was
      away, `box-slot status` afterwards (slot b, default b), and that the journal, the
      certificate, the devices and the pairing are all still there.
- [ ] [P5-11] With an operation open, press Install. Record: the sentence is asked for, and a
      wrong one starts nothing.
- [ ] [P5-11] Install again and pull the power during "writing". Record: the box comes back on
      the old slot, and the page says the update failed.
- [ ] [P5-11] Install a release built to fail its health check (a test tag whose hub exits at
      once). Record: the box returns to the old slot by itself within about ten minutes, and the
      page says "… did not come up; still on …".
- [ ] [P5-11] Install the older release back. Record: it is offered as *older*, it installs, the
      data is intact; and a release whose `schemaVersion` is below the data's is *cannot be
      installed* with the reason.
- [ ] [P5-11] A root too broken to reach `box-update-commit` (for instance a trial whose
      `multi-user.target` never comes). Record: whether the watchdog resets it, or it needs the
      power button.
- [ ] [P5-11] Unconfirmed by documentation: the Pi 5 bootloader honours `tryboot_a_b` on a GPT
      disk on NVMe (the documentation describes the SD card). During the trial boot of the newer
      release, before it is committed: `sudo box-slot status`. Record: `running slot: b`,
      `default slot: a`, `tryboot flag: 1`, and the line "this boot is a trial".
- [ ] [P5-11] Unconfirmed: `box-firstboot` grows GPT partition 6. On the first boot:
      `journalctl -b -u box-firstboot`, `lsblk -o NAME,PARTLABEL,SIZE /dev/nvme0n1` and
      `df -h /data`. Record: the disk's size, `data`'s size (the rest of the disk), and the
      lines that grew it.
- [ ] [P5-11] Unconfirmed: after the broken trial above is power-cycled, `sudo box-slot status`.
      Record: the box is back on the old slot (running and default the same), and what the
      Updates card says about the failed trial.

## 15. The panel: display, LED and the power-loss pin (P5-13)

Needs the box in its enclosure: the X1202 under the Pi with its four cells, the e-paper display
on its 9-pin lead (the 4.26" since P5-36), the panel LED on GPIO13 and the button on J2.
Settings → Box → *Display in the lid* → Waveshare 4.26 inch, Apply. Photograph every screen.

- [ ] [P5-36] The 4.26" panel, each screen, rotation 0 and then 180 (Settings → Box → Display):
      operational (with and without the battery, the uplink down and the certificate under 14
      days if they can be brought about), setup (the setup wifi), presence (a press; the QR code
      scanned by an iPhone and an Android phone), the error screen (both wifi adapters out and
      the built-in radio not the AP: `box-fallback`), and the power-off screen. Record, for each:
      a photograph; that the whole picture is on the glass — nothing runs off any edge, the
      clock in the bottom right corner and the note in the bottom left are whole — and that it
      matches its golden picture (`box/agent/display-golden/waveshare-4in26-<da|en>-<screen>.pbm`);
      at 180 the same picture turned, nothing cut off. Also: the box name's height on the glass
      with a ruler (14 mm computed from a 92.8 × 55.7 mm active area, itself computed from the
      4.26" diagonal), a full refresh timed with a stopwatch, the controller printed on the
      panel's flex cable if any, and which of 0 and 180 the lid needs (write it into
      `hardware/enclosure/README.md`).

- [ ] [P5-13] `gpiodetect`, `gpioget --numeric -c <the pinctrl-rp1 chip> 6` with the charger in
      and out. Record: the chip's name, 1 with power and 0 without (the pin and its polarity
      were read from Geekworm's scripts, not measured).
- [ ] [P5-13] After boot. Record: the operational screen — name, address, wifi, power, the
      time of drawing — the seconds the refresh takes, and which way up the picture is in the
      lid.
- [ ] [P5-18] The panel the other way up: `PUT /box/config` with `display.rotation` 180 (the
      Box card has no control for it yet), Apply. Record: the picture is redrawn at once, turned
      half a turn with nothing cut off on either display; a save of another card keeps the 180;
      and which of 0 and 180 the lid needs (write it into `hardware/enclosure/README.md`).
- [ ] [P5-13] A press of the button. Record: the wifi's QR code within a few seconds; an
      iPhone and an Android phone each join from it; the normal screen is back after 60 s.
- [ ] [P5-13] The panel LED beside the ACT LED through setup, presence and operational.
      Record: the same pattern on both, and that the LED is off (not glowing) before the
      service starts.
- [ ] [P5-13] Pull the charger; put it back. Record: `power.source` on the status page is
      `battery` within 2 s and `mains` within 2 s, and the display follows within 3 minutes.
- [ ] [P5-13] Run the battery down to the power-off charge (or set `BOX_POWER_OFF_PERCENT` high
      in `/data/box/agent.env`). Record: the "Switched off" screen is on the glass before the
      box halts and stays there; with power back, a press on the button starts the box.
- [ ] [P5-13] The display unplugged, the model still set. Record: `display.error` on
      `/box/status` after 30 s, and that the box is otherwise untouched.
- [ ] [P5-13] The 2.9" module instead (model *Waveshare 2.9 inch*). Record: the reduced
      screen, and that the QR code of the kit's real passphrase scans (or says `too-long`).
- [ ] [P5-13] The X1202's wiki on charge control. Record: which level on GPIO 16 stops the
      charge, and that the box leaving the pin alone leaves the cells charging.
- [ ] [P5-13] Whether the DFRobot FIT0992 is the X1202 in every respect (the pin numbers are
      Geekworm's): `sudo i2cdetect -y 1` and the power-loss pin reading above, on the FIT0992.
      Record: the board's marking, the fuel gauge at `0x36`, GPIO 6 high with power and low
      without, and DFRobot's own word on GPIO 16 if it gives one.
- [ ] [P5-13] Should a 5" be fitted (model *Waveshare 5 inch*), the 5" display: the controller printed on the panel's flex cable or in
      Waveshare's datasheet for the 5inch e-Paper HAT; a full refresh timed with a stopwatch;
      the box name's height on the glass with a ruler. Record: the controller, the seconds, which
      way up the picture sits in the lid, and the name's height (14 mm was computed from a glass
      width remembered, not read).
- [ ] [P5-13] `gpioget`'s bias on the power-loss pin: `gpioinfo -c <the pinctrl-rp1 chip> 6`, and
      `gpioget --numeric -c <the chip> 6` once a second for a minute on mains and a minute on
      battery. Record: the bias `gpioinfo` reports, and whether every reading was the same (the
      agent requests no pull, on the assumption that the X1202 drives the line both ways).

## 16. Backups to a stick and the takeover (P5-12)

Needs the box with a USB stick (FAT32 or exFAT, one partition) in its black USB 2 port, the
admin card with the backup key, a Windows laptop with `age`, and for the takeover a spare Pi 5
flashed from the same release, an iPad and a laptop enrolled on the box. The box's agent writes
its log to `journalctl -u box-backup`; Settings → Box → Backups shows the stick and the copies.

- [ ] [P5-12] Plug the stick in; Settings → Box → Backups shows it; press *Use this stick*.
      Record: the stick as shown (size, filesystem), and minutes until the first copy is listed
      (within 5 expected).
- [ ] [P5-12] Leave the journal idle for two hours, then `journalctl -u box-backup --since -2h`.
      Record: no new copy, and that the idle runs mounted nothing (no mount line in the log).
- [ ] [P5-12] Write a note. Record: the minutes until a new copy is listed (within the hour
      expected) and its reason.
- [ ] [P5-12] Pull the stick while a copy is being written (*Back up now*, then pull when the
      card says it is writing); put it back, then *Back up now* again.
      Record: the card's words after the pull, that the next run deleted the incomplete folder
      (no `.done`) and wrote a good copy, and that the older copies still read back.
- [ ] [P5-12] Switch the box off for 8 days (or move the date on by hand with no uplink), then
      boot. Record: minutes from boot until a `weekly` copy is listed.
- [ ] [P5-12] Take the stick to a Windows laptop with `age`: in one copy's folder,
      `age --decrypt --identity <a file holding the admin card's key> journal-export.json.age`
      (and `store.sqlite.age`, `box.age`), and compare `certutil -hashfile <file> SHA256` with
      `manifest.json`. Record: the hashes agree, the files decrypt, and with another key `age`
      says "no identity matched".
- [ ] [P5-12] Both cards printed from an iPad (`#/box/cards`). Record: the printer, that each
      card fits one A6 page, and that a phone's camera reads both QR codes — the wifi code joins
      the staff wifi, the backup-key code shows the 74 characters as text.
- [ ] [P5-12] The takeover, with a clock from "box dead": with the iPad and the laptop enrolled
      and working, unplug the box; put its stick into the spare, boot it, join its setup wifi,
      press its button, log in with the setup passphrase from the admin card, *Take over from a
      backup stick*, type or paste the backup key; no uplink. Record: the minutes from "box
      dead" until the iPad journals again, and that the iPad and the laptop came back on the same
      wifi and address with no certificate warning and no enrolment.
- [ ] [P5-12] Then plug an uplink into the spare. Record: the internet hub lists the successor
      (`ssh hub.bcentral.dk sudo bcentral box list`), its audit has `hub_taken_over`, and the old
      box is refused when it is switched on with an uplink.
- [ ] [P5-19] A USB 3 stick in a **blue** port (take one wifi adapter out for the minute).
      Record: Settings → Box → Backups says the stick is in a blue port and to move it to a
      black one, the top bar shows the chip, `sudo jq .backup.stick /data/status.json` has
      `"refused": "superspeed"`, `findmnt` lists no mount of the stick, and the same stick in
      the black port is used. Also record `cat /sys/block/sda/device/../../../../speed` (or
      the nearest `speed` file above the disk) in each port: 5000 and 480 expected.
- [ ] [P5-19] The same stick in a blue port of a spare in setup mode. Record: the takeover
      page shows the same sentence and offers no copy.
- [ ] [P5-19] Power pulled during a takeover, first moment: while the page says it is checking
      the copy. Record: the spare boots into setup mode again, the page says the takeover was
      cut off and the box is as it was, `ls -a /data` shows no `.takeover-*`, and a second
      takeover works.
- [ ] [P5-19] Second moment: at the switch. On a spare with SSH, run the takeover and pull the
      power the moment `ls /data/.takeover.json` first succeeds (`watch -n 0.2`). Record: after
      boot `journalctl -b -u box-data` has the line that finishes the list, the box is the
      restored one (staff wifi, address, the iPad journals without enrolling), and there is no
      `/data/.takeover.json`.
- [ ] [P5-19] Third moment: within ten seconds after the setup wifi has gone away (the switch
      is done, the box is applying the configuration). Record: the box boots as the restored
      one, and an hour later `ls -a /data` shows no `.before-takeover-*` and no `.takeover-*`.
- [ ] [P5-19] The old box switched on beside the spare, neither with an uplink, both wifi
      adapters in the spare. Record: the minutes until the top bar's red chip "Old box is
      back" (within five expected), the time and the access point's address on the box status
      page, and that the address is the old box's `wlan-ap` (`iw dev wlan-ap info` there).
- [ ] [P5-24] The old-box watch on the real adapter: on the spare, `sudo iw dev wlan-up scan`
      while the old box is on, with and without the spare's uplink joined on `wlan-up`, beside
      `sudo jq -r .apBssid` of the copy's `manifest.json` on the stick. Record: the `BSS` line of
      the old box as `iw` prints it (case and separators) beside the manifest's address, and
      whether the scan answered while associated or said "Device or resource busy".
- [ ] [P5-24] A takeover from a copy written before P5-24 (its `manifest.json` has no `apBssid`).
      Record: the box status page's row says the old box is not watched for
      (`sudo jq .backup.takeover.oldBoxWatched /data/status.json` is `false`), and no red chip
      comes when the old box is switched on beside it.
- [ ] [P5-19] After an update from the portal, and after one that rolled back (section
      14): the audit export has `box_update_started` with the admin's device and both versions,
      and `box_update_committed`, or `box_update_rolled_back` (a trial boot undone) or
      `box_update_failed` (never reached the trial boot) with its reason code, each once.

Never run outside tests (P5-12): each of these was only ever exercised against written examples
or in a container.

- [ ] [P5-12] `lsblk --json --bytes --output NAME,PATH,TYPE,TRAN,FSTYPE,LABEL,UUID,SIZE` with
      the stick in the black port. Record: the output (it replaces the parser's written
      examples), and whether Settings → Box → Backups shows the stick.
- [ ] [P5-12] An exFAT stick (the image adds no exFAT package; the kernel's driver mounts it).
      Record: whether *Use this stick* and a copy work as on FAT32.
- [ ] [P5-12] The three hub commands in the box's real container:
      `sudo docker exec bcentral-hub dotnet bcentral.dll backup-info`, and the agent's
      `backup-set` and `takeover` runs in `journalctl -u box-backup -u box-agent`.
      Record: `backup-info`'s output, and that the two runs ended without an error.
- [ ] [P5-19] `sudo iw dev wlan-up scan` on the box, with and without an uplink joined on
      `wlan-up`. Record: the first forty lines (they replace the hand-written scan fixtures in
      `box/agent/fixtures/iw-scan/`), and whether the scan works while associated or answers
      "Device or resource busy".
- [ ] [P5-19] An update with the Sigstore trust root out of reach (uplink with DNS and GitHub
      but `tuf-repo-cdn.sigstore.dev` blocked, or no cached root on a box that has never
      verified). Record: the card's sentence names the trust root and the host, and
      `sudo jq .update.reasonCode /data/status.json` — the code is read from cosign's error
      text, which only this shows to be right.
- [ ] [P5-12] The timer on a real boot: `systemctl list-timers box-backup.timer` after boot and
      an hour later. Record: the first run about 5 minutes after boot, then hourly.
- [ ] [P5-12] typage in Safari on `http://192.168.4.1`: the wizard's passwords step on an iPad
      (the backup key is made there) and the takeover step (the key encrypted to the box).
      Record: iPadOS version, and that neither step showed an error.

## 17. Last of all: the lost box

- [ ] [P4-11] On the workstation, with `lego` installed: `deploy/box-remove.sh test`.
      Record: the output, the exit code, whether the CA revoked the certificate.
- [ ] [P4-11] `ssh hub.bcentral.dk sudo bcentral box list` and `dig +short A test.box.bcentral.dk`.
      Record: the box is revoked, the name is gone.
