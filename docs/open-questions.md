# Open questions for the users

Questions that only the staff can answer. Each one names what is built today, the options,
and what each costs. Take them to the association before the first drill.

## 1. One journal or one per incident? (raised 2026-10-29 — **closed 2026-12-05** after the first drill: model A, one open operation, points with assigned radios, tags by rule; see `docs/decisions.md` and task P4-14)

**Today:** several incidents can be open at once, and an incoming message lands in whichever
incident the operator happens to be looking at. That is a guess, and it is wrong: the radio
does not know which incident Hans is answering. Only roger is unambiguous (`R12` belongs to
`#12`, and `#12` has an incident). Free text has no deterministic home.

**Question for the staff:** when the power is out and three things are happening at once —
water in no. 4, a tree on Søndergade, a resident without medication — do you keep one journal
for the night, or three?

**Option A — one open journal at a time, incidents as labels.** One staff journal per operation
(the paper practice); the three things are cases inside it, set on an entry by the operator or
inherited from the `#n` a roger answers. Everything incoming lands in the open journal, always.
"Only case 2" is a filter. A message arriving with no journal open waits visibly in a queue.
Small change: the app allows one open incident per device, and a later optional `caseLabel`
on entries. One click fewer per incoming message.

**Option B — inbox and manual assignment.** Incoming messages land in an inbox with no
incident; the operator stamps each with one, like a message clerk with a case-number stamp.
Deterministic, but one more click on every incoming message at 03:00, and a contract change
(`incidentId` optional on `message_in`, a new `assign` entry type).

**Until decided:** nothing is changed in the app. Test with one incident open at a time.

**Built meanwhile (2026-11-16, P3-05): points.** Any journal line can be opened as a *point*
(*punkt*) with a title — "this is now open until handled" — closed with a reason and
reopened; the open points are a card in the journal's side column and the first list on the
handover page. That is the light answer to "several things going on in one journal": the
things to follow up on are named and listed, without cases, labels or an inbox. The question
itself — one journal or one per incident — stays open for the users.

## 2. Open items: newest first, or most overdue first? (raised 2026-10-29 — closed 2026-12-05: with roger gone the list is "undelivered messages", oldest first by definition)

**Resolved by P4-00 (2026-12-05):** the journal's side card and the handover's list are
"Undelivered messages" — radio messages not yet at the recipient's radio — oldest first in
both: the groups of the side card in the order of their oldest message, the messages within a
group oldest first. A delivered message leaves the list; nothing waits for a human answer.
The question is moot.

**As it was:** the open-items panel (messages not yet roger'd) is newest first, like every other
list. With 25 open, the one that has waited longest is at the bottom.

**Question for the staff:** when you glance at the open items, do you want to see what you
just sent, or what has gone unanswered longest?

**Options:** newest first (consistent with the journal), or oldest-open first (the overdue one
on top, like the "last heard from" panel). One line of code either way; the answer is about
how the staff work.

## 3. (next)
