# Fixtures of the box agent's tests

`releases/releases.json` — a release list in the shape GitHub's public API answers
`GET /repos/<owner>/<name>/releases` with (the fields the box reads, plus a few it must ignore).
The repository had published no release with an update bundle when P5-11 was written, so the
answers are written by hand after the API's documented shape, one release per case the parser
must tell apart: a draft, a prerelease, a full release with its manifest file, a bundle without a
signature, an image without a bundle, a release without a manifest file, a bundle whose download
address is another repository's, a tag that is no version.

`sigstore/a.txt` and `sigstore/a.txt.sigstore.json` — a real keyless signature: a blob and its
Sigstore bundle (v0.3, with the transparency-log inclusion proof), copied unchanged from
[sigstore/sigstore-conformance](https://github.com/sigstore/sigstore-conformance),
`test/assets/bundle-verify/happy-path-v0.3/` (Apache-2.0). It was signed by a GitHub Actions
workflow, the same kind of signer as a release of this repository:

    identity    https://github.com/sigstore-conformance/extremely-dangerous-public-oidc-beacon/.github/workflows/extremely-dangerous-oidc-beacon.yml@refs/heads/main
    issuer      https://token.actions.githubusercontent.com
    repository  sigstore-conformance/extremely-dangerous-public-oidc-beacon
    ref         refs/heads/main

`test_box_update.py` verifies it with the pinned cosign and the flags the box uses, and asserts
that a wrong identity, a wrong ref (a tag), a changed byte and a missing signature are each
refused. The files hold no secret: a Sigstore bundle is a public certificate, a signature and a
public log entry.

`iw-scan/*.txt` — what `iw dev wlan-up scan` prints, for the watch for the old box after a
takeover (P5-19). **Written by hand** after iw's output format (`BSS <address>(on <interface>)`,
then tab-indented fields, `SSID:` among them); no scan of a real box existed when the task was
written, and `docs/manual-acceptance.md` §16 asks for one to replace them. This box's own
access point is `00:c0:ca:11:22:33` with the network name `BCentral-GVF`, and the access point
of the box it took over from — the address the copy's manifest carried (P5-24) — is
`00:c0:ca:98:76:54`:

    old-bssid.txt                 the old box's address with the own name, in capitals: the old box
    other-bssid-same-ssid.txt     a third address with the own name (a neighbour's network), and
                                  the old box's address under the setup name (it was factory-reset):
                                  nothing seen
    own-bssid-only.txt            the own access point and strangers: nothing seen
    other-ssid.txt                another address whose name only contains or resembles the own

The addresses are made up (ALFA's prefix and counting digits) and name no real device.
