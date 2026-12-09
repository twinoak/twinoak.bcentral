# P5-21 — Strings, second pass: plural forms, the unclear English, Danish for what phase 5 added, the display's language

**Depends on:** P5-16, P5-20
**Model:** claude-opus-5-5

## Goal

P5-08 reviewed the Danish of phase 4 and listed what it could not fix alone: `t()` has no
plural, so the app says "1 dage tilbage"; six English strings are unclear in themselves; and
everything P5-11 … P5-20 added has had no review. The box's display speaks English only.

## Read first

`tasks/CONVENTIONS.md` (the language rules), `tasks/phase-5/reports/P5-08.md` (the
follow-ups, the open questions and the word list its changes imply: lukket ind, spærret,
record, post, boksen for the agent), `app/src/i18n/` (`index.svelte.ts`, `en.json`,
`da.json`), `app/src/conventions.test.ts`, `box/agent/box_display_screens.py` and
`display-golden/`, `contract/sync-api.openapi.yaml` (`BoxConfig.display`, the update reason
codes of P5-19), the reports of P5-11, P5-12, P5-13 and P5-15 … P5-20,
`docs/open-questions.md` 4.23 and 4.24.

## Scope

In:
- **Plural forms.** A key may have the variants `<key>.one` and `<key>.other`. `t(key,
  {n})` takes `.one` when `n` is exactly 1 and `.other` for every other number, and the
  bare key when neither variant exists; both languages have exactly these two forms. The
  keys P5-08 listed get both (`box.cert.*`, `popover.cert.warn`, `sync.registerReplaced`,
  `sync.rejected*`, `sync.numbers`, `box.status.verify.*`), and every other key with `{n}`
  is looked at. A test finds every key with `{n}` and fails unless it has both variants or
  stands on a short list of exceptions with the reason beside it.
- **The six English strings** of P5-08's follow-ups are rewritten, and their Danish with
  them: `enrol.elsewhere`; `box.wizard.passwords.adminHelp` (the admin password is on the
  admin card, P5-12); `box.label.onlineWithin` and `box.card.certificateHelp` ("at least
  every 60 days"); `box.wizard.certificate.help.manual` and `box.wizard.done.cert.manual`
  (no task id, and the box shows a TXT record to create); `box.error.not_implemented`;
  `box.reset.help`. A test fails on any user-visible string that holds a task id
  (`P` digits `-` digits).
- **The two cards have one name each** in both languages, used everywhere the old "kit
  label" / "kassens mærkat" still stands (`login.passwordHelp` and the wizard's help texts
  among them). The task proposes the Danish pair in its report and uses it throughout.
- **Everything phase 5 added** (the update card, backups, the takeover, the two cards, the
  display and power settings, the pairing card of P5-15, the notices and the rejected list
  of P5-16, the status rows of P5-20) is reviewed in Danish in one pass, by the rules and
  with the word list of P5-08, and reported as P5-08 did: key, before, after, reason.
- **Update reasons** (P5-19): each code has its Danish and English sentence in the app; a
  test walks the contract's enum and fails on a missing key.
- **The display's language (4.23).** `display.language`, `da` or `en`, in the contract and
  the configuration's validation. The wizard sets it from the language of the browser that
  runs it (a language tag starting with `da` gives `da`, anything else `en`); Settings →
  Box → Display can change it. The screens take their texts from one table per language in
  `box_display_screens.py`; a test fails on a key missing from either. Golden pictures for
  both languages on both displays, and one that shows æ, ø and å drawn with the font the
  image carries.

Not decided here (4.24, the staff's): "Tavlen" and "Løsn" stay as they are.

Out: new features; the layout of the two cards; any string's meaning (a string that is
wrong about what the system does is reported, not rewritten into something else).

## Acceptance

- App tests and lint, `box/check.sh`, hub tests and e2e green.
- The report's tables: plural keys, the rewritten English, the Danish changes, and the
  display's texts in both languages.

## Verify

```
cd app && npm run check && npm run lint && npm run test
box/check.sh
cd hub && dotnet build -warnaserror && dotnet test
npm run e2e
```
