# Threat model

Written 2026-12-06 (P4-17), against the hub, the box and the app as built through P4-16. The
question it answers: for every way in that `docs/security.md` names, which control stops it, and
**which test attacks that control and fails to get through**. The tests were written by a session
that did not build the controls, against the running system — a real hub in process
(`WebApplicationFactory`), the box agent against a fake system, a browser against the e2e stack — so
the work is not grading itself.

How to read a test id:

- `Adversarial.<Class>.<Test>` — `hub/BCentral.Hub.Tests/Adversarial/`, one class per theme,
  `dotnet test` runs them; the class names are `TenantIsolationTests`, `OwnershipTests`,
  `AuthTests`, `SignatureTests`, `LimitsTests`, `HeadersAndCookiesTests`, `LogTests`, `SqlTests`.
- `Http.<Class>.<Test>` and `<Class>.<Test>` — the hub's earlier tests (P4-03 … P4-16), where a
  control was already attacked by the task that built it; named here so the table is complete.
- `check.sh: <section>` — a line of `box/check.sh`; the adversarial section runs
  `box/check/adversarial.py`.
- `e2e U1 … U4` — `e2e/uninvited.spec.ts`, the scenario "the uninvited"; `e2e 12b` — the
  walkthrough's signed-entries step.
- **manual** — the reviewer's step, with the tool to use; **no test** — why, and what would close it.

## Assets

The journal (who said what, when, where; residents' names, phones, addresses), the register, the
ability to send on the association's radio, the association's two passwords and its wifi
passphrase, the box as a device on two networks, and the hub's own signing key.

## The entry points of docs/security.md

| Asset | Attacker / entry point | Control | Test |
| --- | --- | --- | --- |
| journal, register | anyone on the internet → `hub.bcentral.dk`, a login without an enrolled device | login is association + **enrolled device** (key pair) + staff password: an unknown device is 403 whatever it sends | `Http.AuthTests.Login_without_enrolment_is_403_and_a_body_naming_a_role_is_refused`; `e2e U1` (every API call without a session is 401) |
| journal, register | the same, with a stolen staff password | the password alone opens nothing: a signature by the device's key is required first | `Adversarial.AuthTests.A_signature_with_the_wrong_key_is_bad_signature`; `Http.AuthTests.Challenge_then_signed_login_gives_a_session_and_the_password_only_on_first_contact` |
| passwords | guessing the staff or admin password | lockout: 5 failures per device, 20 per address, 15 minutes, with `Retry-After` | `Adversarial.AuthTests.The_admin_bootstrap_with_a_wrong_password_twenty_times_locks_the_address_out`; `Http.AuthTests.Lockout_after_five_failed_logins_with_Retry_After` |
| everything behind the API | an unauthenticated request to any route | nothing but `/auth/*`, `/healthz`, `/version`, the identity and the app answers without a session; everything else 401 `session_required` | `e2e U1` (a walk over the served contract from a stranger's browser); `deploy/check-headers.sh` (manual, against the deployed hubs) |
| journal, register | another association on the same internet hub | tenant id on every row and session; a request naming another tenant's id is 404 or `unknown_*`; nothing is enumerable | `Adversarial.TenantIsolationTests.Every_route_called_with_A_s_session_and_B_s_ids_is_404_and_touches_no_row_of_B`, `…Sync_summary_and_since_never_list_the_other_association_s_devices`, `…SSE_for_A_never_carries_an_event_of_B`, `…B_s_invitation_code_enrols_into_B_only_and_A_cannot_touch_the_newcomer`; `Adversarial.SqlTests.*`; `Http.SyncTests.Cross_tenant_ids_are_404_and_tenants_cannot_read_write_or_enumerate_each_other` |
| the radio, the box | another association's device on a box | the radio and the portal are the box's home association's: a session of another tenant gets 503 `no_radio_here` and 404 on `/box/*` (added by P4-17, see below) | `Adversarial.TenantIsolationTests.Radio_routes_with_the_other_association_s_ids_are_404_and_from_its_device_no_radio_here`, `…Box_routes_from_a_device_of_another_association_are_404` |
| the box, the LAN behind it | someone with the wifi passphrase → the box | WPA2-PSK with a generated passphrase; AP client isolation; the AP network never reaches the uplink's private ranges; only the hub and the portal listen on the AP | `check.sh: hostapd` (`wpa=2`, `rsn_pairwise=CCMP`, `ap_isolate=1`), `check.sh: nftables` (input/forward/output policy drop, the `never_forward` set with every private range, masquerade from the AP network only); the hub still wants an enrolled device: `e2e U1` |
| the box's ports | the OS image from the wifi and from the uplink side | `nftables` drops everything inbound but 53, 67, 80 (redirect), 443 on the AP and everything on an uplink; SSH off by default and never on an uplink | `check.sh: nftables`, `check.sh: box-ssh` (never an uplink); **manual**: `nmap -sS -sU --top-ports 100` from a client on the box wifi shows 53, 67, 80, 443 only, from the uplink side nothing answers (the task's acceptance line; no Pi here) |
| the association | a device with the staff password but not enrolled | enrolment is vouching: a 6-digit code minted by a logged-in device, 5 minutes, single use, 5 wrong guesses kill it, 10 in 15 minutes kill every open code and pause minting; the role comes from the code, never the body | `Adversarial.AuthTests.A_code_guessed_six_times_is_dead_for_its_holder`, `…Ten_wrong_codes_in_the_association_then_a_right_one_is_refused_and_minting_is_paused`, `…An_expired_code_is_410`, `…Role_hub_in_a_browser_s_enrol_body_is_403_role_not_claimable`, `…Enrolling_with_an_already_used_publicKey_is_409`; `e2e U3` (the code dies when its time is up, on the stack), `e2e U2` (a used code enrols nobody else) |
| journal, register | a lost or stolen device | revoked in the portal: its sessions die at once, its stream is closed, its login and re-enrolment are refused, its later entries are `device_revoked` on every hub | `Adversarial.AuthTests.A_login_for_a_revoked_device_is_403_and_its_session_cookie_is_dead`; `e2e U2` (revoked from the portal: the stream closed within 5 s, the app logged out, a note impossible); `Http.EventsTests.A_revoked_device_s_stream_is_closed_at_once`; `Http.SyncTests.Devices_sync_as_tenant_data_and_an_enrolled_device_logs_in_on_the_second_hub` (the revocation is sticky across hubs) |
| the association | a lost or stolen box | its hub device is revoked on the internet hub: sessions die, nothing it signs is accepted from that moment, whatever the timestamps; its name leaves the CORS allowlist; the passwords are rotated from the remaining box | `Adversarial.AuthTests.A_peer_pushing_entries_of_a_revoked_device_dated_before_the_revocation_is_device_revoked_and_a_revoked_peer_is_401`; `Http.CliTests.Box_revoke_revokes_the_paired_box_and_box_list_shows_it`; `Http.PeerSyncTests.A_box_the_internet_hub_has_revoked_is_refused_from_that_moment_whatever_its_timestamps`; `Http.PasswordSyncTests.*` (the rotation reaches every hub) |
| the box's name | a lost box keeps its certificate and DNS token | `box-remove.sh` deletes the token and the records and revokes the certificates through a fresh ACME account | `check.sh: deploy` (`box-remove.sh --dry-run` against its golden: every request and command); **manual**: the real revocation needs the CA and the zone (`deploy/README.md` §9); the remaining exposure is the certificate's lifetime, at most 90 days, and `docs/security.md` says so |
| the journal between hubs | box ↔ internet hub: a forged peer, a replayed login | no shared secret: each hub is a device of role `hub` on the other, enrolled with a one-time pairing code (16 base32 characters, 24 h); peers log in by challenge-response like browsers; a nonce is one hub's and single use; the box initiates every connection | `Adversarial.AuthTests.A_nonce_of_hub_A_used_on_hub_B_is_bad_nonce`, `…A_replayed_nonce_is_bad_nonce`; `Http.PeerTests.A_box_pairs_with_the_internet_hub_and_both_announce_each_other` (a second use of the code is 410), `…Pairing_with_a_wrong_code_or_an_unreachable_peer_fails_cleanly`; `Http.AuthTests.Wrong_key_replayed_nonce_and_stale_time_are_401` |
| which association a box belongs to | a pairing that moves a box, or merges two journals (P5-15) | a box takes its internet hub's association id only in `POST /peers/pair` (admin session, or the wizard's inside the presence window; a code minted on the internet hub's host) and only while it holds no journal entry, incident or register row, counted in the transaction that changes the id; otherwise 409 `association_mismatch`, nothing written, the code unspent; the internet hub never adopts | `Http.AssociationAdoptionTests.A_fresh_box_takes_the_internet_hubs_id_keeps_its_devices_and_then_syncs_both_ways`, `…A_box_that_holds_one_journal_row_keeps_its_id_and_its_store_and_the_code` (entry, incident, register: the store's dump byte-identical), `…A_fault_inside_the_adoption_leaves_the_old_id_the_store_and_the_code`, `…An_internet_hub_does_not_adopt`; e2e walkthrough step 1a |
| the box's configuration | someone near the box at first boot, or after a reset | setup login and factory reset are accepted only while the presence window is open (the button pressed within 10 minutes) | `Http.SetupModeTests.Setup_login_needs_the_presence_window_and_sets_the_setup_cookie`; `Http.BoxTests.Reboot_and_factory_reset_are_flags_the_admin_writes_and_the_reset_needs_the_button`; `Http.SetupModeTests.A_setup_login_outside_setup_mode_is_refused_and_the_setup_cookie_is_ignored_in_operation` |
| the box as root | a hostile value typed into the portal | every value has a pattern in the contract, is validated by the hub (`PUT /box/config`, 400 `invalid_field` with the pointer) and again by the agent before a byte is rendered; programs are called with argument lists; a value that would need escaping is refused | `check.sh: adversarial` (`box/check/adversarial.py`: P4-09's 21 hostile files and P4-17's 24 — a 64-character `boxName`, a `url` at a private address in three places, `..` in a time zone, a token with a newline, shell substitutions, an escape sequence in a name — each refused at its pointer with nothing rendered and nothing run); `Http.BoxTests.The_configuration_is_validated_field_by_field_stored_without_its_secrets_and_read_back`; `check.sh: python` (`agent: no shell=True, no os.system, no string-built command`) |
| every key, the DNS zone | the internet hub itself compromised | it holds no DNS credential and no box's private key, only public keys; its backups are encrypted with a key that is not on the host | **no test**: a property of what is deployed where (`deploy/README.md`, `deploy/hub.env.example` has no DNS token, `check.sh: deploy` pins the compose and the firewall); what a test can show is that the hub's logs and audit rows carry no key (`Adversarial.LogTests.No_password_code_nonce_cookie_signature_key_or_entry_text_is_in_the_log`) and that a hub's own signatures are not another device's (`Adversarial.SignatureTests.A_valid_entry_re_signed_by_another_enrolled_device_is_bad_signature`) |
| the build | the dependencies and the images | lockfiles; base images and the hub image by digest; `dotnet list package --vulnerable` and `gitleaks` in CI; a human reads the lockfile diff | `check.sh: compose`, `check.sh: deploy compose` (every image by digest, never a tag); the scans are CI jobs (`.github/workflows/hub.yml`, gitleaks in `secrets.yml` since P5-22), **not a test in this suite** — the task's out-of-scope line |
| the repository | a credential committed by a session, a workflow pulled from a moved tag | the `not-real` rule with gitleaks in two hooks and in CI, GitHub's push protection; every action pinned to a commit, gitleaks pinned by digest and checked against its checksums (P4-20) | `FixtureSecretsTests.*` (every token, key and secret in the fixture folders says `not-real`); `check.sh: the repository` (the hooks are POSIX sh with the executable bit, every `uses:` a commit, the checksum check, `check-repo-settings.sh` against a fake `gh`); the `hooks` job of `secrets.yml` (P5-22; `hub.yml` until then) (`.github/scripts/test-hooks.sh`: a token-shaped value refused at the commit and at the push, a `not-real` one taken, no gitleaks → no commit); **manual**: `deploy/check-repo-settings.sh` under the reviewer's `gh` login |
| the register | the mesh: anyone can send to the staff radio | an unknown sender becomes a visible `private` register entry, never dropped, never trusted; nothing in a message is parsed (text protocol v2) | `Http.RadioTests.An_unknown_sender_gets_a_register_entry_and_a_register_event`; the frame parsers drop what does not parse (`Radio.ParsersTests`, `Radio.FramesTests`) — fuzzing the companion protocol is the task's out-of-scope line |
| the journal's attribution | an operator | every write carries operator and device and is signed by the device; auth events are audit rows without secrets | `Adversarial.SignatureTests.*`; `Http.AuthTests.Audit_rows_exist_for_every_auth_event_and_page`; `Adversarial.LogTests.No_password_code_nonce_cookie_signature_key_or_entry_text_is_in_the_log` (the audit rows too) |

## The rows the task adds, by theme

### Tenant isolation

| Attack | Control | Test |
| --- | --- | --- |
| every route of the contract called with A's session and B's ids: entries, incidents, register, devices, invitations, peers, audit, radio, box | 404, or the same `unknown_*` reason an id that does not exist gets; no row of B touched (the rows are compared before and after, serialised) | `Adversarial.TenantIsolationTests.Every_route_called_with_A_s_session_and_B_s_ids_is_404_and_touches_no_row_of_B` (a walk over every GET of the served contract with B's ids in the path, plus the writes), `…Radio_routes_with_the_other_association_s_ids_are_404_and_from_its_device_no_radio_here`, `…Box_routes_from_a_device_of_another_association_are_404` |
| `/sync/summary` and `/sync/since` listing B's devices | the summary and the device list are the tenant's; `since` on another tenant's device is 404 | `Adversarial.TenantIsolationTests.Sync_summary_and_since_never_list_the_other_association_s_devices` |
| A's event stream carrying an event of B | the bus fans out per tenant; the ring is read per tenant | `Adversarial.TenantIsolationTests.SSE_for_A_never_carries_an_event_of_B` |
| a code minted in B typed on a device meant for A | the code selects the tenant: the device lands in B, A cannot see or revoke it | `Adversarial.TenantIsolationTests.B_s_invitation_code_enrols_into_B_only_and_A_cannot_touch_the_newcomer` |

### Ownership

| Attack | Control | Test |
| --- | --- | --- |
| a staff session pushing entries with another device's `deviceId` — relayed with that device's valid signature, or forged with its own key | `not_your_device` for the relayed one, `bad_signature` for the forged one, entry by entry; the rest of the batch is stored | `Adversarial.OwnershipTests.A_staff_session_pushing_entries_with_another_device_s_deviceId_is_refused_entry_by_entry` |
| a staff session writing a mesh `message_in` | `hub_only`: only the hub that owns the radio writes radio facts; a `message_in` by phone is the device's own record | `Adversarial.OwnershipTests.A_staff_session_pushing_a_mesh_message_in_is_hub_only` |
| a staff session writing `sent`, `delivered` or `given_up` | `hub_only`; a point's `closed` is the device's own | `Adversarial.OwnershipTests.A_staff_session_pushing_a_mesh_status_change_is_hub_only` |
| an entry into another tenant's incident, or into none | `unknown_incident`, the same word for both | `Adversarial.OwnershipTests.A_foreign_incidentId_is_unknown_incident` |
| a `deviceSeq` already held under another id | `device_seq_conflict`: the first version stays | `Adversarial.OwnershipTests.A_deviceSeq_duplicate_is_device_seq_conflict_and_a_gap_is_taken_and_reported` |
| a gap in a device's `deviceSeq` run | **not refused**: the contract makes the numbering gap-free so a reader can see what is missing; the verifier (`POST /box/verify-journal`, `bcentral verify`) reports every gap | the same test, second half |
| a hub-role session pushing for a device of the other association | `unknown_device`: the device is not of this tenant; B's rows untouched | `Adversarial.OwnershipTests.A_hub_role_session_pushing_for_a_device_of_the_other_association_is_unknown_device` |

### Auth

| Attack | Control | Test |
| --- | --- | --- |
| a replayed nonce; a nonce nobody minted | single use, 60 s, this hub's: `bad_nonce` | `Adversarial.AuthTests.A_replayed_nonce_is_bad_nonce` |
| a nonce of hub A used on hub B | nonces live in one hub's memory: `bad_nonce` | `Adversarial.AuthTests.A_nonce_of_hub_A_used_on_hub_B_is_bad_nonce` |
| a signature with the wrong key, another enrolled device's key, or over another origin | `bad_signature` | `Adversarial.AuthTests.A_signature_with_the_wrong_key_is_bad_signature` |
| `unixTime` outside ±120 s | `stale_time` | `Adversarial.AuthTests.A_unixTime_outside_the_window_is_stale_time` |
| a login for a revoked device; its cookie reused after `DELETE /admin/devices`; a re-enrolment under its id | 403 `device_revoked`; 401 `device_revoked` once and `session_required` after; 403 `device_revoked` | `Adversarial.AuthTests.A_login_for_a_revoked_device_is_403_and_its_session_cookie_is_dead` |
| a code guessed six times | the sixth wrong guess kills it: its holder gets 410 | `Adversarial.AuthTests.A_code_guessed_six_times_is_dead_for_its_holder` |
| ten wrong codes in the association, then the right one | every open code is dead (410) and minting paused (429 `invitations_paused`, `Retry-After`) | `Adversarial.AuthTests.Ten_wrong_codes_in_the_association_then_a_right_one_is_refused_and_minting_is_paused` |
| an expired code | 410 `code_expired` | `Adversarial.AuthTests.An_expired_code_is_410`; `e2e U3` |
| enrolling with an already used `publicKey` | 409 `public_key_in_use`; the code is not spent | `Adversarial.AuthTests.Enrolling_with_an_already_used_publicKey_is_409` |
| `role: hub` (or any role) in an enrol body | 403 `role_not_claimable`, with a code and with the admin password alike | `Adversarial.AuthTests.Role_hub_in_a_browser_s_enrol_body_is_403_role_not_claimable` |
| the admin bootstrap with a wrong password N times | 20 per address in 15 minutes: 429 `locked_out`, the right password included; another address unaffected | `Adversarial.AuthTests.The_admin_bootstrap_with_a_wrong_password_twenty_times_locks_the_address_out` |
| a staff cookie on an `/admin/*` route, or on the peers' push routes | 403 `admin_role_required` / `hub_role_required`; the password hash unchanged | `Adversarial.AuthTests.A_staff_cookie_on_an_admin_route_is_403` |
| every state-changing route of the contract without `X-BCentral-Request`, or with another value | 403 `csrf_header_missing`, before anything else (the route table is walked) | `Adversarial.AuthTests.Every_state_changing_route_without_the_CSRF_header_is_403` |
| a CORS preflight, a request, from an unknown or `null` origin | no `Access-Control-Allow-*` header at all; allowed origins are the paired hubs only | `Adversarial.AuthTests.A_CORS_preflight_from_an_unknown_origin_gets_no_allowance`; `Http.SecurityTests.CORS_allows_a_peer_origin_with_credentials_and_nothing_else` |
| a peer pushing entries of a revoked device dated before the revocation; the peer itself revoked | `device_revoked` whatever the timestamp; the peer's session 401 `device_revoked` and its login 403 | `Adversarial.AuthTests.A_peer_pushing_entries_of_a_revoked_device_dated_before_the_revocation_is_device_revoked_and_a_revoked_peer_is_401` |

### Signatures (P4-16)

| Attack | Control | Test |
| --- | --- | --- |
| a valid entry re-signed by another enrolled device, by a device of another tenant, by the hub's own key | `bad_signature`: the key must be the named device's | `Adversarial.SignatureTests.A_valid_entry_re_signed_by_another_enrolled_device_is_bad_signature` |
| a field modified after signing (text, timestamp, operator, clockTrust, incidentId, deviceSeq, id), a tag added, a signature moved onto another entry | `bad_signature` every time | `Adversarial.SignatureTests.A_field_modified_after_signing_is_bad_signature` |
| an unsigned entry while `requireSignatures` is on; an empty or malformed signature; 86 random base64url characters | `signature_required`; `invalid_schema` (the schema's pattern); `bad_signature` | `Adversarial.SignatureTests.An_unsigned_entry_with_requireSignatures_on_is_signature_required` |
| a hub-signed `message_in` claimed by a non-hub device, with the hub's signature kept or re-signed | `bad_signature` (the signature covers `deviceId`), then `hub_only` | `Adversarial.SignatureTests.A_hub_signed_message_in_claimed_by_a_non_hub_device_is_refused` |
| `bcentral verify` on a tampered export: one byte, a stripped signature, a swapped key, an entry added | exit 1, the failing entry named, never its text | `Adversarial.SignatureTests.Verify_on_a_tampered_export_exits_non_zero`; `e2e 12b` |
| a key that was rotated away (stolen with the old browser profile) signs new entries | accepted from a client for seven days after the rotation (`validUntil` on the previous key), then `key_rotated` and an audit row; the verifier still reads old entries against it (P5-10) | `Http.SignedEntriesTests.A_previous_key_is_accepted_on_day_six_and_refused_key_rotated_on_day_eight`; `SignatureTests.A_previous_key_passes_the_ingest_rule_until_validUntil_and_is_key_rotated_after` |
| someone with a vouching code claims an enrolled device's id to take over its entries | a code keeps an id only for the device it was minted for: 403 `code_not_for_device`, the code not spent, an audit row with the claimed id and the voucher (P5-10) | `Http.SignedEntriesTests.A_code_keeps_an_id_only_for_the_device_it_was_minted_for` |
| a device revoked after it wrote: its entries pass as plain "ok" | they still verify, and the verifier counts them apart (`signedByRevoked`; "signed by a since-revoked device" in the CLI and the portal) (P5-10) | `SignatureTests.The_verifier_counts_the_entries_signed_by_a_since_revoked_device` |

### Limits and robustness

Each row ends with the hub answering `/healthz` 200 and nothing of the request body in the log at
Information or above.

| Attack | Control | Test |
| --- | --- | --- |
| a 2 MiB body on `/sync/entries` (with and without `Content-Length`), 17 KiB elsewhere | 413 `body_too_large` with `max` | `Adversarial.LimitsTests.A_2_MiB_body_is_413_and_the_hub_is_healthy` |
| 100-deep JSON, arrays and objects, on the routes that read their body first | 400 `invalid_body` (the reader stops at depth 32) | `Adversarial.LimitsTests.A_100_deep_JSON_is_400_invalid_body_and_the_hub_is_healthy` |
| 10 000 entries in one envelope | they do not fit in 1 MiB: 413, nothing stored; a 1000-entry batch is judged entry by entry (1000 rejections, not a 400) | `Adversarial.LimitsTests.Ten_thousand_entries_in_one_envelope_are_413_and_nothing_is_stored` |
| a fourth (and fifth) SSE connection per device | the oldest streams close; three stay open; other devices untouched | `Adversarial.LimitsTests.A_fourth_SSE_connection_per_device_closes_the_oldest_and_the_hub_is_healthy` |
| 200 invitations in a minute from one device | **no cap**: all 200 are minted (distinct, single use, five minutes each); the per-address request rate (600/min) is the only brake. A gap: 200 open codes make a guess 200 times as likely to land (still 1 in 5 000 per guess, 10 guesses before the pause). Proposal in the P4-17 report: a cap of open codes per association in the contract | `Adversarial.LimitsTests.Two_hundred_invitations_in_a_minute_are_minted_and_the_hub_is_healthy` |
| a device that spreads its requests over many addresses (the per-address rate, 600/min, never sees it) | the per-device rate (P5-04): 1200 requests a minute per device session, then 429 `rate_limited` with `Retry-After` on every route behind a device session, from any address; other devices untouched; served again when the minute has passed | `Adversarial.LimitsTests.A_device_over_its_request_rate_is_429_from_any_address_and_nobody_else_is` |
| a 10 000-character text | on `/radio/send` and `/radio/send-all`: 400 `text_too_long` with `bytes` and `max` 160, nothing transmitted, nothing written; 20 000 bytes of it: 413 first; in a note: taken (the schema gives `text` no length; the body limit is the rule) | `Adversarial.LimitsTests.A_10000_character_text_is_text_too_long_on_the_radio_and_only_the_body_limit_elsewhere` |
| a register `label` with control characters | **taken as typed**: the schema has no rule for `label` (nor `person`, `street`, `notes`, `operator`); the wire escapes it, the hub stays healthy, the log does not carry it. Proposal in the report: a no-control-characters pattern on the register's and the entries' free text in `journal.schema.json` | `Adversarial.LimitsTests.A_label_with_control_characters_is_taken_by_the_schema_as_it_stands` |
| a ULID of the wrong length (or alphabet, or case, or a path) as a query parameter, a path parameter, an entry's id, the envelope's `deviceId` | 400 `invalid_body` with the parameter as pointer; 404; `invalid_schema` at `/id` with the bad id not echoed; 400 at `/deviceId` | `Adversarial.LimitsTests.A_ULID_of_the_wrong_length_is_the_contract_s_400_or_404_everywhere` |

### Headers and cookies

| Attack | Control | Test |
| --- | --- | --- |
| a page, an API answer, a 401, a 404, an asset, the stream, a 405, a preflight — any response without the headers | every response of a walk over the whole route table (with and without a session) carries `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, the permissions policy, `Cross-Origin-Opener-Policy: same-origin`, the CSP, HSTS over https | `Adversarial.HeadersAndCookiesTests.Every_response_of_a_route_table_walk_carries_the_security_headers` |
| the session cookie | `__Host-bcentral`, `HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/`, no `Domain`; set by the enrolment and the login only, cleared with the same flags by the logout; no refusal or page sets one | `Adversarial.HeadersAndCookiesTests.The_cookie_is_Host_bcentral_with_HttpOnly_Secure_SameSite_Strict` |
| HSTS over plain HTTP (a box in setup mode) | present over HTTPS only | `Adversarial.HeadersAndCookiesTests.HSTS_is_present_over_HTTPS_and_absent_over_HTTP` |
| an inline script, `eval`, a `data:` or `http:` source | the CSP has neither `unsafe-inline` nor `unsafe-eval`; every source is `'self'`, `'none'` or a paired hub's https origin | `Adversarial.HeadersAndCookiesTests.The_CSP_contains_neither_unsafe_inline_nor_unsafe_eval` |

### Logs

| Attack | Control | Test |
| --- | --- | --- |
| a secret in the log: a password (right or wrong), a code (right or wrong), a nonce, a cookie, a login or entry signature, a device's private key (PKCS#8 and `d`), the hub's key, an entry's text, a public key's coordinates | a sink captures every line at every level; a ledger holds every secret every adversarial test handed the hub; every test ends with the sweep, so the last one to run checks the whole suite's log. The audit rows are checked the same way | `Adversarial.LogTests.No_password_code_nonce_cookie_signature_key_or_entry_text_is_in_the_log` and the sweep in every `Adversarial.*` test |
| a refused request's body in the log (schema, ownership, role, CSRF, login) | nothing of a body is logged | `Adversarial.LogTests.A_refused_request_s_body_is_not_in_the_log`; the markers of every `Adversarial.LimitsTests.*` |
| a forged log record: a line feed, then text shaped like a record of the hub's own, in a request's path (`%0A`), in a radio message from anybody in range, in a peer's or the agent's reasons, in an exception's message; a terminal escape that repaints the reader's screen | the console is written by the hub's own formatter, one line per record: every control character in the message, the scope values and an exception's message is a visible escape and a backslash is two; stack frames are indented continuation lines (`docs/security.md`, "The hub's log", P5-38). Done in the formatter for every record, at no call site | `Http.ConsoleLogTests.*` (the path answered `503 store_unavailable`, the radio message from an unknown prefix, the exception, the record with CR, LF, ESC, U+2028 and a backslash; the formatter the only caller of `LogText`); `LogTextTests.*` |

### SQL

| Attack | Control | Test |
| --- | --- | --- |
| a statement on a tenant table without the tenant | the tenant tables are read off the migrations themselves (every `CREATE TABLE` with `association_id`); the store's own list must name exactly those; every statement that names one carries `association_id = @association_id`, a DELETE or UPDATE in its WHERE | `Adversarial.SqlTests.The_migrations_create_tenant_tables_that_the_store_s_own_list_names_exactly`, `…Every_statement_in_the_store_that_names_a_tenant_table_contains_association_id` |
| the four hub-wide statements (a device by id at login, the recent codes and the wrong-guess counter at enrolment, the peers' origins for CORS) | each is a SELECT that returns the tenant for the caller to go on with, or the counter that touches every open code; none reads one tenant's data | the same test (the one statement without `association_id` at all is the guess counter; P4-03's decision) |
| SQL outside the statement file | no string literal in the Core sources but `Store/Sql.cs` names a tenant table in a statement | `Adversarial.SqlTests.No_SQL_outside_the_statement_file_names_a_tenant_table` |

### The box and the deployment

| Attack | Control | Test |
| --- | --- | --- |
| a hostile `box.json` (P4-09's cases plus a 64-character `boxName`, a `url` at a private address, `..` in a time zone, a token with a newline, and more) | refused at its pointer, as the item the portal shows, before anything is rendered or run | `check.sh: adversarial` (`box/check/adversarial.py`, 45 files) |
| the deployed hub's headers, cookie flags, TLS redirect and chain, unauthenticated `/admin/*` and `/box/*` | `deploy/check-headers.sh <url> [--code]` | **manual**: against `https://hub.bcentral.dk` and a box from its wifi; the output goes into the P4-17 report |
| the box's open ports from the wifi and from the uplink | `nftables` | **manual**: `nmap -sS -sU --top-ports 100` from both sides |
| a forged or altered update for the box (P5-11): a bundle signed by another identity, for another tag, with a changed byte, or with no signature; a release list that points the download somewhere else | the agent verifies the bundle with the cosign binary pinned in the image against this repository's release workflow on the tag the admin picked, then each part's SHA-256, then reads the written slot back; downloads follow HTTPS to GitHub's hosts only | `box/agent/test_box_update.py` (`Verifier`: a real Sigstore bundle, each of the four refused; `Network`; `Install`), run with cosign in `box/check.sh` |
| a pushed `v*` tag by someone who took over the maintainer's GitHub account, or a collaborator: the release workflow signs it and every box offers it | **not stopped by the box.** GitHub's tag protection rule for `v*` and the account's second factor; no box installs unasked, and an admin sees the version and its notes first | **manual**: the rule exists (`docs/release.md`, "Before the first release") |
| an update that does not start, or an older version on newer data | the trial boot: kept only when the hub's `/healthz`, the agent's status and the radio are back within five minutes, else the bootloader returns to the old slot; the hub exits before writing to a store newer than it knows | `check.sh: updates` (`box-slot`, `box-update-commit` on a fake bootloader directory); `StoreTests.A_store_a_newer_hub_wrote_is_refused_with_a_clear_error_and_not_one_byte_changed`; **manual** on a Pi 5 (`docs/manual-acceptance.md`, 14) |
| the backup stick lost or taken (P5-12): the journal, the register, the wifi passphrases, the certificate's key and the hub's signing key are on it | every file but the manifest is `age`-encrypted to the association's backup key; the box holds the public half only, the private half is on the admin card, which is never in the kit. The manifest (box name, times, counts, hashes) is readable | `check.sh: backups` (`test_box_backup.Runs.test_a_copy_is_encrypted_read_back_marked_done_and_the_stick_unmounted`: no plaintext of the store, the export or `box.json` on the stick; `Takeover.test_a_wrong_key_is_refused_naming_the_file`) |
| a prepared stick plugged into a box: a copy with a changed byte, a manifest changed to match, a tar member outside the box's file list, a copy of another association, a store a newer hub wrote | a running box never restores and never writes to a stick it was not told to use; a takeover (setup mode, the button, the backup key) checks every hash, decrypts every file, runs `integrity_check` and asks the hub to open the store before anything is written, and extracts only the listed paths | `test_box_backup.Takeover` (`test_a_changed_byte_in_any_file_is_refused_naming_the_file`, `test_a_changed_file_with_a_manifest_changed_to_match_still_does_not_open`, `test_a_copy_of_another_association_is_refused`, `test_a_store_a_newer_hub_wrote_is_refused_by_the_hub_itself`), `Completeness.test_a_tar_member_outside_the_list_is_never_restored`, `Agent.test_use_this_stick_adopts_a_new_stick_and_never_one_that_is_somebodys`; hub: `BoxBackupTests` |
| the backup key read off the setup wifi during a takeover (plain HTTP, a printed passphrase) | the browser encrypts the key with `age` to a recipient the agent mints for that one takeover (ten minutes, used once); the hub passes the ciphertext on and logs none of it | `BoxBackupTests` (the ciphertext is not in the log or the audit), `wizard.test.ts` ("a spare box takes over from a stick": only ciphertext in the requests), `test_box_backup.Takeover.test_an_incomplete_copy_an_unknown_copy_and_a_key_for_nobody_are_refused` |
| an **active** attacker on the setup wifi during the minutes of a takeover, with the box in hand (the button): swaps the one-time recipient shown to the browser and reads the backup key | **not stopped.** It needs the setup passphrase, presence at the box and the moment of a takeover; whoever has that and the stick has the journal. A new backup key afterwards protects the copies written from then on | **no test**: `docs/security.md`, "On the box", records the risk |
| a box that was replaced comes back with its old identity | the spare rotated the hub identity: the old `hubId` is revoked on the spare at the takeover and on the internet hub at the spare's first round (`POST /peers/succession`, proved with the old key once); the old box's entries after that are refused | `BoxBackupTests` (the takeover end to end with a second hub standing for the internet hub: the successor accepted, the old key refused afterwards) |

## What P4-17 found and changed

- **A device of a second association on a box could use the box's radio and portal.** The radio
  routes checked the session's role and the hub's radio, not whose radio it is; the box routes
  checked the role, not the tenant. With one association per box (phase 4) this needs a second
  association in the box's store, but the rule is cheap and the invariant ("anything cross-tenant
  is 404") was not held: `RadioRoutes.Admit` now answers 503 `no_radio_here` to a session of another
  association than the radio's, and every `/box/*` route answers 404 to a session of another
  association than the box's home. Tests: the two `Adversarial.TenantIsolationTests` rows above.
- **A rejected object without a valid id broke the hub's own contract.** `PushResult.rejected[].id`
  was `""` for an object whose `id` failed the schema — the hub never echoes a malformed id — but
  the contract typed it as a ULID, so the hub's response check (`BCENTRAL_CHECK_RESPONSES=1`)
  answered 500 `contract_violation`. The contract now allows the empty string there
  (`sync-api.openapi.yaml`, `RejectedObject.id`); the behaviour is the right one.
- **Two gaps named, not closed** (the contract has no rule; CONVENTIONS: a rule not in `contract/`
  is a proposal in the report): no cap on open invitation codes per association; no pattern on the
  register's and the entries' free text, so control characters are stored as typed.
- **A knob that can only shorten**: `BCENTRAL_INVITATION_LIFETIME_SECONDS` (1–300) lets the e2e
  harness prove a code's expiry in 20 s; a value above the contract's five minutes is refused at
  start.

## Rows without a test, and why

| Row | Why | What would close it |
| --- | --- | --- |
| the box's open ports (`nmap` from both sides) | needs a Pi on both networks | the reviewer's manual step, recorded in the report |
| the real TLS of `hub.bcentral.dk` and a box | needs the deployed hosts | `deploy/check-headers.sh` by the reviewer; the e2e stack's TLS is a self-signed stand-in |
| a lost box's certificate revoked at the CA | needs the CA and the zone | `box-remove.sh --dry-run` is checked against its golden; the live run is the admin's |
| the internet hub compromised | a property of the deployment, not of the code | `deploy/README.md` §5–6 and a review of what the host holds |
| the dependency scans | CI jobs, not tests | `.github/workflows/hub.yml` (gitleaks and the hooks test in `secrets.yml` since P5-22, on every push); since P4-20 the hooks have a test (the `hooks` job) and the fixture rule is `FixtureSecretsTests` |
| the repository's GitHub settings | an API read under an admin's login, not a test | `deploy/check-repo-settings.sh` by the reviewer, its output in the P4-20 report |
| fuzzing the companion protocol | out of scope by the task; the parsers are fixture-tested and drop what does not parse | a fuzz target over `Radio.Protocol` if the radio layer changes |
| a cap on open invitation codes; control characters in free text | no rule in the contract | the two proposals above, in `contract/` first |
