# P5-36 — The 4.26" e-paper display

**Depends on:** —
**Model:** claude-opus-5-5

## Goal

The panel on the box is the **Waveshare 4.26inch e-Paper HAT, 800 × 480, black/white, SPI**,
not the 5" (960 × 552) the box was built for: the 5" was out of stock. With
`display.model: waveshare-5in` the box draws on it (the pins, SPI and the panel's wake and
refresh work on the real Pi, 2026-12-19) but the picture runs off the glass.

## Read first

`box/agent/box_display.py`, `box/agent/box_display_screens.py`, `box/agent/box_epd.py`,
`box/agent/box_epd_waveshare_5in.py`, `box/agent/box_epd_waveshare_2in9_v2.py`,
`box/agent/display-golden/`, `box/agent/test_box_display.py`, `box/README.md` ("The display"),
`contract/sync-api.openapi.yaml` (`display.model`), the portal's display choice
(`app/src/lib/boxConfig.ts`, `BoxPage.svelte`), `docs/box-hardware.md`,
`docs/open-questions.md` 4.54.

## Scope

In:
- **A driver**, `box_epd_waveshare_4in26.py` (`size`, `init`, `show`, `sleep`), with the command
  sequence of Waveshare's reference code for this panel (`github.com/waveshareteam/e-Paper`, the
  Python driver for the 4.26", at a commit named in the file, as the other two name theirs). The
  report quotes the controller and the init sequence it follows, and what differs from the 5".
- **`display.model: waveshare-4in26`** in the contract's enum, the agent, the portal's choice
  (both languages) and `docs/box-hardware.md`, which names the 4.26" as the panel fitted.
- **The five screens laid out for 800 × 480**: the box name's letter height, the QR code's
  module size (every valid wifi must fit, as on the 5"; the report gives the smallest module for
  a 63-character passphrase), the lines that are cut. Golden pictures for every screen in both
  languages; the 5" and 2.9" goldens unchanged.
- **A manual line**: the picture on the real panel, each screen, rotation 0 and 180.

Out: grey levels or partial refresh; removing the 5" or 2.9" drivers; the enclosure's window
and retainer for the 4.26" (`hardware/enclosure/`, done by hand with CadQuery).

## Acceptance

- `box/check.sh` green (the agent's tests, the goldens), app tests, contract lint.
- The report shows every screen's golden for the 4.26" in Danish.

## Verify

```
box/check.sh
cd app && npm run check && npm run lint && npm run format:check && npm run test
npm --prefix contract run lint
```
