# P5-05 — Box agent and image follow-through

**Depends on:** P5-02

## Goal

The box keeps itself right without a login: the uplink profile is reconciled, the LED says
what the agent knows, the setup scan does not run forever, the first-boot units of trixie
do not run every boot under the overlay, the package versions are pinned, and the Pi OS
leftovers that serve no box are gone. The checks that need the real Pi are listed, not
guessed.

## Read first

The *Follow-ups* and *Open questions* of reports P4-08, P4-09, P4-18, P4-19;
`box/agent/*`, `box/provision.sh`, `box/pi-gen/*`, `box/systemd/*`, `box/check.sh`,
`docs/box-hardware.md`, `docs/manual-acceptance.md` (P5-00), `tasks/CONVENTIONS.md` (Box).

## Scope

In — all checkable in `box/check.sh` without a Pi:
- **Reconcile**: every 60 s the agent compares NetworkManager's state with `box.json` and
  brings a dropped uplink profile back (state-checked: `nmcli up` never on an active
  profile), with a counter in `status.json`.
- **LED**: the agent computes `led` (`setup`, `operational`, `cert_soon`, `no_uplink`,
  `on_battery`, `powering_off`) and `box-led` reads that field only.
- **Setup scan** only while `ap.clients` is not empty; `power.history` stays in the status.
- **Settings file**: `/data/box/agent.env` for `BOX_POWER_OFF_PERCENT` and whatever follows;
  `box.env` holds secrets only (and `BOX_ACME_EMAIL` from P5-02's `certificate.email`).
- **Trixie under the overlay**: the first-boot-only units that `ConditionFirstBoot` would run
  every boot are found (`systemd-firstboot.service` and what `box/verify-image.sh` lists) and
  masked; `swapon --show` empty is a check; `raspberrypi-net-mods`, `rpi-usb-gadget` removed
  explicitly; the consumer of the `resize` word written into `box/build.md` when the real box
  answers (left marked until then).
- **Pins**: `DOCKER_CE_VERSION=5:29.10.1-1~debian.13~trixie`,
  `DOCKER_COMPOSE_PLUGIN_VERSION=5.8.1-1~debian.13~trixie` (P4-19's record) and the kernel
  version the image shipped with, in `provision.sh` and `box/build.md`; `compose ≥ 2.24`
  asserted for `env_file: required: false`.
- **Small**: `box-apt` opens port 80 only while apt runs; the NetworkManager keyfiles get a
  validator in the check container (`network-manager` added to `box/check/Dockerfile`);
  `box_presence.py`'s file mode made even with the agent's; `hostnamectl` replaced by the
  hostname from `/data` at every boot if P4-09 did not already (verify, report).
- **"After the real box" list** in the report, untouched here: the udev `ID_PATH` values,
  the T096's product id, the UPS fuel gauge (MAX17043 at 0x36?) and its charger state, the
  power button's second and long press, the netplan migration question, Firefox's probe
  body, `/run/chrony.meshcore.sock` permissions.

Out: the hub; anything that needs the Pi (listed, not done).

## Acceptance

- `box/check.sh` green, the agent's tests green (goldens regenerated where the renderer
  changed, the diff explained), `box/verify-image.sh` extended for the masked units and the
  pins; a local image build passes it (time and size in the report).

## Verify

```
box/check.sh
```
