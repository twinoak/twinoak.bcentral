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
