"""Unit tests for the P4-08 stub agent and the presence reader (python3 -m unittest, run by
box/check.sh)."""

import json
import os
import tempfile
import unittest

import box_agent_stub as agent
import box_presence as presence

IMAGE_ENV = {
    "BOX_IMAGE_VERSION": "0.5.0",
    "BCENTRAL_HUB_IMAGE": "ghcr.io/twinoak/bcentral-hub:0.5.0",
    "BCENTRAL_HUB_IMAGE_DIGEST": "sha256:" + "0" * 64,
}


class PresenceWindow(unittest.TestCase):
    def test_closed_without_a_press(self):
        self.assertEqual(agent.presence_block(1_000_000, None), {"open": False, "until": None})

    def test_open_for_ten_minutes_after_a_press(self):
        block = agent.presence_block(1_000_000 + 599, 1_000_000)
        self.assertTrue(block["open"])
        self.assertEqual(block["until"], agent.iso(1_000_600))

    def test_closed_at_ten_minutes(self):
        self.assertEqual(agent.presence_block(1_000_600, 1_000_000), {"open": False, "until": None})

    def test_a_press_in_the_future_does_not_open(self):
        self.assertFalse(agent.presence_block(1_000_000, 1_000_300)["open"])


class Uplink(unittest.TestCase):
    def test_no_file_is_no_uplink(self):
        self.assertEqual(agent.uplink_block(None), {"kind": "none", "up": False})

    def test_wifi_up(self):
        self.assertEqual(
            agent.uplink_block("wlan-up wifi up"), {"kind": "wifi", "up": True, "interface": "wlan-up"}
        )

    def test_unknown_kind_reads_as_none(self):
        self.assertEqual(agent.uplink_block("eth9 weird up")["kind"], "none")


class Status(unittest.TestCase):
    def test_shape_in_setup_mode(self):
        doc = agent.status(1_700_000_000, None, {}, None, IMAGE_ENV, 123.4, 48123)
        self.assertEqual(doc["mode"], "setup")
        self.assertEqual(doc["at"], "2023-11-14T22:13:20Z")
        self.assertEqual(doc["presence"], {"open": False, "until": None})
        self.assertEqual(doc["uplink"], {"kind": "none", "up": False})
        self.assertEqual(
            doc["system"], {"imageVersion": "0.5.0", "hubVersion": "0.5.0", "uptimeSeconds": 123, "socTempC": 48.1}
        )

    def test_system_block_omitted_without_the_image_facts(self):
        doc = agent.status(1_700_000_000, None, {"BOX_MODE": "operational"}, "eth0 ethernet up", {}, None, None)
        self.assertEqual(doc["mode"], "operational")
        self.assertNotIn("system", doc)
        self.assertEqual(doc["uplink"]["kind"], "ethernet")

    def test_bad_mode_reads_as_setup(self):
        self.assertEqual(agent.status(0, None, {"BOX_MODE": "banana"}, None, {}, None, None)["mode"], "setup")

    def test_parse_env_skips_comments(self):
        self.assertEqual(agent.parse_env("# c\n\nA=1\nB = two words \n"), {"A": "1", "B": "two words"})

    def test_write_atomic_leaves_no_temp_file(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "status.json")
            agent.write_atomic(path, {"mode": "setup"})
            with open(path, encoding="utf-8") as f:
                self.assertEqual(json.load(f), {"mode": "setup"})
            self.assertEqual(sorted(os.listdir(d)), ["status.json"])


class PresenceReader(unittest.TestCase):
    def test_key_power_bit(self):
        # KEY_POWER is bit 116: word 1 of 2 (64-bit words), bit 52 → 0x10000000000000.
        self.assertTrue(presence.has_key("10000000000000 0", presence.KEY_POWER))
        self.assertFalse(presence.has_key("0", presence.KEY_POWER))
        self.assertFalse(presence.has_key("", presence.KEY_POWER))

    def test_event_size_is_24_bytes(self):
        self.assertEqual(presence.EVENT_SIZE, 24)

    def test_record_press_writes_the_integer_time(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "presence")
            presence.record_press(1_700_000_000.7, path)
            with open(path, encoding="ascii") as f:
                self.assertEqual(f.read(), "1700000000\n")


if __name__ == "__main__":
    unittest.main()
