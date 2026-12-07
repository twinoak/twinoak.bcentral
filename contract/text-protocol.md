# Text protocol

Version 2, 2026-12-05. Version 1 (2026-10-28) numbered every radio message `#n` and parsed
`R` / `Rn` replies as a human confirmation ("roger"). The first drill showed that it did not
work in practice — people did not send it, and the staff were left with a list nobody could
clear — so version 2 drops it entirely. Nothing in the text of a message is parsed any more.

## Identity

A counterparty is identified by the radio's public key, never by its name. Names live in the
register and can change; keys do not.

## Outgoing: staff → field

The text is sent as typed, with one exception: in a drill incident it is prefixed `ØVELSE `
(the on-air word is the same in both UI languages). No numbering, no markers.

Length: a MeshCore text message is at most 160 bytes of UTF-8. Danish letters cost two bytes
each; the drill prefix costs eight. The hub counts bytes and refuses over the limit. A text
with a control character other than tab, line feed and carriage return is refused too (400
`invalid_body` at `/text`, the schema's `multiLine` pattern, P5-02).

## Incoming: field → staff

Every incoming message is stored as `message_in`, as received. Nothing is parsed; nothing
changes any status. A reply is linked to the message it answers only when the operator links
it (a `refersTo` set by hand), never by a rule.

One exception to "as received" (P5-02): the journal's texts carry no control characters but
tab, line feed and carriage return (`journal.schema.json`, `multiLine`), because the app, the
board, the print and the verifier's report render them. A radio does not ask the schema, so the
hub stores an incoming text with every other control character (U+0000–U+0008, U+000B, U+000C,
U+000E–U+001F, U+007F) replaced by U+FFFD, one for one — the message is never dropped for it —
and computes the `dedupeKey` over the text exactly as the radio delivered it, so a second
delivery of the same bytes is still the same message.

## Status of an outgoing radio message

Status is never stored on the message itself. It is derived from `status_change` entries that
refer to it, and the latest one wins:

| Status | Set when |
| --- | --- |
| `pending` | no `sent` exists yet (implicit — never written) |
| `sent` | the companion accepted and transmitted the message |
| `delivered` | the companion reported the delivery receipt (ACK) — the message is at the recipient's radio; this is the end of the chain |
| `given_up` | the hub stopped retrying (configurable attempts, same timestamp on every resend), or the operator gave up by hand with a reason |

A `given_up` message can go back to `sent` by a retry. `delivered` is final. Whether a
delivered message has been *acted on* is not a property of the message: the staff open a
*point* on it if it needs following up (`journal.schema.json`, `point`).

Messages on other transports (`phone`, `courier`, `verbal`) have no status chain; they are
records.

## Send to all

Send-to-all expands into one `message_out` per recipient, each with its own status, all
carrying the same `batchId`. Each recipient costs one packet of airtime; the hub spaces
transmissions by a configured gap and pauses while no radio is connected.
