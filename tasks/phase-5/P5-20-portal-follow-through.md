# P5-20 — The portal follows: what the box now reports, the UPS choice, the takeover, tables that fit

**Depends on:** P5-17, P5-18, P5-19
**Model:** claude-opus-5-5

## Goal

The box reports and accepts things since P5-05 … P5-19 that the portal neither shows nor
offers. An admin should not need `box.json` over SSH for any of them.

## Read first

`app/src/lib/boxStatus.ts`, `app/src/lib/boxConfig.ts`, the box status page, Settings → Box
and the setup wizard's first screen, the backups and update cards, the devices table,
`app/src/screens.test.ts` and the screenshot script, `docs/screens/`,
`contract/sync-api.openapi.yaml` (`BoxStatus`, `BoxConfig`, `TakeoverStatus`),
`tasks/phase-5/reports/P5-03.md`, `P5-05.md`, `P5-11.md`, `P5-12.md`, `P5-13.md`, and the
reports of P5-17, P5-18 and P5-19.

## Scope

In:
- **The box status page** gains rows, each from one field, none derived:
  - the uplink's `reconcileCount` with its last reason (P5-05);
  - `system.swapBytes`, shown only when it is above 0, as a warning (the box has no swap);
  - the display block (P5-13): model, the screen it shows, when it last drew, the QR
    state, and `display.error` as a warning row when set;
  - GNSS: `gnssFixReason` as a sentence for each of its five values (P5-17);
    `receiver_off` says that the receiver is switched off and that `gps on` is sent to the
    radio when the kit is built (`docs/box-hardware.md`).
  The `led` word is not shown (the LED shows it).
- **Settings → Box → Power** (P5-13): one choice, "UPS", with two options — "Geekworm X1202
  / DFRobot FIT0992" sets `power.lossGpio` to 6, "Other or none" sets it to null (the
  battery's trend decides, as before P5-13). No free number field. A value set by hand that
  is neither is shown as a third, read-only line and is not changed by saving the page.
- **Settings → Box → Display**: the rotation, 0 or 180 (P5-18), beside the model and the QR
  switch.
- **The takeover** (P5-12, P5-19): Settings → Box says, when `takeover` is set, that this
  box took over from which box, when, and from which copy, and shows the old-box warning
  there too. The setup wizard's first screen says whether an adopted stick is present and
  how many copies it holds, with the newest one's time, before the takeover step is opened.
  The backups card shows the SuperSpeed refusal with its sentence.
- **Tables that fit** (P5-03): at 1280 px the devices table and the Interfaces table stay
  inside their cards with no sideways scroll; below 1440 px the Sessions column moves under
  the device's name and the row's actions under the row. The wizard's done screen no longer
  shows "in setup" in the top bar once the box has switched.
- **Screens**: `npm run screenshots` after everything; `docs/screens/label-*` are deleted
  (the label is two cards since P5-12); new captures for the update card (P5-11), the two
  cards, the backups card, the takeover step, and the power and display cards; the screens
  test lists them.
- **e2e**: with the fake companion at `gnss fix` the status page's GNSS row reads the fix
  sentence; at searching, the searching one.

Every new string in English and Danish; P5-21 reviews the Danish.

Out: plural forms and the review of the Danish (P5-21); the display's language (P5-21); any
change to the contract (this task shows what is there; a missing field is reported, not
added).

## Acceptance

- App tests, lint and e2e green; the screens test lists the new captures.
- The report shows the status page, the power card and the wizard's first screen with a
  stick, at 1280 × 720.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run screenshots
npm run e2e
```
