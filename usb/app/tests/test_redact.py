"""Made-up identifiers only."""
import json
from pathlib import Path
import tempfile
import unittest

import redact
import session as sessions

H = redact.HIDDEN


class Known(unittest.TestCase):
    """What was found on this PC is taken out however it is written."""

    def assert_hidden(self, identifier, *spellings):
        redactor = redact.Redactor([identifier])
        for spelling in spellings:
            with self.subTest(identifier=identifier, spelling=spelling):
                out = redactor.text(f"ata1.00: {spelling} failed command")
                self.assertEqual(out, f"ata1.00: {H} failed command")

    def test_case_separators_and_order(self):
        self.assert_hidden("QZX7-4411-KLMN", "QZX7-4411-KLMN", "qzx74411klmn", "QZX7 4411 KLMN", "Qzx7_4411.klmn",
                           "NMLK11447XZQ", "ZQ7X44-11LKNM")

    def test_hexadecimal_forms(self):
        self.assert_hidden("0x00a1b2c3d4e5f607", "00A1B2C3D4E5F607", "00:A1:B2:C3:D4:E5:F6:07",
                           "07-f6-e5-d4-c3-b2-a1-00", "00a1b2c3 d4e5f607")
        self.assert_hidden("WXY12345", "5758593132333435")
        # SMBIOS stores the first parts of a UUID turned around.
        self.assert_hidden("a1b2c3d4-e5f6-4718-9a0b-1c2d3e4f5a6b", "d4c3b2a1-f6e5-1847-9a0b-1c2d3e4f5a6b")

    def test_a_short_identifier_only_as_a_whole_word(self):
        redactor = redact.Redactor(["K7Q2"])
        self.assertEqual(redactor.text("id K7Q2, rev AK7Q2B"), f"id {H}, rev AK7Q2B")

    def test_placeholders_stay(self):
        redactor = redact.Redactor(["Default string", "0000000000", "FFFFFFFF", "None", "abc", "PCMieru",
                                    "To Be Filled By O.E.M.", "0x0000000000000000"])
        text = "Default string 0000000000 FFFFFFFF None abc PCMieru To Be Filled By O.E.M."
        self.assertEqual(redactor.text(text), text)


class Forms(unittest.TestCase):
    """What has the form of an identifier goes even when nothing is known about it."""

    def test_shapes(self):
        redactor = redact.Redactor()
        for secret in ("de305d54-75b4-431b-adb2-eb6b9e546014", "de305d5475b4431badb2eb6b9e546014",
                       "02:42:ac:11:00:02", "02-42-AC-11-00-02", "0242.ac11.0002", "enx0242ac110002",
                       "192.168.77.13", "fe80::42:acff:fe11:2", "2001:db8:0:0:8:800:200c:417a",
                       "naa.5000c500a1b2c3d4", "0x5000c500a1b2c3d4", "eui.0025385a01b2c3d4",
                       "nqn.2014-08.org.nvmexpress:1b361b36ZZSERIAL9:Model", "someone@example.com",
                       "VK7JG-NPHTM-C97JM-9MPGT-3V66T"):
            with self.subTest(secret):
                out = redactor.text(f"before {secret} after")
                self.assertTrue(out.startswith("before ") and out.endswith(" after") and H in out, out)
                self.assertNotIn(secret[-6:], out)

    def test_announced_values(self):
        redactor = redact.Redactor()
        for text, secret in (("usb 1-1: SerialNumber: ZZ998877", "ZZ998877"),
                             ("S/N: ZZ998877 bad", "ZZ998877"),
                             ("root=UUID=1234-ABCD ro", "1234-ABCD"),
                             ("by-label/MYDISK ok", "MYDISK"),
                             ("BTRFS: device label holiday devid 1", "holiday"),
                             ('wlan0: SSID="ourhouse"', "ourhouse"),
                             ("Hostname: kitchen-pc", "kitchen-pc")):
            with self.subTest(text):
                self.assertNotIn(secret, redactor.text(text))

    def test_models_versions_and_errors_stay(self):
        redactor = redact.Redactor()
        for text in ("Samsung SSD 990 PRO 1TB", "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz",
                     "nvme nvme0: I/O 12 QID 3 timeout, aborting", "ata1.00: exception Emask 0x0 SAct 0x0",
                     "usb 1-1: New USB device strings: Mfr=1, Product=2, SerialNumber=3",
                     "8086:a170 pci 0000:00:1f.3", "[   12.345678] i915 firmware version 1.2.3.4",
                     "ACPI BIOS Error (bug): AE_NOT_FOUND"):
            with self.subTest(text):
                self.assertEqual(redactor.text(text), text)


class Trees(unittest.TestCase):
    def test_keys_values_and_numbers(self):
        redactor = redact.Redactor(["SER123456", "987654321"])
        tree = redactor.tree({"serial_number": "x", "wwn": {"id": 1}, "SER123456": 987654321,
                              "list": ["a SER123456", float("nan"), True, None, 5],
                              "version": {"driver": "10.0.19041.1"}, "gateway": "10.0.0.138"})
        self.assertEqual(tree, {H: H, "list": [f"a {H}", None, True, None, 5],
                                "version": {"driver": "10.0.19041.1"}, "gateway": H})

    def test_reports(self):
        found = set(redact.from_report({
            "serial_number": "AAA111", "wwn": {"naa": 5, "oui": 0x2538, "id": 0x1234},
            "nvme_namespaces": [{"eui64": {"oui": 0x2538, "ext_id": 0x99}}], "sn": "BBB222 ", "subnqn": "nqn.x"}))
        self.assertEqual(found, {"AAA111", "5002538000001234", "0025380000000099", "BBB222 ", "nqn.x"})

    def test_sysfs(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)

            def put(name, data):
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)
            put("sys/class/dmi/id/product_serial", b"DMI-SER-1\n")
            put("sys/class/net/eth0/address", b"02:42:ac:11:00:02\n")
            put("sys/class/block/sda/device/wwid", b"t10.ATA     Model X     WWID-SER-2\n")
            put("sys/class/block/sdb/device/vpd_pg80", b"\x00\x80\x00\x09VPD-SER-3")
            redactor = redact.Redactor(redact.from_sysfs(sessions.Session(root)))
            for text in ("DMI-SER-1", "0242AC110002", "WWID-SER-2", "VPD-SER-3"):
                self.assertEqual(redactor.text(text), H, text)
            json.dumps(redactor.tree({"a": "DMI-SER-1"}))


if __name__ == "__main__":
    unittest.main()
