# P5-18 — The box agent and the image, second round: the firewall set, box-apt, the LED, the display turned round

**Depends on:** P5-17

## Goal

The agent's loose ends from P5-05 and P5-13: two places where the firewall can end up more
open or more closed than the configuration says, an LED that lags, and small things the
real enclosure will ask for.

## Read first

`box/agent/box_agent.py` (the uplink reconcile, the status write, the time block),
`box/agent/box_agent_parse.py`, `box/bin/box-apt`, `box/nftables/bcentral.nft`,
`box/bin/box-led`, `box/agent/box_display.py`, `box_display_screens.py`, the two `box_epd_*`
drivers and `display-golden/`, `box/provision.sh`, `box/verify-image.sh`, `box/check.sh`,
`contract/sync-api.openapi.yaml` (`BoxConfig.display`, `BoxStatus`),
`tasks/phase-5/reports/P5-04.md`, `P5-05.md`, `P5-13.md`, `hardware/enclosure/README.md`.

## Scope

In:
- **The firewall's uplink set after a reload** (P5-05): `systemctl reload nftables` empties
  the live set and leaves the agent's file as it was, so the reconcile, which compares
  texts, sees nothing. The reconcile reads the live set (`nft -j list set inet bcentral
  uplink`, parsed as JSON) and holds it against the applied uplink; a difference is put
  right and counted in `uplink.reconcileCount` with the reason `firewall set`. Test with the
  fake system returning an empty set.
- **`box-apt` killed** (P5-05): outbound port 80 must close however the command ends,
  `kill -9` included, which a shell trap cannot promise. `box-apt` runs `apt-get` in a
  transient unit (`systemd-run --wait --collect`, the terminal passed through) whose
  `ExecStopPost` empties the `apt` chain, so systemd closes the port whatever happens to
  the caller; one run at a time stays. `box/check.sh` holds the unit's line and that the
  script itself adds no rule outside it. Manual line `[P5-18]`: `kill -9` during
  `box-apt update`, the chain is empty within a second.
- **The LED follows at once** (P5-05): when the `led` word changes, the agent writes
  `status.json` then, not at the next interval; nothing else about the write rhythm
  changes, and `box-led` stays as it is. Test: a change between two ticks is on disk before
  the second tick.
- **`chronyc` once** (P5-04, P5-05): `chronyc -c -m sources tracking` in one call, the
  answer split by the order of the commands; the parser's fixture is a real answer taken
  in the check container if chronyd can run there, otherwise written from chrony's
  documentation and added to the manual list as a line to compare on the box.
- **`gnssFix`** in `companion-clock.json`: null, true or false; the word `unknown` is
  refused now that the hub no longer writes it (P5-17).
- **No test code in the image** (P5-13): `provision.sh` installs the agent's modules from an
  explicit list; `test_*.py`, `fixtures/`, `golden/` and `display-golden/` are not on it;
  `verify-image.sh` asserts that no `test_*.py` lies under `/usr/lib/bcentral`.
- **The display turned round**: `display.rotation`, `0` or `180` (contract, the
  configuration's validation, default `0`); the drivers rotate the finished picture before
  sending it; a test shows each 180 picture is its 0 golden rotated, pixel for pixel. The
  enclosure decides which way up the panel sits (`hardware/enclosure/`), so the setting
  exists before the lid does.

Out: the display's language and its Danish (P5-21); backups and updates (P5-19); the
portal's controls for the new settings (P5-20).

## Acceptance

- `box/check.sh`, hub and app tests green (the contract changed).
- The report shows `nft list chain inet bcentral apt` after a killed `box-apt` in the check
  container if systemd can run there, and says so if it cannot (then the manual line is the
  proof).

## Verify

```
box/check.sh
cd hub && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
npm run e2e
```
