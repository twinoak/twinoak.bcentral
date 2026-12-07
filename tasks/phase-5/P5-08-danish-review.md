# P5-08 — Danish review of every phase-4 string

**Depends on:** P5-03
**Model:** claude-opus-5-5

## Goal

Every Danish string the phase-4 sessions wrote (about 600 keys across P4-00, P4-06, P4-10,
P4-13, P4-14, P4-16, P4-18 and P5-03) reads like the staff guide, not like a translation:
plain words, the association's own terms, no anglicisms, one word for one thing throughout.
The maintainer gets one table of what changed and why, to skim in ten minutes.

## Read first

`tasks/CONVENTIONS.md` (the i18n rules: `en.json` is the reference, `da.json` complete,
the vocabulary: *indsats*, *punkt*, *stab*, *boks*, *registrering*, *bud*, *øvelse*,
*tilknyttet*, *opgivet*, *leveret*), `app/src/i18n/da.json`, `app/src/i18n/en.json`, the
i18n tables in the phase-4 reports (the sessions' own doubts are marked there),
`docs/design.md` (tone), `app/README.md` (the staff guide, the same voice).

## Scope

In:
- Every key added or changed since P4-00 (the reports' tables are the list; `git log -p
  --since=2026-12-05 -- app/src/i18n/da.json` is the proof) read against the rules; changed
  where it is wrong, stiff, inconsistent with the vocabulary, or longer than the English for
  no reason; untouched where it is right. The glossary in `CONVENTIONS.md` extended with
  every term that had two Danish words in the files.
- Placeholders, plurals and the `{n}`-forms checked against the English; a key whose
  English is itself unclear is listed, not rewritten.
- The staff guide (`app/README.md`) and the kit label's Danish read in the same pass.
- The report: a table — key, before, after, reason — sorted by screen; the keys left alone
  counted, not listed.

Out: English copy; new keys.

## Acceptance

- `npm run test` green (the i18n completeness test); the screenshot set regenerated in the
  foreground so the captures show the final Danish; the table in the report.

## Verify

```
cd app && npm run check && npm run test && npm run screenshots
```
