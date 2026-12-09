"""Unit tests for the box's updates (box_update.py; python3 -m unittest, run by box/check.sh): the
release-list parser on a recorded list, versions, the manifest, the decision table, the signer's
identity, the verifier against a real Sigstore bundle (fixtures/README.md), the slot's words, the
agent's side against the fake system, the check against a fake GitHub, and the install — every
step and every refusal — against a bundle built here and two files standing in for the other
slot's partitions."""

import hashlib
import io
import json
import lzma
import os
import re
import shutil
import sqlite3
import tarfile
import tempfile
import types
import unittest
import urllib.error

import box_agent as agent
import box_agent_config as config
import box_update as update
from test_box_agent import CONTRACT, EXAMPLE, NOW, REPO, FakeSystem, parse

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURES = os.path.join(HERE, "fixtures")
REPOSITORY = update.DEFAULT_REPOSITORY
SLOT = "/usr/lib/bcentral/box-slot"

# The signer of fixtures/sigstore (fixtures/README.md).
VECTOR_REPOSITORY = "sigstore-conformance/extremely-dangerous-public-oidc-beacon"
VECTOR_REF = "refs/heads/main"
VECTOR_IDENTITY = f"https://github.com/{VECTOR_REPOSITORY}/.github/workflows/extremely-dangerous-oidc-beacon.yml@{VECTOR_REF}"
COSIGN = os.environ.get("BOX_COSIGN") or shutil.which("cosign")


def recorded_releases():
    with open(os.path.join(FIXTURES, "releases", "releases.json"), encoding="utf-8") as f:
        return json.load(f)


def manifest_of(version: str, schema: int = 5, minimum=None) -> dict:
    part = {"size": 10, "sha256": "a" * 64, "rawSize": 20, "rawSha256": "b" * 64}
    return {"version": version, "imageVersion": version, "hubDigest": "sha256:" + "c" * 64, "schemaVersion": schema, "minFromVersion": minimum,
            "parts": {"boot": dict(part, file="boot.img.xz"), "root": dict(part, file="root.img.xz")}}


# --- the contract ---------------------------------------------------------------------------------


class Contract(unittest.TestCase):
    def schema(self, name: str) -> str:
        with open(CONTRACT, encoding="utf-8") as f:
            yaml = f.read()
        block = re.search(rf"\n    {re.escape(name)}:\n((?:      .*\n)+)", yaml)
        self.assertIsNotNone(block, name)
        return block.group(1)

    def pattern(self, name: str) -> str:
        match = re.search(r'pattern: ("(?:[^"\\]|\\.)*")', self.schema(name))
        self.assertIsNotNone(match, name)
        return json.loads(match.group(1))

    def test_the_patterns_are_the_contracts(self):
        self.assertEqual(self.pattern("UpdateRepository"), update.REPOSITORY_PATTERN)
        self.assertEqual(self.pattern("UpdateRepository"), config.PATTERNS["UpdateRepository"])
        self.assertEqual(self.pattern("UpdateTag"), update.TAG_PATTERN)

    def test_the_words_are_the_contracts(self):
        def enum(schema: str, prop: str) -> list:
            match = re.search(rf"\n        {prop}:\n(?:          .*\n)*?          enum: \[([a-z_, ]+)\]\n", "\n" + self.schema(schema))
            self.assertIsNotNone(match, f"{schema}.{prop}")
            return sorted(match.group(1).split(", "))

        self.assertEqual(enum("BoxUpdateStatus", "state"), sorted(update.STATES))
        self.assertEqual(enum("BoxRelease", "state"), sorted(update.RELEASE_STATES))

    def test_the_reason_codes_are_the_contracts_and_every_one_has_a_step_and_a_sentence(self):
        # P5-19: one table here, one enum in the contract.
        block = self.schema("UpdateReasonCode")
        listed = re.search(r"      enum:\n((?:        - [a-z_]+\n)+)", block)
        self.assertIsNotNone(listed)
        codes = [line.strip()[2:] for line in listed.group(1).splitlines()]
        self.assertEqual(codes, list(update.REASON_CODES), "the same codes in the same order")
        self.assertEqual(len(codes), len(set(codes)))
        for code, (step, words) in update.REASONS.items():
            self.assertRegex(code, r"^[a-z][a-z0-9_]{2,40}$")
            self.assertTrue(step and words, code)
            self.assertIn(f"`{code}`", block, f"{code} is explained in the contract")
        for name in ("BoxUpdateStatus", "BoxRelease", "BoxUpdateOutcome"):
            self.assertIn('$ref: "#/components/schemas/UpdateReasonCode"', self.schema(name), name)
        for code in update.TRIAL_CODES + update.RELEASE_REASON_CODES + tuple(update.REQUEST_ERRORS):
            self.assertIn(code, update.REASONS)
        # The hub's error codes for a refused request: the route's two, and what the hub turns
        # into its own 400 and 404.
        with open(CONTRACT, encoding="utf-8") as f:
            yaml = f.read()
        for error in ("cannot_install", "update_running"):
            self.assertIn(f"`{error}`", yaml)
        self.assertEqual({"bad_request", "update_running", "not_found"}, set(update.REQUEST_ERRORS.values()))

    def test_no_refusal_or_failure_is_said_without_the_table(self):
        # Every UpdateError names a code of the table; none is raised with words alone.
        with open(os.path.join(HERE, "box_update.py"), encoding="utf-8") as f:
            source = f.read()
        raised = re.findall(r"UpdateError\(\s*([^,)]+)", source.split("class UpdateError", 1)[1])
        self.assertGreater(len(raised), 20)
        used = set()
        for first in raised:
            literal = re.fullmatch(r'"([a-z_]+)"', first.strip())
            self.assertIsNotNone(literal, f"UpdateError({first}…: a code of REASONS, written out")
            self.assertIn(literal.group(1), update.REASONS)
            used.add(literal.group(1))
        said = used | set(re.findall(r'(?:refuse|sentence)\("([a-z_]+)"', source)) | set(update.TRIAL_CODES) | set(update.RELEASE_REASON_CODES)
        self.assertEqual(set(update.REASON_CODES), said, "nothing is in the table that the code cannot say")

    def test_the_commit_unit_says_the_tables_sentences_and_codes(self):
        with open(os.path.join(REPO, "box", "bin", "box-update-commit"), encoding="utf-8") as f:
            script = f.read()
        for code in ("trial_hub_unhealthy", "trial_agent_silent", "trial_radio_silent"):
            words = update.sentence(code)
            self.assertIn(words + '"\n', script, f"missing() says the sentence of {code}")
            self.assertRegex(script, rf'\n\t(?:"{re.escape(words)}"\*|\*)\) echo {code} ;;\n', code)
        self.assertIn("failureCode: $code", script)
        self.assertEqual(sorted(re.findall(r"echo (trial_[a-z_]+)", script)), sorted(set(update.TRIAL_CODES) - {"trial_not_started"}))

    def test_the_default_repository_and_the_signing_workflow_exist(self):
        self.assertIn(f"default: {update.DEFAULT_REPOSITORY}", self.schema("UpdateRepository"))
        workflow = os.path.join(REPO, ".github", "workflows", update.RELEASE_WORKFLOW)
        with open(workflow, encoding="utf-8") as f:
            text = f.read()
        self.assertIn(".update.tar", text, "the workflow the box trusts is the one that signs the bundle")
        self.assertIn(update.OIDC_ISSUER, text)


# --- versions -------------------------------------------------------------------------------------


class Versions(unittest.TestCase):
    def test_a_version_is_three_numbers_and_an_optional_pre_release(self):
        self.assertEqual((1, 2, 3, ()), update.parse_version("1.2.3"))
        self.assertEqual((1, 2, 0, ("rc", 1)), update.parse_version("1.2.0-rc.1"))
        self.assertEqual((0, 0, 0, ("dev",)), update.parse_version("0.0.0-dev"))
        for bad in ("", "1.2", "1.2.3.4", "v1.2.3", "01.2.3", "1.2.3-", "1.2.3+build", "1.2.3-rc_1", "1.2.3\n", " 1.2.3", None, 5):
            self.assertIsNone(update.parse_version(bad), repr(bad))

    def test_precedence_is_semvers(self):
        ordered = ["0.9.9", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "2.0.0", "10.0.0"]
        parsed = [update.parse_version(v) for v in ordered]
        for i, a in enumerate(parsed):
            for j, b in enumerate(parsed):
                self.assertEqual((i > j) - (i < j), update.compare_versions(a, b), f"{ordered[i]} against {ordered[j]}")

    def test_a_tag_is_v_and_a_version(self):
        self.assertEqual("1.1.0", update.version_of_tag("v1.1.0"))
        self.assertEqual("1.2.0-rc.1", update.version_of_tag("v1.2.0-rc.1"))
        for bad in ("1.1.0", "nightly", "v1.1", "v1.1.0/../x", "v1.1.0 ", "V1.1.0", None):
            self.assertIsNone(update.version_of_tag(bad), repr(bad))


# --- the release list -------------------------------------------------------------------------------


class Releases(unittest.TestCase):
    def setUp(self):
        self.releases = update.parse_releases(recorded_releases(), REPOSITORY)
        self.by_tag = {r["tag"]: r for r in self.releases}

    def test_only_releases_with_bundle_and_signature_are_listed_newest_first(self):
        # Of the eight recorded: the draft, the bundle without a signature, the image without a
        # bundle, the bundle served from another repository and the tag that is no version are out.
        self.assertEqual(["v1.2.0-rc.1", "v1.1.0", "v1.0.0"], [r["tag"] for r in self.releases])

    def test_a_draft_is_never_listed(self):
        self.assertNotIn("v1.2.0", self.by_tag)
        # … not even when GitHub leaves the field out.
        doc = recorded_releases()
        for item in doc:
            item.pop("draft")
        self.assertEqual([], update.parse_releases(doc, REPOSITORY))

    def test_a_prerelease_is_marked(self):
        self.assertTrue(self.by_tag["v1.2.0-rc.1"]["prerelease"])
        self.assertFalse(self.by_tag["v1.1.0"]["prerelease"])

    def test_a_release_carries_what_the_portal_shows(self):
        release = self.by_tag["v1.1.0"]
        self.assertEqual("1.1.0", release["version"])
        self.assertEqual("1.1.0", release["name"])
        self.assertEqual("2026-02-01T10:33:02Z", release["publishedAt"])
        self.assertEqual("Signerede journalposter og opdatering fra portalen.", release["notes"])
        self.assertEqual({"name": "bcentral-box-1.1.0.update.tar", "size": 780140544,
                          "url": "https://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/bcentral-box-1.1.0.update.tar"}, release["bundle"])
        self.assertEqual("bcentral-box-1.1.0.update.tar.sigstore.json", release["signature"]["name"])
        self.assertEqual("bcentral-box-1.1.0.update.json", release["manifest"]["name"])

    def test_notes_are_plain_text(self):
        # CRLF becomes LF, a control character goes.
        self.assertEqual("Til afprøvning.\n\n- Nyt kort over posterne", self.by_tag["v1.2.0-rc.1"]["notes"])
        self.assertEqual("", self.by_tag["v1.0.0"]["notes"])
        # A date that is not GitHub's timestamp is no date (the contract's date-time).
        doc = [r for r in recorded_releases() if r["tag_name"] == "v1.1.0"]
        doc[0]["published_at"] = "yesterday"
        self.assertIsNone(update.parse_releases(doc, REPOSITORY)[0]["publishedAt"])
        self.assertEqual("v1.0.0", self.by_tag["v1.0.0"]["name"], "a release without a name is called by its tag")
        self.assertEqual(update.NOTES_MAX_LENGTH, len(update.clean_notes("x" * 10000)))

    def test_a_release_without_a_manifest_file_is_listed_without_one(self):
        self.assertIsNone(self.by_tag["v1.0.0"]["manifest"])

    def test_the_download_address_must_be_this_repositorys(self):
        self.assertNotIn("v0.9.0", self.by_tag)
        # The same list read for another repository lists nothing: every address is twinoak's.
        self.assertEqual([], update.parse_releases(recorded_releases(), "someone-else/twinoak.bcentral"))
        for url in ("http://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/x", "https://github.com.evil.example/twinoak/twinoak.bcentral/releases/download/v1.1.0/x",
                    "https://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/../../x", None, 7):
            self.assertFalse(update.asset_url_ok(url, REPOSITORY, "v1.1.0", "x"), repr(url))

    def test_an_asset_still_uploading_or_without_a_size_does_not_count(self):
        doc = [r for r in recorded_releases() if r["tag_name"] == "v1.1.0"]
        doc[0]["assets"][1]["state"] = "starter"
        self.assertEqual([], update.parse_releases(doc, REPOSITORY))
        doc = [r for r in recorded_releases() if r["tag_name"] == "v1.1.0"]
        doc[0]["assets"][0]["size"] = 0
        self.assertEqual([], update.parse_releases(doc, REPOSITORY))

    def test_an_answer_that_is_no_list_is_refused(self):
        with self.assertRaises(ValueError):
            update.parse_releases({"message": "API rate limit exceeded"}, REPOSITORY)
        self.assertEqual([], update.parse_releases(["text", 5, None, {}], REPOSITORY))


# --- the manifest -----------------------------------------------------------------------------------


class Manifest(unittest.TestCase):
    def test_the_manifest_postrun_writes_passes(self):
        doc = manifest_of("1.1.0")
        self.assertIs(doc, update.validate_manifest(doc))
        update.validate_manifest(manifest_of("1.1.0", minimum="1.0.0"))
        update.validate_manifest(dict(manifest_of("0.0.0-dev"), hubDigest="unknown"))

    def test_every_field_is_checked(self):
        def broken(change) -> dict:
            doc = json.loads(json.dumps(manifest_of("1.1.0")))
            change(doc)
            return doc

        cases = {
            "version": lambda d: d.update(version="1.1"),
            "imageVersion": lambda d: d.update(imageVersion=""),
            "hubDigest": lambda d: d.update(hubDigest="sha256:xyz"),
            "schemaVersion": lambda d: d.update(schemaVersion="5"),
            "schemaVersion ": lambda d: d.update(schemaVersion=True),
            "minFromVersion": lambda d: d.update(minFromVersion="soon"),
            "extra": lambda d: d.update(extra=1),
            "parts": lambda d: d["parts"].pop("boot"),
            "parts.root": lambda d: d["parts"]["root"].pop("rawSha256"),
            "parts.root.file": lambda d: d["parts"]["root"].update(file="../../etc/passwd"),
            "parts.boot.size": lambda d: d["parts"]["boot"].update(size=-1),
            "parts.boot.sha256": lambda d: d["parts"]["boot"].update(sha256="A" * 64),
        }
        for name, change in cases.items():
            with self.assertRaises(ValueError, msg=name) as raised:
                update.validate_manifest(broken(change))
            self.assertIn(name.strip().split(".")[0], str(raised.exception), name)
        with self.assertRaises(ValueError):
            update.validate_manifest([])


# --- the decision table -----------------------------------------------------------------------------


class Decision(unittest.TestCase):
    def test_the_table(self):
        m = manifest_of
        rows = (
            # release, manifest, running, data schema → state, reason code
            ("1.1.0", m("1.1.0"), "1.1.0", 5, "installed", None),
            ("1.1.0", None, "1.1.0", 5, "installed", None),
            ("1.2.0", m("1.2.0", schema=6), "1.1.0", 5, "newer", None),
            ("1.2.0", m("1.2.0", schema=5), "1.1.0", 5, "newer", None),
            ("1.2.0", None, "1.1.0", 5, "newer", None),
            ("1.2.0-rc.1", m("1.2.0-rc.1"), "1.1.0", 5, "newer", None),
            ("1.2.0", m("1.2.0"), "1.2.0-rc.1", 5, "newer", None),
            ("1.2.0-rc.1", m("1.2.0-rc.1"), "1.2.0", 5, "older", None),
            ("1.0.0", m("1.0.0", schema=5), "1.1.0", 5, "older", None),
            ("1.0.0", None, "1.1.0", 5, "older", None),
            # A rollback is offered only when the older hub can still read the journal.
            ("1.0.0", m("1.0.0", schema=4), "1.1.0", 5, "cannot_install", "schema_older"),
            ("1.2.0", m("1.2.0", schema=4), "1.1.0", 5, "cannot_install", "schema_older"),
            # No store yet (a box before its wizard): nothing to refuse.
            ("1.0.0", m("1.0.0", schema=4), "1.1.0", None, "older", None),
            ("2.0.0", m("2.0.0", schema=9, minimum="1.5.0"), "1.1.0", 5, "cannot_install", "min_from_version"),
            ("2.0.0", m("2.0.0", schema=9, minimum="1.1.0"), "1.1.0", 5, "newer", None),
            ("2.0.0", m("2.0.0", schema=9, minimum="1.1.0"), "1.1.0-rc.1", 5, "cannot_install", "min_from_version"),
            # A development image has a version too; one with none can take anything signed.
            ("1.0.0", m("1.0.0"), "0.0.0-dev", 5, "newer", None),
            ("1.0.0", m("1.0.0"), "", 5, "newer", None),
            ("1.0.0", m("1.0.0", minimum="0.9.0"), "", 5, "cannot_install", "min_from_version"),
        )
        for version, manifest, running, schema, state, code in rows:
            got = update.decide(version, manifest, running, schema)
            self.assertEqual((state, code), got[:2], f"{version} on {running!r} with schema {schema}")
            self.assertEqual(state == "cannot_install", got[2] is not None, "a reason exactly when it cannot be installed")

    def test_the_reason_says_what_the_admin_needs(self):
        _, _, reason = update.decide("1.0.0", manifest_of("1.0.0", schema=4), "1.1.0", 5)
        self.assertEqual("its hub knows store schema 4, the data on this box is at 5: the older version would refuse the journal", reason)
        _, _, reason = update.decide("2.0.0", manifest_of("2.0.0", minimum="1.5.0"), "1.1.0", 5)
        self.assertEqual("it can be installed from version 1.5.0 or newer; this box runs 1.1.0", reason)


# --- the signer -------------------------------------------------------------------------------------


class Signer(unittest.TestCase):
    def test_the_identity_is_the_release_workflow_on_the_tag(self):
        self.assertEqual("https://github.com/twinoak/twinoak.bcentral/.github/workflows/release.yml@refs/tags/v1.1.0", update.signer_identity(REPOSITORY, "v1.1.0"))
        self.assertEqual("https://github.com/gvf/fork/.github/workflows/release.yml@refs/tags/v2.0.0-rc.1", update.signer_identity("gvf/fork", "v2.0.0-rc.1"))

    def test_nothing_but_a_repository_and_a_tag_builds_an_identity(self):
        for repository, tag in (("twinoak", "v1.1.0"), ("twinoak/x/y", "v1.1.0"), ("twinoak/x y", "v1.1.0"), ("twinoak/x@refs", "v1.1.0"), ("-a/x", "v1.1.0"),
                                (REPOSITORY, "main"), (REPOSITORY, "v1.1.0@refs/heads/main"), (REPOSITORY, "v1.1"), (REPOSITORY, "v1.1.0\n")):
            with self.assertRaises(ValueError, msg=f"{repository} {tag!r}"):
                update.signer_identity(repository, tag)

    def test_cosign_is_asked_for_identity_issuer_repository_and_ref_and_never_told_to_skip(self):
        argv = update.cosign_argv("/usr/lib/bcentral/cosign", "/data/update/b.tar", "/data/update/b.tar.sigstore.json", update.signer_identity(REPOSITORY, "v1.1.0"), REPOSITORY, "refs/tags/v1.1.0")
        self.assertEqual(["/usr/lib/bcentral/cosign", "verify-blob",
                          "--bundle", "/data/update/b.tar.sigstore.json",
                          "--certificate-identity", "https://github.com/twinoak/twinoak.bcentral/.github/workflows/release.yml@refs/tags/v1.1.0",
                          "--certificate-oidc-issuer", "https://token.actions.githubusercontent.com",
                          "--certificate-github-workflow-repository", "twinoak/twinoak.bcentral",
                          "--certificate-github-workflow-ref", "refs/tags/v1.1.0",
                          "/data/update/b.tar"], argv)
        with open(os.path.join(HERE, "box_update.py"), encoding="utf-8") as f:
            source = f.read()
        for word in ("--insecure-ignore-tlog", "--insecure-ignore-sct", "--certificate-identity-regexp", "--certificate-oidc-issuer-regexp", "--private-infrastructure"):
            self.assertNotIn('"' + word, source, word)

    def test_a_missing_signature_is_refused_before_cosign_runs(self):
        system = FakeSystem()
        with tempfile.TemporaryDirectory() as tmp:
            blob = os.path.join(tmp, "b.tar")
            with open(blob, "wb") as f:
                f.write(b"x")
            self.assertEqual((False, "the signature bundle is missing", None), update.verify_blob(system, "cosign", blob, blob + ".sigstore.json", "i", "r", "f"))
            self.assertEqual([], system.commands)

    # cosign 3.1.5 with no route to Sigstore, as it printed in the check container (P5-19).
    NO_TRUST_ROOT = (
        'Error: setting trusted material: getting trusted root from TUF for new bundle verification: error getting live trusted root: '
        'failed to create TUF client failed to load metadata: tuf refresh failed: Get "https://tuf-repo-cdn.sigstore.dev/15.root.json": '
        'dial tcp: lookup tuf-repo-cdn.sigstore.dev on 192.168.65.7:53: dial udp 192.168.65.7:53: connect: network is unreachable\n'
        'error during command execution: setting trusted material: getting trusted root from TUF for new bundle verification: error getting live trusted root: '
        'failed to create TUF client failed to load metadata: tuf refresh failed: Get "https://tuf-repo-cdn.sigstore.dev/15.root.json": '
        'dial tcp: lookup tuf-repo-cdn.sigstore.dev on 192.168.65.7:53: dial udp 192.168.65.7:53: connect: network is unreachable\n')

    def test_a_trust_root_that_cannot_be_fetched_is_told_from_a_signature_that_does_not_verify(self):
        self.assertEqual("tuf-repo-cdn.sigstore.dev", update.trust_root_host(self.NO_TRUST_ROOT))
        # A mirror the box was pointed at is named as cosign named it.
        self.assertEqual("tuf.example.dk", update.trust_root_host(self.NO_TRUST_ROOT.replace("tuf-repo-cdn.sigstore.dev", "TUF.example.dk")))
        # No address in the error: the default mirror.
        self.assertEqual(update.TUF_HOST, update.trust_root_host("Error: getting trusted root from TUF: context deadline exceeded"))
        # A signature cosign judged and refused is not the network's.
        for judged in ("Error: none of the expected identities matched what was in the certificate, got subjects [https://github.com/x/y/.github/workflows/release.yml@refs/tags/v1.1.0]",
                       "Error: failed to verify signature: invalid signature when validating ASN.1 encoded signature",
                       "Error: bundle does not contain an inclusion proof", ""):
            self.assertIsNone(update.trust_root_host(judged), judged)

    def test_verify_blob_names_the_host_when_cosign_could_not_reach_the_trust_root(self):
        system = FakeSystem()
        with tempfile.TemporaryDirectory() as tmp:
            blob = os.path.join(tmp, "b.tar")
            for path in (blob, blob + ".sigstore.json"):
                with open(path, "wb") as f:
                    f.write(b"x")
            argv = update.cosign_argv("cosign", blob, blob + ".sigstore.json", "i", "r", "f")
            system.respond(argv, "", code=1, err=self.NO_TRUST_ROOT)
            ok, why, host = update.verify_blob(system, "cosign", blob, blob + ".sigstore.json", "i", "r", "f")
            self.assertEqual((False, "tuf-repo-cdn.sigstore.dev"), (ok, host))
            self.assertIn("getting trusted root from TUF", why)
            error = update.UpdateError("trust_root_unreachable", host=host, why=why[:300])
            self.assertEqual(("trust_root_unreachable", "signature"), (error.code, error.step))
            self.assertTrue(error.message.startswith("Sigstore's root of trust could not be fetched from tuf-repo-cdn.sigstore.dev; the signature was not checked: "), error.message)
            system.respond(argv, "", code=1, err="Error: none of the expected identities matched what was in the certificate")
            self.assertEqual((False, "Error: none of the expected identities matched what was in the certificate", None),
                             update.verify_blob(system, "cosign", blob, blob + ".sigstore.json", "i", "r", "f"))


@unittest.skipUnless(COSIGN, "cosign is not installed (box/check.sh runs these in its container, where it is)")
class Verifier(unittest.TestCase):
    """The real cosign against a real keyless signature. Needs the network once (Sigstore's root
    of trust comes over TUF), as the box does."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp(prefix="box-update-cosign-")
        cls.blob = os.path.join(cls.tmp, "a.txt")
        cls.bundle = cls.blob + ".sigstore.json"
        shutil.copy(os.path.join(FIXTURES, "sigstore", "a.txt"), cls.blob)
        shutil.copy(os.path.join(FIXTURES, "sigstore", "a.txt.sigstore.json"), cls.bundle)
        cls.tuf = os.path.join(cls.tmp, "tuf")
        os.makedirs(cls.tuf)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def verify(self, blob=None, bundle=None, identity=VECTOR_IDENTITY, repository=VECTOR_REPOSITORY, ref=VECTOR_REF):
        ok, why, host = update.verify_blob(agent.System(), COSIGN, blob or self.blob, bundle or self.bundle, identity, repository, ref, self.tuf)
        self.assertIsNone(host, f"cosign judged the signature; it was not the trust root that failed ({why})")
        return ok, why

    def test_a_trust_root_that_cannot_be_fetched_is_its_own_failure_and_names_the_host(self):
        # P5-19: the real cosign with its road to Sigstore closed (a proxy nobody listens on) and
        # no root kept from before: it never judges the signature, and the host is in its error.
        class NoRoad(agent.System):
            def run(self, argv, **options):
                return super().run(["env", "HTTPS_PROXY=http://127.0.0.1:9", "https_proxy=http://127.0.0.1:9"] + list(argv), **options)

        empty = os.path.join(self.tmp, "tuf-empty")
        os.makedirs(empty)
        ok, why, host = update.verify_blob(NoRoad(), COSIGN, self.blob, self.bundle, VECTOR_IDENTITY, VECTOR_REPOSITORY, VECTOR_REF, empty)
        self.assertFalse(ok)
        self.assertEqual(update.TUF_HOST, host, why)

    def test_the_signed_blob_verifies(self):
        self.assertEqual((True, ""), self.verify())

    def test_a_wrong_identity_is_refused(self):
        ok, why = self.verify(identity=VECTOR_IDENTITY.replace("extremely-dangerous-oidc-beacon.yml", "release.yml"))
        self.assertFalse(ok)
        self.assertNotEqual("", why)
        # Another repository's workflow of the same name, with the certificate's other claims left alone.
        ok, _ = self.verify(identity=VECTOR_IDENTITY.replace("sigstore-conformance/", "someone-else/"))
        self.assertFalse(ok)
        ok, _ = self.verify(repository="someone-else/extremely-dangerous-public-oidc-beacon")
        self.assertFalse(ok)

    def test_a_wrong_tag_is_refused(self):
        # The certificate says refs/heads/main; a box that picked a tag asks for that tag.
        ok, _ = self.verify(ref="refs/tags/v1.1.0")
        self.assertFalse(ok)
        ok, _ = self.verify(identity=VECTOR_IDENTITY.replace("@refs/heads/main", "@refs/tags/v1.1.0"))
        self.assertFalse(ok)
        # … and the identity the box builds for its own repository is not this signer's either.
        ok, _ = self.verify(identity=update.signer_identity(REPOSITORY, "v1.1.0"), repository=REPOSITORY, ref="refs/tags/v1.1.0")
        self.assertFalse(ok)

    def test_a_changed_byte_is_refused(self):
        changed = os.path.join(self.tmp, "changed.txt")
        with open(self.blob, "rb") as f:
            data = bytearray(f.read())
        data[len(data) // 2] ^= 0x01
        with open(changed, "wb") as f:
            f.write(bytes(data))
        ok, why = self.verify(blob=changed)
        self.assertFalse(ok)
        self.assertNotEqual("", why)

    def test_a_missing_signature_is_refused(self):
        self.assertEqual((False, "the signature bundle is missing"), self.verify(bundle=os.path.join(self.tmp, "absent.sigstore.json")))
        empty = os.path.join(self.tmp, "empty.sigstore.json")
        with open(empty, "w", encoding="utf-8") as f:
            f.write("{}")
        ok, _ = self.verify(bundle=empty)
        self.assertFalse(ok)

    def test_a_signature_without_its_log_entry_is_refused(self):
        with open(self.bundle, encoding="utf-8") as f:
            doc = json.load(f)
        self.assertTrue(doc["verificationMaterial"]["tlogEntries"], "the vector carries its inclusion proof")
        doc["verificationMaterial"]["tlogEntries"] = []
        stripped = os.path.join(self.tmp, "stripped.sigstore.json")
        with open(stripped, "w", encoding="utf-8") as f:
            json.dump(doc, f)
        ok, _ = self.verify(bundle=stripped)
        self.assertFalse(ok)


# --- a slot's words -----------------------------------------------------------------------------------


CMDLINE = "console=serial0,115200 console=tty1 root=PARTLABEL=root-a rootfstype=ext4 fsck.repair=yes rootwait overlayroot=tmpfs:recurse=0 cfg80211.ieee80211_regdom=DK\n"
FSTAB = (
    "proc            /proc           proc    defaults          0       0\n"
    "PARTLABEL=boot-a  /boot/firmware  vfat    defaults,ro          0       2\n"
    "PARTLABEL=root-a  /               ext4    defaults,noatime  0       1\n"
    "PARTLABEL=autoboot  /boot/autoboot  vfat  ro,nofail  0  0\n"
    "LABEL=data  /data  ext4  defaults,noatime,nofail  0  2\n"
)
MACHINE_WORD = "systemd.machine_id=" + "0123456789abcdef" * 2


class SlotWords(unittest.TestCase):
    def test_the_command_line_names_the_slots_root_and_carries_the_machine_id(self):
        text = update.slot_cmdline(CMDLINE, "b", MACHINE_WORD)
        self.assertEqual(CMDLINE.rstrip("\n").replace("root-a", "root-b") + " " + MACHINE_WORD + "\n", text)
        self.assertEqual(CMDLINE, update.slot_cmdline(CMDLINE, "a", None))
        # A machine id in the bundle (there is none) would be replaced, never doubled.
        again = update.slot_cmdline(text, "a", MACHINE_WORD)
        self.assertEqual(1, again.count("systemd.machine_id="))
        self.assertIn("root=PARTLABEL=root-a ", again)

    def test_a_command_line_without_one_labelled_root_is_refused(self):
        for bad in ("console=tty1 root=PARTUUID=1234-02 rootwait\n", "console=tty1 rootwait\n", "root=PARTLABEL=root-a root=PARTLABEL=root-b\n", "root=PARTLABEL=root-c\n"):
            with self.assertRaises(ValueError, msg=bad):
                update.slot_cmdline(bad, "b", None)

    def test_the_machine_id_is_read_off_the_running_command_line(self):
        self.assertEqual(MACHINE_WORD, update.machine_id_word(CMDLINE.strip() + " " + MACHINE_WORD + "\n"))
        self.assertIsNone(update.machine_id_word(CMDLINE))
        self.assertIsNone(update.machine_id_word("systemd.machine_id=uninitialized\n"))
        self.assertIsNone(update.machine_id_word(None))

    def test_fstab_names_the_slots_partitions(self):
        text = update.slot_fstab(FSTAB, "b")
        self.assertIn("PARTLABEL=boot-b  /boot/firmware", text)
        self.assertIn("PARTLABEL=root-b  /  ", text)
        self.assertIn("PARTLABEL=autoboot  /boot/autoboot", text)
        self.assertIn("LABEL=data  /data", text)
        self.assertEqual(FSTAB, update.slot_fstab(text, "a"))
        with self.assertRaises(ValueError):
            update.slot_fstab(FSTAB.replace("PARTLABEL=root-a", "PARTUUID=1234-02"), "b")

    def test_the_images_fstab_is_one_these_rules_can_rewrite(self):
        with open(os.path.join(REPO, "box", "fstab"), encoding="utf-8") as f:
            fstab = f.read()
        self.assertIn("PARTLABEL=root-b", update.slot_fstab(fstab, "b"))


# --- the store's schema -------------------------------------------------------------------------------


class DataSchema(unittest.TestCase):
    def test_the_highest_applied_migration_is_read_without_writing(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "bcentral.sqlite")
            self.assertIsNone(update.data_schema_version(path), "no store yet")
            connection = sqlite3.connect(path)
            connection.execute("CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)")
            connection.executemany("INSERT INTO schema_migrations VALUES (?, ?, ?)", [(n, f"m{n}", "2026-01-01T00:00:00Z") for n in (1, 2, 3, 4, 5)])
            connection.commit()
            connection.close()
            before = os.stat(path).st_mtime_ns
            self.assertEqual(5, update.data_schema_version(path))
            self.assertEqual(before, os.stat(path).st_mtime_ns)
            self.assertEqual(["bcentral.sqlite"], os.listdir(tmp), "no journal or lock file is left behind")
            garbage = os.path.join(tmp, "garbage.sqlite")
            with open(garbage, "wb") as f:
                f.write(b"not a database" * 100)
            self.assertIsNone(update.data_schema_version(garbage))


# --- the agent's side -------------------------------------------------------------------------------


def cache_of(releases: list, manifests: dict | None = None, repository: str = REPOSITORY) -> str:
    return json.dumps({"repository": repository, "etag": 'W/"abc"', "checkedAt": parse.iso(NOW - 1200), "checkError": None, "releases": releases,
                       "manifests": manifests or {}})


class AgentSide(unittest.TestCase):
    def setUp(self):
        self.system = FakeSystem()
        self.paths = update.Paths()
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.0.0\n"
        self.system.respond([SLOT, "current"], "a\n")
        self.system.respond([SLOT, "default"], "a\n")
        self.system.respond([SLOT, "other"], "b\n")
        self.system.respond(["systemctl", "is-active", "--quiet", "box-update.service"], "", code=3)
        self.said = []
        self.updates = update.Updates(self.system, log=self.said.append)
        self.updates.schema_reader = lambda path: 5
        releases = update.parse_releases(recorded_releases(), REPOSITORY)
        manifests = {
            "v1.2.0-rc.1": {"manifest": manifest_of("1.2.0-rc.1", schema=6), "error": None, "updatedAt": "2026-02-20T08:40:40Z"},
            "v1.1.0": {"manifest": manifest_of("1.1.0", schema=5), "error": None, "updatedAt": "2026-02-01T10:31:30Z"},
        }
        self.system.files[self.paths.releases] = cache_of(releases, manifests)

    def published(self) -> dict:
        return json.loads(self.system.files[self.paths.updates])

    def started(self, unit: str) -> int:
        return self.system.commands.count(["systemctl", "start", "--no-block", unit])

    def ask(self, tag, request_id="r1") -> dict:
        self.system.files[self.paths.install_flag] = json.dumps({"requestId": request_id, "tag": tag})
        self.updates.tick(NOW)
        self.assertNotIn(self.paths.install_flag, self.system.files, "the flag is taken")
        return json.loads(self.system.files[self.paths.install_result])

    def test_the_list_the_hub_serves_is_published_at_start(self):
        self.updates.start()
        doc = self.published()
        self.assertEqual({"version": "1.0.0", "slot": "a"}, doc["running"])
        self.assertEqual(REPOSITORY, doc["repository"])
        self.assertEqual(parse.iso(NOW - 1200), doc["checkedAt"])
        self.assertEqual(5, doc["dataSchemaVersion"])
        self.assertIsNone(doc["last"])
        self.assertEqual([("v1.2.0-rc.1", "newer"), ("v1.1.0", "newer"), ("v1.0.0", "installed")], [(r["tag"], r["state"]) for r in doc["releases"]])
        self.assertEqual({"tag": "v1.1.0", "version": "1.1.0", "name": "1.1.0", "publishedAt": "2026-02-01T10:33:02Z", "prerelease": False,
                          "notes": "Signerede journalposter og opdatering fra portalen.", "sizeBytes": 780140544, "schemaVersion": 5,
                          "state": "newer", "reasonCode": None, "reason": None}, doc["releases"][1])
        self.assertEqual(0o644, self.system.modes[self.paths.updates])

    def test_a_list_fetched_for_another_repository_is_not_this_boxs_list(self):
        self.system.files[self.paths.applied] = json.dumps(dict(EXAMPLE, updates={"repository": "gvf/fork"}))
        self.updates.start()
        doc = self.published()
        self.assertEqual("gvf/fork", doc["repository"])
        self.assertEqual([], doc["releases"])
        self.assertIsNone(doc["checkedAt"])

    def test_a_repository_that_is_no_repository_falls_back_to_the_default(self):
        self.system.files[self.paths.applied] = json.dumps(dict(EXAMPLE, updates={"repository": "https://evil.example/x"}))
        self.assertEqual(REPOSITORY, self.updates.repository())
        with self.assertRaises(config.ConfigError):
            config.validate(dict(EXAMPLE, updates={"repository": "https://evil.example/x"}))
        config.validate(dict(EXAMPLE, updates={"repository": "gvf/fork"}))
        config.validate(dict(EXAMPLE, updates={}))
        with self.assertRaises(config.ConfigError):
            config.validate(dict(EXAMPLE, updates={"repository": "gvf/fork", "auto": True}))

    def test_the_list_is_fetched_once_an_hour_and_only_with_the_uplink_up(self):
        self.updates.start()
        self.updates.tick(NOW)
        self.assertEqual(0, self.started("box-update-check.service"), "no uplink: GitHub is not asked")
        self.system.files[self.paths.uplink] = "wlan-up wifi up\n"
        self.updates.tick(NOW + 2)
        self.assertEqual(1, self.started("box-update-check.service"))
        for seconds in range(4, 3600, 2):
            self.updates.tick(NOW + seconds)
        self.assertEqual(1, self.started("box-update-check.service"), "at most once an hour")
        self.updates.tick(NOW + 2 + 3600)
        self.assertEqual(2, self.started("box-update-check.service"))
        # The uplink is down at the next hour: the check waits for it.
        self.system.files[self.paths.uplink] = "wlan-up wifi down\n"
        self.updates.tick(NOW + 2 + 7200)
        self.assertEqual(2, self.started("box-update-check.service"))
        self.system.files[self.paths.uplink] = "wlan-up wifi up\n"
        self.updates.tick(NOW + 4 + 7200)
        self.assertEqual(3, self.started("box-update-check.service"))

    def test_the_hubs_check_request_is_run_at_once(self):
        self.system.files[self.paths.uplink] = "wlan-up wifi up\n"
        self.updates.start()
        self.updates.tick(NOW)
        self.assertEqual(1, self.started("box-update-check.service"))
        self.system.files[self.paths.check_flag] = "r7\n"
        self.updates.tick(NOW + 2)
        self.assertEqual(2, self.started("box-update-check.service"))
        self.assertNotIn(self.paths.check_flag, self.system.files)

    def test_an_install_request_for_a_newer_release_starts_the_installer(self):
        self.updates.start()
        answer = self.ask("v1.1.0")
        self.assertEqual({"requestId": "r1", "accepted": True, "code": None, "reasonCode": None, "reason": None, "at": parse.iso(NOW)}, answer)
        self.assertEqual(1, self.started("box-update.service"))
        self.assertEqual({"tag": "v1.1.0", "requestId": "r1", "at": parse.iso(NOW)}, json.loads(self.system.files[self.paths.request]))
        self.assertEqual(0o600, self.system.modes[self.paths.request])
        block = self.updates.block(NOW)
        self.assertEqual(("downloading", "v1.1.0", {"doneBytes": 0, "totalBytes": 780140544}), (block["state"], block["tag"], block["progress"]))
        # The agent itself fetched nothing and wrote no partition.
        self.assertEqual([], [c for c in self.system.commands if c[0] in ("curl", "wget", "dd", "cosign", "reboot", "mount")])

    def test_a_second_request_while_one_runs_is_refused(self):
        self.updates.start()
        self.ask("v1.1.0")
        answer = self.ask("v1.2.0-rc.1", "r2")
        self.assertEqual((False, "update_running", "an update is being installed"), (answer["accepted"], answer["code"], answer["reason"]))
        self.assertEqual(1, self.started("box-update.service"))

    def test_requests_the_agent_refuses(self):
        self.updates.start()
        for tag, code, reason in (("v9.9.9", "not_found", "v9.9.9 is not in the box's list of releases"), ("v1.0.0", "cannot_install", "v1.0.0 is the running version"),
                                  ("v1.0.2", "not_found", "v1.0.2 is not in the box's list of releases"), ("v1.1.0; reboot", "bad_request", "not a release tag"),
                                  ("v1.1.0\n", "bad_request", "not a release tag"), (None, "bad_request", "not a release tag"), (7, "bad_request", "not a release tag")):
            answer = self.ask(tag)
            self.assertEqual((False, code, reason), (answer["accepted"], answer["code"], answer["reason"]), repr(tag))
        self.system.files[self.paths.install_flag] = "not json"
        self.updates.tick(NOW)
        self.assertEqual("not a release tag", json.loads(self.system.files[self.paths.install_result])["reason"])
        self.assertEqual(0, self.started("box-update.service"))
        self.assertNotIn(self.paths.request, self.system.files)

    def test_a_release_the_table_refuses_is_refused_with_its_reason(self):
        self.updates.schema_reader = lambda path: 6
        self.updates.start()
        self.assertEqual(("cannot_install", "schema_older"), (self.published()["releases"][1]["state"], self.published()["releases"][1]["reasonCode"]))
        answer = self.ask("v1.1.0")
        self.assertEqual((False, "cannot_install"), (answer["accepted"], answer["code"]))
        self.assertIn("store schema 5", answer["reason"])
        self.assertEqual(0, self.started("box-update.service"))

    def test_an_image_without_a_second_slot_installs_nothing(self):
        self.system.respond([SLOT, "other"], "", code=1, err="box-slot: the root is not a slot")
        self.updates.start()
        answer = self.ask("v1.1.0")
        self.assertEqual((False, "this image has no second slot (it was not written from an A/B image)"), (answer["accepted"], answer["reason"]))

    def test_a_manifest_that_could_not_be_read_keeps_the_release_from_installing(self):
        cache = json.loads(self.system.files[self.paths.releases])
        cache["manifests"]["v1.1.0"] = {"manifest": None, "error": "schemaVersion is not a positive integer", "updatedAt": "x"}
        self.system.files[self.paths.releases] = json.dumps(cache)
        self.updates.start()
        release = self.published()["releases"][1]
        self.assertEqual(("cannot_install", "manifest_invalid", "its manifest could not be read: schemaVersion is not a positive integer"), (release["state"], release["reasonCode"], release["reason"]))

    def test_progress_written_by_the_installer_is_published_at_the_next_tick(self):
        self.updates.start()
        self.assertFalse(self.updates.tick(NOW))
        self.system.time = NOW + 2
        self.system.write_text(self.paths.progress, json.dumps({"state": "writing", "tag": "v1.1.0", "progress": {"doneBytes": 5, "totalBytes": 10}, "message": None}), 0o644)
        self.assertTrue(self.updates.tick(NOW + 2), "the status is written at once, so the hub's box event follows")
        self.assertFalse(self.updates.tick(NOW + 4))
        self.assertEqual("writing", self.updates.block(NOW + 4)["state"])

    def test_a_trial_that_did_not_come_up_is_reported_from_the_old_slot(self):
        # The box runs slot a again; state.json says it was sent into slot b with v1.1.0.
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 400),
                                                           "failure": "the hub did not answer /healthz", "failedAt": parse.iso(NOW - 60)})
        self.system.files[self.paths.progress] = json.dumps({"state": "rebooting", "tag": "v1.1.0", "progress": None, "message": None})
        self.updates.start()
        last = self.published()["last"]
        self.assertEqual("v1.1.0 did not come up; still on v1.0.0 (the hub did not answer /healthz)", last["message"])
        self.assertEqual(("failed", "v1.1.0", "1.0.0", "a"), (last["result"], last["tag"], last["version"], last["slot"]))
        self.assertIn("v1.1.0 did not come up; still on v1.0.0 (the hub did not answer /healthz)", self.said)
        self.assertNotIn(self.paths.state, self.system.files)
        block = self.updates.block(NOW)
        self.assertEqual(("failed", "v1.1.0"), (block["state"], block["tag"]))
        self.assertEqual(last["message"], block["message"])

    def test_a_trial_that_never_reached_its_commit_unit_is_reported_too(self):
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 400)})
        self.updates.start()
        last = self.published()["last"]
        self.assertEqual("v1.1.0 did not come up; still on v1.0.0 (the new slot never reached its health check)", last["message"])
        self.assertEqual("trial_not_started", last["reasonCode"])

    # --- reasons as codes and the update's record (P5-19) ---------------------------------------

    ADMIN = "01JEFG0000000000000000ADMN"
    REQUEST = "01JEFG00000000000000000REQ"

    def record(self):
        return json.loads(self.system.files[self.paths.record])

    def test_every_refusal_carries_its_reason_code_beside_the_hubs_error_code(self):
        self.updates.start()
        for tag, code, reason_code in (("v9.9.9", "not_found", "not_in_list"), ("v1.0.0", "cannot_install", "already_installed"), ("v1.1.0; reboot", "bad_request", "not_a_tag")):
            answer = self.ask(tag)
            self.assertEqual((False, code, reason_code), (answer["accepted"], answer["code"], answer["reasonCode"]), tag)
        self.system.respond([SLOT, "other"], "", code=1, err="box-slot: the root is not a slot")
        answer = self.ask("v1.1.0")
        self.assertEqual(("cannot_install", "no_second_slot", update.sentence("no_second_slot")), (answer["code"], answer["reasonCode"], answer["reason"]))
        self.system.respond([SLOT, "other"], "b\n")
        self.updates.schema_reader = lambda path: 6
        answer = self.ask("v1.1.0")
        self.assertEqual(("cannot_install", "schema_older"), (answer["code"], answer["reasonCode"]))
        self.updates.schema_reader = lambda path: 5
        # Nothing was refused into a record: no update began.
        self.assertNotIn(self.paths.record, self.system.files)
        self.assertNotIn(self.paths.record_published, self.system.files)
        self.ask("v1.1.0")
        answer = self.ask("v1.2.0-rc.1", "r2")
        self.assertEqual(("update_running", "update_running"), (answer["code"], answer["reasonCode"]))

    def test_an_accepted_install_begins_the_record_the_hub_reads(self):
        self.updates.start()
        self.system.files[self.paths.install_flag] = json.dumps({"requestId": self.REQUEST, "tag": "v1.1.0", "deviceId": self.ADMIN})
        self.updates.tick(NOW)
        expected = {"id": self.REQUEST, "tag": "v1.1.0", "fromVersion": "1.0.0", "toVersion": "1.1.0", "deviceId": self.ADMIN, "state": "started",
                    "reasonCode": None, "startedAt": parse.iso(NOW), "endedAt": None}
        self.assertEqual(expected, self.record())
        self.assertEqual(expected, json.loads(self.system.files[self.paths.record_published]), "where the hub's container reads it")
        self.assertEqual(0o644, self.system.modes[self.paths.record_published])
        # The request file the installer reads is as it was: the record is its own file.
        self.assertEqual({"tag": "v1.1.0", "requestId": self.REQUEST, "at": parse.iso(NOW)}, json.loads(self.system.files[self.paths.request]))

    def test_a_request_without_an_id_or_a_device_gets_an_id_made_here_and_no_device(self):
        self.updates.start()
        self.system.files[self.paths.install_flag] = json.dumps({"requestId": "r1", "tag": "v1.1.0", "deviceId": "the admin; rm -rf"})
        self.updates.tick(NOW)
        record = self.record()
        self.assertRegex(record["id"], update.ULID_PATTERN)
        self.assertIsNone(record["deviceId"])
        self.assertNotEqual(update.new_id(NOW), update.new_id(NOW))
        self.assertEqual(update.new_id(NOW)[:10], update.new_id(NOW)[:10], "the time is the id's first ten characters")
        self.assertLess(update.new_id(NOW), update.new_id(NOW + 1))

    def begun(self, **over) -> None:
        record = {"id": self.REQUEST, "tag": "v1.1.0", "fromVersion": "1.0.0", "toVersion": "1.1.0", "deviceId": self.ADMIN, "state": "started",
                  "reasonCode": None, "startedAt": parse.iso(NOW - 400), "endedAt": None}
        record.update(over)
        self.system.files[self.paths.record] = json.dumps(record)

    def test_a_trial_that_was_not_kept_ends_the_record_rolled_back_with_the_commit_units_code(self):
        self.begun()
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 400),
                                                           "failure": "the agent has written no status since the boot; the radio is plugged in and the hub has not connected to it",
                                                           "failureCode": "trial_agent_silent", "failedAt": parse.iso(NOW - 60)})
        self.updates.start()
        last = self.published()["last"]
        self.assertEqual(("failed", "trial_agent_silent"), (last["result"], last["reasonCode"]))
        self.assertEqual("trial_agent_silent", self.updates.block(NOW)["reasonCode"])
        record = self.record()
        self.assertEqual(("rolled_back", "trial_agent_silent", parse.iso(NOW)), (record["state"], record["reasonCode"], record["endedAt"]))
        self.assertEqual(record, json.loads(self.system.files[self.paths.record_published]))
        # Settled again (the agent restarts): the record is as it was.
        self.system.time = NOW + 50
        self.updates.start()
        self.assertEqual(record, self.record())

    def test_a_commit_unit_from_before_the_codes_is_read_by_its_words(self):
        # A rollback to a release older than P5-19 and forward again: words, no code.
        for failure, code in ((update.sentence("trial_hub_unhealthy") + "; " + update.sentence("trial_agent_silent"), "trial_hub_unhealthy"),
                              (update.sentence("trial_radio_silent"), "trial_radio_silent"), ("something nobody wrote down", None)):
            self.begun()
            self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b",
                                                               "at": parse.iso(NOW - 400), "failure": failure, "failedAt": parse.iso(NOW - 60)})
            self.updates.start()
            self.assertEqual(code, self.published()["last"]["reasonCode"], failure)
            # The record's end carries a code always (P5-24): words that are nobody's code end it
            # as a trial that did not come up.
            self.assertEqual(("rolled_back", code or "trial_not_started"), (self.record()["state"], self.record()["reasonCode"]))
            self.assertIn(failure, self.published()["last"]["message"])

    def test_a_trial_that_was_kept_ends_the_record_committed_whoever_finds_it(self):
        # The agent finds the committed slot before the commit unit wrote.
        self.begun()
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.1.0\n"
        self.system.respond([SLOT, "current"], "b\n")
        self.system.respond([SLOT, "default"], "b\n")
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 60)})
        self.updates.start()
        self.assertEqual(("committed", None), (self.record()["state"], self.record()["reasonCode"]))
        self.assertIsNone(self.published()["last"]["reasonCode"])
        self.assertEqual("committed", json.loads(self.system.files[self.paths.record_published])["state"])

    def test_the_commit_units_own_end_of_the_record_is_published_at_the_next_tick(self):
        self.begun()
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.1.0\n"
        self.system.respond([SLOT, "current"], "b\n")
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 60)})
        self.updates.start()
        self.assertEqual("started", json.loads(self.system.files[self.paths.record_published])["state"], "the new slot's agent publishes what the old slot began")
        # box-update-commit: last.json, the record, the state file gone.
        self.system.time = NOW + 30
        del self.system.files[self.paths.state]
        self.system.write_text(self.paths.last, json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "slot": "b", "result": "installed", "message": None, "reasonCode": None, "at": parse.iso(NOW + 30)}), 0o644)
        self.begun(state="committed", endedAt=parse.iso(NOW + 30))
        self.system.write_text(self.paths.record, self.system.files[self.paths.record], 0o644)
        self.assertTrue(self.updates.tick(NOW + 30))
        self.assertEqual("committed", json.loads(self.system.files[self.paths.record_published])["state"])

    def test_an_install_cut_off_ends_the_record_as_interrupted_and_a_record_of_another_update_stays(self):
        self.begun()
        self.system.files[self.paths.progress] = json.dumps({"state": "writing", "tag": "v1.1.0", "progress": {"doneBytes": 5, "totalBytes": 10}, "message": None})
        self.updates.start()
        self.assertEqual("interrupted", self.published()["last"]["reasonCode"])
        # Cut off before any trial boot: failed, not rolled back (P5-24).
        self.assertEqual(("failed", "interrupted"), (self.record()["state"], self.record()["reasonCode"]))
        # Another tag's outcome does not end this record; an ended record is not ended again.
        self.begun()
        self.updates.record("v1.2.0-rc.1", "1.0.0", "failed", "x", "download_failed")
        self.assertEqual("started", self.record()["state"])

    def test_the_end_of_a_record_is_one_whole_write_with_its_reason(self):
        # P5-24: the hub writes the audit row of an end once, from the record it reads. The end —
        # state, time, reason code — is one write of the whole file (System.write_text renames it
        # into place), to the record and then to the copy the hub reads; no write in between shows
        # an end without its reason.
        for state, code in (("failed", "download_failed"), ("rolled_back", "trial_hub_unhealthy"), ("committed", None)):
            self.begun()
            seen = []
            written = self.system.write_text

            def watching(path, text, mode, written=written, seen=seen):
                written(path, text, mode)
                if path in (self.paths.record, self.paths.record_published):
                    seen.append((path, json.loads(text)))

            self.system.write_text = watching
            try:
                self.updates.end_record("v1.1.0", state, code)
            finally:
                self.system.write_text = written
            self.assertEqual([self.paths.record, self.paths.record_published], [path for path, _ in seen])
            for _, doc in seen:
                self.assertEqual((state, code, parse.iso(self.system.time)), (doc["state"], doc["reasonCode"], doc["endedAt"]))
        # An end that is not kept names its reason, or it is not written at all.
        for state, code in (("failed", None), ("rolled_back", None), ("rolled_back", "nobody's code"), ("started", None), ("done", "no_space")):
            self.begun()
            with self.assertRaises(ValueError):
                self.updates.end_record("v1.1.0", state, code)
            self.assertEqual(("started", None, None), (self.record()["state"], self.record()["reasonCode"], self.record()["endedAt"]))
        self.begun(state="committed", endedAt=parse.iso(NOW - 10))
        self.updates.record("v1.1.0", "1.0.0", "failed", "x", "download_failed")
        self.assertEqual(("committed", None), (self.record()["state"], self.record()["reasonCode"]))
        # A file that is not a record is none.
        for junk in ("not json", json.dumps({"id": "r1", "state": "started"}), json.dumps({"id": self.REQUEST, "state": "writing"}), json.dumps([1])):
            self.system.files[self.paths.record] = junk
            self.assertIsNone(self.updates.read_record(), junk)

    def test_a_trial_under_way_is_left_to_the_commit_unit(self):
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.1.0\n"
        self.system.respond([SLOT, "current"], "b\n")
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 60)})
        self.updates.start()
        self.assertIn(self.paths.state, self.system.files)
        self.assertEqual("trial", self.updates.block(NOW)["state"])
        self.assertIsNone(self.published()["last"])
        # box-update-commit made the slot permanent: it wrote last.json and removed the state.
        self.system.time = NOW + 30
        del self.system.files[self.paths.state]
        self.system.write_text(self.paths.last, json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "slot": "b", "result": "installed", "message": None, "at": parse.iso(NOW + 30)}), 0o644)
        self.assertTrue(self.updates.tick(NOW + 30))
        self.assertEqual("idle", self.updates.block(NOW + 30)["state"])
        self.assertEqual("installed", self.published()["last"]["result"])
        self.assertEqual("installed", self.published()["releases"][1]["state"])

    def test_a_committed_trial_found_at_start_is_recorded(self):
        # The agent started after the commit unit had swapped the default but before it wrote.
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.1.0\n"
        self.system.respond([SLOT, "current"], "b\n")
        self.system.respond([SLOT, "default"], "b\n")
        self.system.files[self.paths.state] = json.dumps({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW - 60)})
        self.updates.start()
        self.assertEqual(("installed", "1.0.0", "b"), (self.published()["last"]["result"], self.published()["last"]["fromVersion"], self.published()["last"]["slot"]))
        self.assertNotIn(self.paths.state, self.system.files)

    def test_an_install_cut_off_by_a_power_cut_is_reported(self):
        self.system.files[self.paths.progress] = json.dumps({"state": "writing", "tag": "v1.1.0", "progress": {"doneBytes": 5, "totalBytes": 10}, "message": None})
        self.updates.start()
        self.assertEqual("the installation of v1.1.0 was interrupted; the running slot was not changed", self.published()["last"]["message"])
        self.assertEqual("failed", self.updates.block(NOW)["state"])
        self.assertFalse(self.updates.running(), "a new request is taken")

    def test_an_agent_restarted_during_an_install_leaves_it_alone(self):
        self.system.respond(["systemctl", "is-active", "--quiet", "box-update.service"], "", code=0)
        self.system.files[self.paths.progress] = json.dumps({"state": "writing", "tag": "v1.1.0", "progress": {"doneBytes": 5, "totalBytes": 10}, "message": None})
        self.updates.start()
        self.assertIsNone(self.published()["last"])
        self.assertEqual("writing", self.updates.block(NOW)["state"])

    def test_the_agent_writes_the_block_and_takes_the_flags_in_its_own_loop(self):
        system = self.system
        box = agent.Agent(system, log=lambda text: None)
        box.updates.schema_reader = lambda path: 5
        box.start()
        self.assertEqual("idle", json.loads(system.files[agent.STATUS_JSON])["update"]["state"])
        system.files[self.paths.install_flag] = json.dumps({"requestId": "r9", "tag": "v1.1.0"})
        system.time = NOW + 2
        box.tick(NOW + 2)
        self.assertTrue(json.loads(system.files[self.paths.install_result])["accepted"])
        status = json.loads(system.files[agent.STATUS_JSON])
        self.assertEqual(("downloading", "v1.1.0", parse.iso(NOW + 2)), (status["update"]["state"], status["update"]["tag"], status["at"]))


# --- the check ----------------------------------------------------------------------------------------


class FakeNet:
    """GitHub as far as the box asks it: canned answers by address, every request kept."""

    def __init__(self):
        self.answers = {}
        self.requests = []
        self.files = {}
        self.fail_download = None

    def get(self, url, headers, limit):
        self.requests.append((url, dict(headers)))
        answer = self.answers.get(url)
        if isinstance(answer, Exception):
            raise answer
        if answer is None:
            return 404, {}, b""
        status, answered, body = answer
        return status, answered, body

    def download(self, url, path, size, on_progress):
        self.requests.append((url, {}))
        if self.fail_download:
            raise OSError(self.fail_download)
        data = self.files[url]
        if len(data) != size:
            raise OSError(f"{len(data)} of {size} bytes")
        with open(path, "wb") as f:
            f.write(data)
        on_progress(size)


API_URL = f"https://api.github.com/repos/{REPOSITORY}/releases?per_page=30"


class Check(unittest.TestCase):
    def setUp(self):
        self.system = FakeSystem()
        self.paths = update.Paths()
        self.system.files[self.paths.image_env] = "BOX_IMAGE_VERSION=1.0.0\n"
        self.system.respond([SLOT, "current"], "a\n")
        self.said = []
        self.box = update.Box(self.system, log=self.said.append)
        self.box.schema_reader = lambda path: 5
        self.net = FakeNet()
        self.net.answers[API_URL] = (200, {"ETag": 'W/"list-1"', "Content-Type": "application/json"}, json.dumps(recorded_releases()).encode("utf-8"))
        base = f"https://github.com/{REPOSITORY}/releases/download"
        self.manifest_url = f"{base}/v1.1.0/bcentral-box-1.1.0.update.json"
        self.rc_manifest_url = f"{base}/v1.2.0-rc.1/bcentral-box-1.2.0-rc.1.update.json"
        self.net.answers[self.manifest_url] = (200, {}, json.dumps(manifest_of("1.1.0", schema=5)).encode("utf-8"))
        self.net.answers[self.rc_manifest_url] = (200, {}, json.dumps(manifest_of("1.2.0-rc.1", schema=4)).encode("utf-8"))

    def test_the_list_is_fetched_judged_and_published(self):
        doc = update.check(self.box, self.net)
        self.assertEqual(doc, json.loads(self.system.files[self.paths.updates]))
        self.assertEqual(parse.iso(NOW), doc["checkedAt"])
        self.assertIsNone(doc["checkError"])
        self.assertEqual([("v1.2.0-rc.1", "cannot_install", "schema_older"), ("v1.1.0", "newer", None), ("v1.0.0", "installed", None)],
                         [(r["tag"], r["state"], r["reasonCode"]) for r in doc["releases"]])
        url, headers = self.net.requests[0]
        self.assertEqual(API_URL, url)
        self.assertEqual("application/vnd.github+json", headers["Accept"])
        self.assertNotIn("If-None-Match", headers)
        self.assertNotIn("Authorization", headers, "the public API, no credentials")
        # Nothing but the list and the two small manifest files was asked for.
        self.assertEqual([API_URL, self.rc_manifest_url, self.manifest_url], [r[0] for r in self.net.requests])
        self.assertEqual('W/"list-1"', json.loads(self.system.files[self.paths.releases])["etag"])

    def test_the_next_check_sends_the_etag_and_a_304_keeps_the_list(self):
        update.check(self.box, self.net)
        self.net.requests.clear()
        self.net.answers[API_URL] = (304, {}, b"")
        self.system.time = NOW + 3600
        doc = update.check(self.box, self.net)
        self.assertEqual([(API_URL, 'W/"list-1"')], [(url, headers.get("If-None-Match")) for url, headers in self.net.requests])
        self.assertEqual(3, len(doc["releases"]))
        self.assertEqual(parse.iso(NOW + 3600), doc["checkedAt"])

    def test_a_manifest_is_fetched_once_per_upload(self):
        update.check(self.box, self.net)
        self.net.requests.clear()
        self.net.answers[API_URL] = (200, {"etag": 'W/"list-2"'}, self.net.answers[API_URL][2])
        update.check(self.box, self.net)
        self.assertEqual([API_URL], [r[0] for r in self.net.requests])
        self.assertEqual('W/"list-2"', json.loads(self.system.files[self.paths.releases])["etag"])

    def test_the_rate_limit_keeps_the_last_list_and_says_so(self):
        update.check(self.box, self.net)
        self.net.answers[API_URL] = (403, {}, b"")
        self.system.time = NOW + 3600
        doc = update.check(self.box, self.net)
        self.assertEqual("GitHub answered 403", doc["checkError"])
        self.assertEqual(parse.iso(NOW), doc["checkedAt"], "the time of the last list that was read")
        self.assertEqual(3, len(doc["releases"]))

    def test_github_out_of_reach_is_an_error_not_an_empty_list(self):
        update.check(self.box, self.net)
        self.net.answers[API_URL] = OSError("timed out")
        doc = update.check(self.box, self.net)
        self.assertEqual("GitHub was not reached: timed out", doc["checkError"])
        self.assertEqual(3, len(doc["releases"]))

    def test_an_answer_that_is_no_release_list_changes_nothing(self):
        update.check(self.box, self.net)
        for body in (b"<html>captive portal</html>", b'{"message":"Not Found"}', b"\xff\xfe"):
            self.net.answers[API_URL] = (200, {"ETag": '"evil"'}, body)
            doc = update.check(self.box, self.net)
            self.assertTrue(doc["checkError"].startswith("GitHub's answer was not a release list"), body)
            self.assertEqual(3, len(doc["releases"]))
            self.assertEqual('W/"list-1"', json.loads(self.system.files[self.paths.releases])["etag"])

    def test_a_manifest_that_does_not_validate_marks_its_release(self):
        self.net.answers[self.manifest_url] = (200, {}, json.dumps(dict(manifest_of("1.1.0"), schemaVersion="many")).encode("utf-8"))
        doc = update.check(self.box, self.net)
        release = doc["releases"][1]
        self.assertEqual(("cannot_install", "manifest_invalid"), (release["state"], release["reasonCode"]))
        # … and so does the manifest of another version uploaded under this release.
        self.net.answers[self.manifest_url] = (200, {}, json.dumps(manifest_of("1.0.0")).encode("utf-8"))
        self.system.files.pop(self.paths.releases)
        doc = update.check(self.box, self.net)
        self.assertEqual("its manifest could not be read: it is the manifest of version 1.0.0", doc["releases"][1]["reason"])

    def test_the_configured_repository_is_the_one_asked(self):
        self.system.files[self.paths.applied] = json.dumps(dict(EXAMPLE, updates={"repository": "gvf/fork"}))
        doc = update.check(self.box, self.net)
        self.assertEqual("https://api.github.com/repos/gvf/fork/releases?per_page=30", self.net.requests[0][0])
        self.assertEqual(("gvf/fork", [], "GitHub answered 404"), (doc["repository"], doc["releases"], doc["checkError"]))


class Network(unittest.TestCase):
    def test_only_https_to_github_is_fetched(self):
        net = update.Net()
        for url in ("http://api.github.com/repos/x/y/releases", "https://api.github.com.evil.example/x", "https://evil.example/x", "file:///etc/passwd", "https://github.com:8443/x"):
            with self.assertRaises(OSError, msg=url):
                net.get(url, {}, 10)
            with self.assertRaises(OSError, msg=url):
                net.download(url, "unused", 1, lambda done: None)
        with self.assertRaises(OSError):
            net.download("https://api.github.com/x", "unused", 1, lambda done: None)

    def test_a_redirect_is_followed_only_to_https_on_an_asset_host(self):
        handler = update._SafeRedirect()
        request = update.urllib.request.Request("https://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/b.tar")
        followed = handler.redirect_request(request, None, 302, "Found", {}, "https://release-assets.githubusercontent.com/github-production-release-asset/1/2?sig=x")
        self.assertEqual("release-assets.githubusercontent.com", followed.host)
        for target in ("http://release-assets.githubusercontent.com/x", "https://evil.example/b.tar", "https://objects.githubusercontent.com.evil.example/x", "ftp://github.com/x"):
            with self.assertRaises(urllib.error.HTTPError, msg=target):
                handler.redirect_request(request, None, 302, "Found", {}, target)

    def test_a_dropped_download_is_picked_up_with_a_range_request(self):
        data = bytes(range(256)) * 40

        class Response:
            def __init__(self, body, status, fail_after=None):
                self.body = io.BytesIO(body)
                self.status = status
                self.left = fail_after

            def read(self, count):
                if self.left is not None:
                    if self.left <= 0:
                        raise OSError("connection reset")
                    count = min(count, self.left)
                    self.left -= count
                return self.body.read(count)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        class Opener:
            def __init__(self):
                self.ranges = []

            def open(self, request, timeout):
                sent = request.get_header("Range")
                self.ranges.append(sent)
                if sent is None:
                    return Response(data, 200, fail_after=4000)
                start = int(sent[len("bytes="):-1])
                return Response(data[start:], 206, fail_after=3000 if len(self.ranges) == 2 else None)

        net = update.Net()
        net.opener = Opener()
        seen = []
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "b.tar")
            net.download("https://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/b.tar", path, len(data), seen.append)
            with open(path, "rb") as f:
                self.assertEqual(data, f.read())
            self.assertFalse(os.path.exists(path + ".part"))
            self.assertEqual([None, "bytes=4000-", "bytes=7000-"], net.opener.ranges)
            self.assertEqual(len(data), seen[-1])
            # A server that never delivers gives up after the attempts, and leaves the part to resume.
            net.opener = Opener()
            net.opener.open = lambda request, timeout: Response(b"", 200)
            with self.assertRaises(OSError) as raised:
                net.download("https://github.com/twinoak/twinoak.bcentral/releases/download/v1.1.0/c.tar", os.path.join(tmp, "c.tar"), 10, seen.append)
            self.assertIn("0 of 10 bytes after 5 attempts", str(raised.exception))


# --- the install --------------------------------------------------------------------------------------


class HostSystem(agent.System):
    """Real files (the bundle, the two partition stand-ins), faked commands and clock."""

    def __init__(self):
        self.commands = []
        self.handlers = []
        self.free_bytes = 64 * 1024 * 1024 * 1024

    def now(self):
        return NOW

    def statvfs(self, path):
        return types.SimpleNamespace(f_bavail=self.free_bytes // 4096, f_frsize=4096)

    def on(self, prefix, handler):
        self.handlers.insert(0, (list(prefix), handler))

    def run(self, argv, timeout=20):
        self.commands.append(list(argv))
        for prefix, handler in self.handlers:
            if argv[:len(prefix)] == prefix:
                return handler(argv)
        return agent.Result(0, "", "")


def build_bundle(path: str, version: str, boot: bytes, root: bytes, schema: int = 5, minimum=None, change=None) -> dict:
    """An update bundle as box/pi-gen/postrun.sh makes it: manifest.json, boot.img.xz, root.img.xz."""
    parts = {}
    blobs = {}
    for name, raw in (("boot", boot), ("root", root)):
        packed = lzma.compress(raw, format=lzma.FORMAT_XZ)
        blobs[name] = packed
        parts[name] = {"file": f"{name}.img.xz", "size": len(packed), "sha256": hashlib.sha256(packed).hexdigest(), "rawSize": len(raw), "rawSha256": hashlib.sha256(raw).hexdigest()}
    manifest = {"version": version, "imageVersion": version, "hubDigest": "sha256:" + "c" * 64, "schemaVersion": schema, "minFromVersion": minimum, "parts": parts}
    if change is not None:
        change(manifest, blobs)
    with tarfile.open(path, "w") as tar:
        for name, data in (("manifest.json", json.dumps(manifest).encode("utf-8")), ("boot.img.xz", blobs["boot"]), ("root.img.xz", blobs["root"])):
            if data is None:
                continue
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
    return manifest


class Install(unittest.TestCase):
    TAG = "v1.1.0"

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="box-update-install-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        root = self.tmp.replace("\\", "/")
        self.paths = update.Paths(data=root + "/data", hub=root + "/data/hub", lib=root + "/lib", image_env=root + "/image.env", cmdline=root + "/cmdline")
        os.makedirs(self.paths.dir)
        os.makedirs(self.paths.hub)
        with open(self.paths.image_env, "w", encoding="utf-8") as f:
            f.write("BOX_IMAGE_VERSION=1.0.0\n")
        with open(self.paths.cmdline, "w", encoding="utf-8") as f:
            f.write(CMDLINE.replace("root-a", "root-a").strip() + " " + MACHINE_WORD + "\n")
        # The other slot's two partitions: files, larger than the images, full of what was there.
        self.boot_dev = root + "/boot-b"
        self.root_dev = root + "/root-b"
        for path, size in ((self.boot_dev, 256 * 1024), (self.root_dev, 512 * 1024)):
            with open(path, "wb") as f:
                f.write(b"\xee" * size)
        self.boot = os.urandom(100 * 1024)
        self.root = os.urandom(300 * 1024) + b"\0" * (100 * 1024)
        self.system = HostSystem()
        self.system.on([self.paths.slot_tool, "current"], lambda argv: agent.Result(0, "a\n", ""))
        self.system.on([self.paths.slot_tool, "other"], lambda argv: agent.Result(0, "b\n", ""))
        self.system.on([self.paths.slot_tool, "devices", "b"], lambda argv: agent.Result(0, f"{self.boot_dev}\n{self.root_dev}\n", ""))
        self.system.on(["docker", "exec"], lambda argv: agent.Result(0, "/data/backups/bcentral-20251206-054640.sqlite\n", ""))
        self.mounted = {}
        self.slot_files = {self.boot_dev: ("cmdline.txt", CMDLINE), self.root_dev: ("etc/fstab", FSTAB)}
        self.system.on(["mount"], self.mount)
        self.system.on(["umount"], self.umount)
        self.said = []
        self.box = update.Box(self.system, self.paths, log=self.said.append)
        self.box.schema_reader = lambda path: 5
        self.net = FakeNet()
        self.bundle_url = f"https://github.com/{REPOSITORY}/releases/download/{self.TAG}/bcentral-box-1.1.0.update.tar"
        self.signature_url = self.bundle_url + ".sigstore.json"
        self.net.files[self.signature_url] = b'{"mediaType":"application/vnd.dev.sigstore.bundle.v0.3+json"}'
        self.publish_bundle()
        self.box.write_json(self.paths.request, {"tag": self.TAG, "requestId": "r1"})

    def publish_bundle(self, **kwargs) -> dict:
        """The release as GitHub lists it, with the bundle built from **kwargs."""
        path = os.path.join(self.tmp, "release.tar")
        manifest = build_bundle(path, kwargs.pop("version", "1.1.0"), self.boot, self.root, **kwargs)
        with open(path, "rb") as f:
            self.net.files[self.bundle_url] = f.read()
        release = {"tag": self.TAG, "version": "1.1.0", "name": "1.1.0", "publishedAt": None, "prerelease": False, "notes": "",
                   "bundle": {"name": "bcentral-box-1.1.0.update.tar", "url": self.bundle_url, "size": len(self.net.files[self.bundle_url])},
                   "signature": {"name": "bcentral-box-1.1.0.update.tar.sigstore.json", "url": self.signature_url, "size": len(self.net.files[self.signature_url])},
                   "manifest": None}
        with open(self.paths.releases, "w", encoding="utf-8") as f:
            f.write(cache_of([release]))
        return manifest

    def mount(self, argv):
        device, where = argv[3], argv[4]
        relative, text = self.slot_files[device]
        target = os.path.join(where, relative)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        self.mounted[where] = device
        return agent.Result(0, "", "")

    def umount(self, argv):
        device = self.mounted.pop(argv[1])
        relative, _ = self.slot_files[device]
        target = os.path.join(argv[1], relative)
        with open(target, encoding="utf-8", newline="") as f:
            self.slot_files[device] = (relative, f.read())
        os.remove(target)
        return agent.Result(0, "", "")

    def install(self) -> int:
        return update.Installer(self.box, self.net).run()

    def device(self, path: str) -> bytes:
        with open(path, "rb") as f:
            return f.read()

    def last(self) -> dict:
        return self.box.read_json(self.paths.last)

    def ran(self, *prefix) -> list:
        return [c for c in self.system.commands if c[:len(prefix)] == list(prefix)]

    def assert_refused(self, step: str, text: str, slot_untouched: bool = True, reboot_asked: bool = False) -> None:
        """The update stopped at `step`: it is the last outcome, the trial was never armed, no
        download is left behind — and the box is what it was."""
        last = self.last()
        self.assertEqual("failed", last["result"], last)
        self.assertEqual(f"{self.TAG} was not installed ({step}): ", last["message"][:len(f"{self.TAG} was not installed ({step}): ")], last["message"])
        self.assertIn(text, last["message"])
        self.assertEqual(("failed", self.TAG), (self.box.progress()["state"], self.box.progress()["tag"]))
        self.assertEqual(1 if reboot_asked else 0, len(self.ran("systemctl", "reboot")), "no reboot")
        self.assertFalse(os.path.exists(self.paths.state), "no trial was armed")
        self.assertEqual([], [c for c in self.system.commands if c[0] == self.paths.slot_tool and c[1] in ("commit", "autoboot")], "autoboot.txt is never written by an install")
        self.assertEqual([], [n for n in os.listdir(self.paths.dir) if ".update.tar" in n and not n.endswith(".part")], "a refused download is removed")
        if slot_untouched:
            self.assertEqual(b"\xee" * (256 * 1024), self.device(self.boot_dev))
            self.assertEqual(b"\xee" * (512 * 1024), self.device(self.root_dev))
        self.assertEqual("failed", json.loads(self.device(self.paths.updates))["last"]["result"], "published for the portal")
        # P5-19: the reason is a code of the table too, of this step, in the outcome and the status.
        self.assertIn(last["reasonCode"], update.REASONS, last)
        self.assertEqual(step, update.REASONS[last["reasonCode"]][0])
        self.assertEqual(last["reasonCode"], self.box.progress()["reasonCode"])

    def test_every_step_in_order_then_the_reboot_into_the_trial(self):
        self.assertEqual(0, self.install())
        # The other slot holds the images, byte for byte; what lay behind them is untouched.
        self.assertEqual(self.boot, self.device(self.boot_dev)[:len(self.boot)])
        self.assertEqual(self.root, self.device(self.root_dev)[:len(self.root)])
        self.assertEqual(b"\xee" * (256 * 1024 - len(self.boot)), self.device(self.boot_dev)[len(self.boot):])
        # The slot's words: its own root and partitions, this box's machine id.
        self.assertEqual(CMDLINE.strip().replace("root-a", "root-b") + " " + MACHINE_WORD + "\n", self.slot_files[self.boot_dev][1])
        self.assertIn("PARTLABEL=root-b  /  ", self.slot_files[self.root_dev][1])
        self.assertIn("PARTLABEL=boot-b  /boot/firmware", self.slot_files[self.root_dev][1])
        self.assertEqual({}, self.mounted, "both partitions unmounted")
        # The order: verify, write (mounts come after the read-back), backup, sync, reboot.
        names = [c[0] if c[0] not in ("env",) else "cosign" for c in self.system.commands if c[0] in ("env", "mount", "umount", "docker", "sync", "systemctl")]
        self.assertEqual(["cosign", "mount", "umount", "mount", "umount", "docker", "sync", "systemctl"], names)
        self.assertEqual(["systemctl", "reboot", "--reboot-argument=0 tryboot"], self.system.commands[-1], "the bootloader's one-shot flag: the default slot stays the old one")
        self.assertEqual([["docker", "exec", "bcentral-hub", "dotnet", "bcentral.dll", "backup"]], self.ran("docker"))
        cosign = self.ran("env")[0]
        self.assertEqual([f"TUF_ROOT={self.paths.tuf}", f"HOME={self.paths.tuf}", self.paths.cosign, "verify-blob"], cosign[1:5])
        self.assertEqual("https://github.com/twinoak/twinoak.bcentral/.github/workflows/release.yml@refs/tags/v1.1.0", cosign[cosign.index("--certificate-identity") + 1])
        self.assertEqual("refs/tags/v1.1.0", cosign[cosign.index("--certificate-github-workflow-ref") + 1])
        self.assertEqual({"tag": "v1.1.0", "version": "1.1.0", "fromVersion": "1.0.0", "fromSlot": "a", "toSlot": "b", "at": parse.iso(NOW)}, self.box.read_json(self.paths.state))
        self.assertEqual("rebooting", self.box.progress()["state"])
        self.assertIsNone(self.last(), "the outcome is the commit unit's to write")
        self.assertFalse(os.path.exists(self.paths.request))
        self.assertEqual([], [n for n in os.listdir(self.paths.dir) if "update.tar" in n], "the bundle is removed once written")
        self.assertEqual([self.signature_url, self.bundle_url], [r[0] for r in self.net.requests])

    def test_no_request_no_install(self):
        os.remove(self.paths.request)
        self.assertEqual(1, self.install())
        self.assertEqual([], self.net.requests)
        self.assertEqual([], self.ran("env"))

    def test_a_tag_that_is_not_in_the_list_is_refused(self):
        self.box.write_json(self.paths.request, {"tag": "v9.9.9"})
        self.TAG = "v9.9.9"
        self.assertEqual(1, self.install())
        self.assert_refused("request", "v9.9.9 is not in the box's list of releases")
        self.assertEqual([], self.net.requests)

    def test_too_little_room_on_data_is_refused_before_the_download(self):
        self.system.free_bytes = 100 * 1024 * 1024
        self.assertEqual(1, self.install())
        self.assert_refused("space", "/data has 100 MB free, the update needs 256 MB")
        self.assertEqual([], self.net.requests)

    def test_a_failed_download_is_refused(self):
        self.net.fail_download = "3 of 9 bytes after 5 attempts: connection reset"
        self.assertEqual(1, self.install())
        self.assert_refused("download", "connection reset")
        self.assertEqual([], self.ran("env"), "nothing to verify")

    def test_a_signature_cosign_refuses_stops_everything(self):
        self.system.on(["env"], lambda argv: agent.Result(1, "", "Error: none of the expected identities matched what was in the certificate\nmain.go:74: error during command execution"))
        self.assertEqual(1, self.install())
        self.assert_refused("signature", "none of the expected identities matched")
        self.assertEqual("signature_invalid", self.last()["reasonCode"])
        self.assertEqual([], self.ran("mount"))
        self.assertEqual([], self.ran("docker"), "no backup, no reboot: nothing happened")

    def test_a_trust_root_cosign_cannot_fetch_is_its_own_refusal_and_names_the_host(self):
        # P5-19 (open-questions 4.17): the uplink reaches GitHub and not Sigstore's mirror.
        self.system.on(["env"], lambda argv: agent.Result(1, "", Signer.NO_TRUST_ROOT))
        self.assertEqual(1, self.install())
        self.assert_refused("signature", "Sigstore's root of trust could not be fetched from tuf-repo-cdn.sigstore.dev; the signature was not checked: ")
        self.assertEqual("trust_root_unreachable", self.last()["reasonCode"])
        self.assertEqual([], self.ran("mount"))
        self.assertEqual([], self.ran("docker"))

    def test_a_refused_step_ends_the_updates_record_failed_and_a_reboot_leaves_it_started(self):
        request = "01JEFG00000000000000000REQ"
        self.box.begin_record(request, self.TAG, "1.1.0", None, NOW)
        self.system.free_bytes = 100 * 1024 * 1024
        self.assertEqual(1, self.install())
        record = self.box.read_record()
        self.assertEqual((request, "failed", "no_space"), (record["id"], record["state"], record["reasonCode"]))
        self.assertEqual(record, self.box.read_json(self.paths.record_published))
        # The next request: a new record; the install goes through and the trial is the commit unit's.
        self.system.free_bytes = 10 * 1024 * 1024 * 1024
        self.box.write_json(self.paths.request, {"tag": self.TAG, "requestId": "r2"})
        second = self.box.begin_record("01JEFG0000000000000000REQ2", self.TAG, "1.1.0", None, NOW)
        self.assertEqual(0, self.install())
        self.assertEqual(dict(second), self.box.read_record())
        self.assertEqual("started", self.box.read_json(self.paths.record_published)["state"])

    def test_cosign_missing_from_the_image_is_a_refusal(self):
        self.system.on(["env"], lambda argv: agent.Result(127, "", "env: 'cosign': No such file or directory"))
        self.assertEqual(1, self.install())
        self.assert_refused("signature", "No such file or directory")

    def test_a_bundle_of_another_version_than_the_tag_is_refused(self):
        self.publish_bundle(version="1.0.5")
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "the bundle is version 1.0.5, not v1.1.0")

    def test_a_part_that_does_not_have_the_manifests_hash_is_refused_before_any_write(self):
        def change(manifest, blobs):
            data = bytearray(blobs["root"])
            data[len(data) // 2] ^= 0x01
            blobs["root"] = bytes(data)

        self.publish_bundle(change=change)
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "root.img.xz does not have the manifest's SHA-256")

    def test_a_part_of_another_size_or_missing_is_refused(self):
        self.publish_bundle(change=lambda manifest, blobs: manifest["parts"]["boot"].update(size=manifest["parts"]["boot"]["size"] + 1))
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "boot.img.xz is ")
        self.box.write_json(self.paths.request, {"tag": self.TAG})
        self.publish_bundle(change=lambda manifest, blobs: blobs.update(boot=None))
        self.assertEqual(1, self.install())
        self.assert_refused("bundle", "boot.img.xz is not in the bundle")

    def test_a_manifest_the_decision_table_refuses_is_refused_at_install_too(self):
        # The list showed no manifest (the release has no manifest file); the signed one decides.
        self.box.schema_reader = lambda path: 6
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "its hub knows store schema 5, the data on this box is at 6")
        self.box.schema_reader = lambda path: 5
        self.box.write_json(self.paths.request, {"tag": self.TAG})
        self.publish_bundle(minimum="1.0.5")
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "it can be installed from version 1.0.5 or newer; this box runs 1.0.0")

    def test_an_invalid_manifest_is_refused(self):
        self.publish_bundle(change=lambda manifest, blobs: manifest.update(schemaVersion=None))
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "schemaVersion is not a positive integer")

    def test_an_image_larger_than_the_slot_is_refused_before_any_write(self):
        with open(self.boot_dev, "wb") as f:
            f.write(b"\xee" * 1024)
        self.assertEqual(1, self.install())
        self.assert_refused("manifest", "the boot image is larger than the slot's boot partition", slot_untouched=False)
        self.assertEqual(b"\xee" * 1024, self.device(self.boot_dev))
        self.assertEqual(b"\xee" * (512 * 1024), self.device(self.root_dev))

    def test_an_image_that_decompresses_to_something_else_is_refused(self):
        # The compressed part has the manifest's hash, the image inside it does not: the write is
        # caught by the hash taken on the way, and the slot — not the default — is never booted.
        def change(manifest, blobs):
            manifest["parts"]["root"]["rawSha256"] = "0" * 64

        self.publish_bundle(change=change)
        self.assertEqual(1, self.install())
        self.assert_refused("write", "root.img.xz did not decompress to the manifest's image", slot_untouched=False)
        self.assertEqual([], self.ran("mount"))

    def test_an_image_longer_than_the_manifest_says_is_not_written_past_its_size(self):
        def change(manifest, blobs):
            manifest["parts"]["root"]["rawSize"] = 1024

        self.publish_bundle(change=change)
        self.assertEqual(1, self.install())
        self.assert_refused("write", "root.img.xz holds more than the manifest's 1024 bytes", slot_untouched=False)
        self.assertEqual(b"\xee" * (512 * 1024 - 1024), self.device(self.root_dev)[1024:], "not one byte past the stated size")

    def test_a_slot_that_reads_back_differently_is_refused(self):
        # A partition that loses the write (a failing disk): the read-back catches it.
        real_read_back = update.Installer.read_back

        def spoil(installer, part, device):
            if device == self.root_dev:
                with open(device, "r+b") as f:
                    f.seek(4096)
                    f.write(b"\x00\x01\x02")
            real_read_back(installer, part, device)

        update.Installer.read_back = spoil
        self.addCleanup(setattr, update.Installer, "read_back", real_read_back)
        self.assertEqual(1, self.install())
        self.assert_refused("read back", "does not hold the image that was written", slot_untouched=False)
        self.assertEqual([], self.ran("mount"))

    def test_a_bundle_whose_boot_files_have_no_labelled_root_is_refused(self):
        self.slot_files[self.boot_dev] = ("cmdline.txt", "console=tty1 root=PARTUUID=1234-02 rootwait\n")
        self.assertEqual(1, self.install())
        self.assert_refused("slot", "cmdline.txt of slot b", slot_untouched=False)
        self.assertEqual({}, self.mounted)

    def test_without_a_backup_there_is_no_reboot(self):
        self.system.on(["docker", "exec"], lambda argv: agent.Result(1, "", "Error response from daemon: container bcentral-hub is not running"))
        self.assertEqual(1, self.install())
        self.assert_refused("backup", "the hub's store was not backed up: Error response from daemon", slot_untouched=False)

    def test_a_refused_reboot_disarms_the_trial(self):
        self.system.on(["systemctl", "reboot"], lambda argv: agent.Result(1, "", "Failed to set reboot parameter"))
        self.assertEqual(1, self.install())
        self.assert_refused("reboot", "Failed to set reboot parameter", slot_untouched=False, reboot_asked=True)

    def test_an_image_without_a_second_slot_is_refused(self):
        self.system.on([self.paths.slot_tool, "other"], lambda argv: agent.Result(1, "", "box-slot: the root is not a slot"))
        self.assertEqual(1, self.install())
        self.assert_refused("slot", "this image has no second slot")
        self.assertEqual([], self.net.requests)


if __name__ == "__main__":
    unittest.main()
