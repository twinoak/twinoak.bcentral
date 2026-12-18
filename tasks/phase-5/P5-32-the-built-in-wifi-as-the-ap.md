# P5-32 — The Pi's built-in wifi as the staff AP when no adapter is in the AP port

**Depends on:** —

## Goal

The two ALFA adapters are backordered for weeks. The Pi 5 and its other parts are not, and
the maintainer wants to start on real hardware now: the staff wifi on the Pi's built-in radio
and the Ethernet port as the uplink to the internet (the `ethernet` uplink kind exists).

Today the image cannot do that. `box/boot/bcentral.txt` turns the built-in wifi off
(`dtoverlay=disable-wifi`), the AP is only ever a USB adapter in the port labelled AP
(`box/udev/70-bcentral-wifi.rules`), and without one `box-hostapd` fails and `box-fallback`
opens the portal on the Ethernet port for link-local peers only. A box on a home router's
cable with no adapter has no staff wifi and no portal anyone can reach.

The adapter stays the primary AP (`docs/box-hardware.md`): the built-in radio has a poor
antenna, and reports put its firmware's limit at about eight clients. The built-in radio
becomes the AP when, and only when, no adapter is in the AP port.

## Read first

`docs/box-hardware.md` (the wifi rows, the udev naming, why the built-in radio is off),
`box/boot/bcentral.txt`, `box/udev/70-bcentral-wifi.rules`, `box/systemd/box-hostapd.service`,
`box/bin/box-hostapd`, `box/bin/box-fallback`, `box/hostapd/`, `box/agent/box_agent_render.py`
(`hostapd_conf`, the band choice, `max_num_sta`), `box/agent/box_agent.py` (the `wifi` and
`uplink` items, the status's wifi block, the interface the uplink kind `wifi` uses),
`box/agent/box_backup.py` (`AP_ADDRESS`, the old-box watch), `box/networkmanager/`,
`box/nftables/bcentral.nft`, `box/bin/box-ssh`, the LED and panel display states
(`box/README.md`), `box/check.sh` and `box/verify-image.sh` (every check that names
`disable-wifi`, `wlan-ap` or the udev rule), the portal's uplink step and the box status card,
`contract/sync-api.openapi.yaml` (`BoxStatus`, the wifi and uplink blocks),
`docs/manual-acceptance.md` (sections on the wifi, the uplink and the fallback),
`docs/security.md` ("On the box"), `docs/open-questions.md` 4.50.

## Scope

In:
- **Which radio is the AP (4.50), one rule:** a wifi device in the AP port at boot is the AP,
  as today. Otherwise the built-in radio is. The choice is made once per boot from which
  devices are present, never from the order in which they appear, and a change of hardware
  takes effect at the next boot. The report shows why the choice cannot depend on which of
  the two devices the kernel finds first (the built-in radio is on SDIO, the adapters on USB).
  Bluetooth stays off.
- **The built-in radio has a name of its own** when it is not the AP, matched by its platform
  path (VERIFY on the real Pi, with the command in the rule's comment, as the USB rule has).
  It is never the uplink: no NetworkManager profile, no scan, not in the firewall's uplink
  list. When an adapter is the AP, the built-in radio is kept down (rfkill or its equivalent),
  so it radiates nothing.
- **When the built-in radio is the AP:**
  - the same SSID, passphrase, WPA2-PSK and band rule as an adapter (5 GHz channel 36 when
    its phy lists it, else 2.4 GHz channel 6). Any hostapd option the built-in radio's
    driver (`brcmfmac`) refuses is left out for that radio only, by a rule in the renderer
    with its reason beside it. Golden files for both shapes, both checked by `box/check.sh`
    with hostapd as today.
  - `max_num_sta` is 8, a named constant with its source beside it.
  - the uplink kind `wifi` is refused in the portal and by the agent while no adapter is in
    the UPLINK port, with a sentence that says why. The built-in radio is never AP and client
    at once (reports of firmware crashes on trixie).
  - the status says which radio is the AP (`adapter` or `built-in`) and the client limit.
    The box status card and the panel display show one line when it is the built-in radio,
    in both languages: the staff wifi is on the Pi's own radio, for at most 8 devices, until
    an adapter is in the AP port.
  - `box-fallback` is not started: there is an AP. With neither an adapter nor a working
    built-in radio, everything is as today.
- **Nothing else changes for an adapter.** The udev rule for the two USB ports, the golden
  hostapd files and every check of them stay as they are. `docs/box-hardware.md`'s row for
  the built-in wifi says what it is now and keeps the reasons it is not the primary.
- **The backup and the old-box watch** read the AP's address from `wlan-ap` whichever radio
  it is; a test holds that a copy made on the built-in radio carries its address.
- **Checks.** `box/check.sh` and `box/verify-image.sh` change from "onboard wifi off" to the
  new invariants: Bluetooth off, the built-in radio named by its path, never in the uplink
  list, never in a NetworkManager profile.
- **The manual list** gets the lines no machine here can show, none ticked: the platform path
  on the real Pi; hostapd up on the built-in radio at 5 GHz channel 36 (or the reason it is
  not); the client limit tested with as many devices as are at hand; the range through the
  chosen enclosure with the lid closed; the Ethernet uplink on a home router (DHCP, the
  forwarding from the AP network to the internet and never into the router's LAN); and an
  adapter plugged into the AP port and the box rebooted (the adapter takes over, the built-in
  radio is quiet).

Out: AP and client on the built-in radio at once; more than one AP; the panel display's
driver (the display has not arrived); a different number of clients for an adapter.

## Acceptance

- `box/check.sh`, the agent's tests, app tests, hub tests and e2e green.
- The report names every file that knew the built-in radio was off, and what each says now.

## Verify

```
box/check.sh
cd app && npm run check && npm run lint && npm run format:check && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
npm run e2e
```
