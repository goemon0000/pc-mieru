import struct
import unittest

import erase
from erase import plan

AC = {"portable": False, "battery": False, "acOnline": None}


def facts(kind="ata", **more):
    base = {"name": "sda", "nodes": ["sda"], "kind": kind, "connection": {"ata": "sata", "nvme": "pcie", "emmc": "mmc"}[kind],
            "model": "Example Disk", "serial": "FAKE-0001", "bytes": 4096, "dev": "8:0", "boot": False,
            "removable": False, "inUse": [], "media": "ssd", "tcgLocking": False, "sanitizeState": "idle",
            "sanitize": {"block": True, "crypto": True, "overwrite": True},
            "security": {"supported": True, "enabled": False, "locked": False, "frozen": False, "expired": False,
                         "enhanced": True},
            "hidden": {"hpa": False, "dco": False, "ama": False}}
    if kind == "nvme":
        base.update(format=True, lbaf=0, fna=0, unseenNamespaces=False, security=None)
    return {**base, **more}


def ids(made):
    return [one["id"] for one in made["methods"]]


class Decisions(unittest.TestCase):
    def methods(self, **more):
        kind = more.pop("kind", "ata")
        return ids(plan.make_plan(facts(kind, **more), AC))

    def test_nvme_order_and_categories(self):
        made = plan.make_plan(facts("nvme"), AC)
        self.assertEqual([(m["id"], m["category"], m["zero"]) for m in made["methods"]],
                         [("nvme-sanitize-block", "purge", False), ("nvme-sanitize-crypto", "purge", False),
                          ("nvme-format", "clear", False), ("overwrite", "clear", True)])
        self.assertIn("allNamespaces", made["notes"])
        self.assertIn("overwriteReach", made["notes"])
        self.assertNotIn("unseenNamespaces", made["notes"])
        self.assertIn("unseenNamespaces", plan.make_plan(facts("nvme", unseenNamespaces=None), AC)["notes"])

    def test_nvme_without_a_capability_skips_it(self):
        none = {"block": False, "crypto": False, "overwrite": False}
        self.assertEqual(self.methods(kind="nvme", sanitize=none), ["nvme-format", "overwrite"])
        for broken in ({"format": False}, {"lbaf": None}, {"fna": None},
                       {"fna": 0x08, "nodes": ["nvme0n1", "nvme0n2"]}):
            self.assertEqual(self.methods(kind="nvme", sanitize=none, **broken), ["overwrite"], broken)
        self.assertEqual(self.methods(kind="nvme", sanitize=none, fna=0x08), ["nvme-format", "overwrite"])

    def test_sata_ssd_and_hdd(self):
        self.assertEqual(self.methods(), ["ata-sanitize-block", "ata-sanitize-crypto", "ata-secure-erase", "overwrite"])
        self.assertEqual(self.methods(media="hdd"), ["ata-sanitize-overwrite", "overwrite"])
        unknown = plan.make_plan(facts(media=None), AC)
        self.assertEqual(ids(unknown), ["ata-sanitize-block", "ata-sanitize-crypto", "ata-sanitize-overwrite", "overwrite"])
        self.assertIn("mediaUnknown", unknown["notes"])
        self.assertEqual([m["category"] for m in plan.make_plan(facts(), AC)["methods"]],
                         ["purge", "purge", "clear", "clear"])

    def test_security_erase_is_left_out(self):
        usual = facts()["security"]
        for change, note in (({"frozen": True}, "frozen"), ({"enabled": True}, "passwordSet"),
                             ({"expired": True}, None), ({"enhanced": False}, None), ({"supported": False}, None)):
            made = plan.make_plan(facts(security={**usual, **change}), AC)
            self.assertNotIn("ata-secure-erase", ids(made), change)
            if note:
                self.assertIn(note, made["notes"])

    def test_sanitize_state(self):
        for state, note in (("frozen", "sanitizeFrozen"), (None, "sanitizeUnknown")):
            made = plan.make_plan(facts(sanitizeState=state), AC)
            self.assertEqual(ids(made), ["ata-secure-erase", "overwrite"], state)
            self.assertIn(note, made["notes"])
        failed = plan.make_plan(facts(sanitizeState="failed"), AC)
        self.assertEqual(ids(failed), ["ata-sanitize-block", "ata-sanitize-crypto"])
        self.assertIn("sanitizeFailed", failed["notes"])
        nothing = plan.make_plan(facts(sanitizeState="failed", sanitize={}), AC)
        self.assertEqual((ids(nothing), nothing["refusals"]), ([], ["noMethod"]))

    def test_emmc(self):
        self.assertEqual(self.methods(kind="emmc", emmcSecure=True), ["emmc-secure-erase", "overwrite"])
        self.assertEqual(self.methods(kind="emmc", emmcSecure=False), ["overwrite"])
        self.assertIsNone(plan.make_plan(facts("emmc", emmcSecure=True), AC)["methods"][0]["category"])

    def test_hidden_areas_are_never_called_clear(self):
        for area in ("hpa", "dco", "ama"):
            for value, note in ((True, "hidden"), (None, "hiddenUnknown")):
                made = plan.make_plan(facts(hidden={"hpa": False, "dco": False, "ama": False, area: value}), AC)
                self.assertIsNone(made["methods"][-1]["category"], (area, value))
                self.assertIn(note, made["notes"])

    def test_refusals(self):
        usual = facts()["security"]
        cases = [({"boot": True}, "boot"), ({"connection": "usb"}, "usb"), ({"connection": "raid"}, "raid"),
                 ({"connection": "other"}, "unreachable"), ({"connection": None}, "unreachable"),
                 ({"removable": True}, "removable"), ({"removable": None}, "removable"),
                 ({"inUse": ["mounted"]}, "inUse"), ({"inUse": None}, "useUnknown"),
                 ({"missingTool": "hdparm"}, "noTool"), ({"unreadable": True}, "unreadable"),
                 ({"model": ""}, "unreadable"), ({"serial": None}, "unreadable"), ({"bytes": None}, "unreadable"),
                 ({"dev": None}, "unreadable"), ({"tcgLocking": True}, "tcg"), ({"tcgLocking": None}, "tcgUnknown"),
                 ({"security": {**usual, "locked": True}}, "locked"), ({"sanitizeState": "inProgress"}, "sanitizing")]
        for change, reason in cases:
            made = plan.make_plan(facts(**change), AC)
            self.assertEqual((made["refusals"], made["methods"]), ([reason], []), change)

    def test_power(self):
        def refused(portable, battery, online):
            return plan.power_refused({"portable": portable, "battery": battery, "acOnline": online})
        for case in ((True, True, True), (False, False, None), (None, None, True)):
            self.assertFalse(refused(*case), case)
        for case in ((True, True, False), (True, True, None), (True, False, None), (False, True, None),
                     (False, None, None), (None, None, None), (None, True, None), (None, False, False),
                     (False, True, False)):
            self.assertTrue(refused(*case), case)
        unsure = {"portable": None, "battery": False, "acOnline": None}
        made = plan.make_plan(facts(), unsure)
        self.assertEqual((made["refusals"], made["confirm"]), ([], ["mainsPower"]))
        self.assertEqual(plan.make_plan(facts(), AC)["confirm"], [])
        self.assertEqual(plan.make_plan(facts(boot=True), unsure)["confirm"], [])
        self.assertEqual(plan.make_plan(facts(), {"portable": True, "battery": True, "acOnline": False})["refusals"],
                         ["power"])


class Parsing(unittest.TestCase):
    def test_identify(self):
        words = [0] * 256
        for start, text, length in ((10, "FAKE-SERIAL", 20), (27, "Example Disk", 40)):
            raw = text.ljust(length).encode()
            words[start:start + length // 2] = [int.from_bytes(raw[i:i + 2], "big") for i in range(0, length, 2)]
        words[59], words[82], words[83], words[100] = 0xB000, 0x0402, 0x4C00, 0x2000
        words[128], words[90], words[217], words[48], words[119] = 0x21, 0x8000 | 3, 1, 0x4001, 0x0100
        text = "\n/dev/sda:\n" + "".join(" ".join(f"{w:04x}" for w in words[i:i + 8]) + "\n" for i in range(0, 256, 8))
        found = plan.ata_facts(plan.parse_istdout(text))
        self.assertEqual((found["serial"], found["model"], found["sectors"], found["media"], found["eraseMinutes"]),
                         ("FAKE-SERIAL", "Example Disk", 0x2000, "ssd", 6))
        self.assertEqual(found["sanitize"], {"block": True, "crypto": True, "overwrite": False})
        self.assertTrue(found["security"]["supported"] and found["security"]["enhanced"])
        self.assertTrue(found["tcgSupported"] and found["hpaSupported"] and found["dcoSupported"]
                        and found["amaSupported"])
        words[59] = 0xE000  # the command bits count only with the feature set bit
        self.assertFalse(any(plan.ata_facts(words)["sanitize"].values()))
        for rotation, media in ((7200, "hdd"), (0, None), (0xFFFF, None)):
            words[217] = rotation
            self.assertEqual(plan.ata_facts(words)["media"], media)
        self.assertIsNone(plan.parse_istdout(text[:-40]))
        self.assertIsNone(plan.parse_istdout("HDIO_DRIVE_CMD(identify) failed"))

    def test_hidden_area_answers(self):
        line = " max sectors   = {}, {}\n"
        self.assertEqual(plan.parse_hpa(line.format("100/100", "HPA is disabled"), False), (False, False))
        self.assertEqual(plan.parse_hpa(line.format("90/100", "HPA is enabled"), False), (True, False))
        self.assertEqual(plan.parse_hpa(line.format("100/100", "ACCESSIBLE MAX ADDRESS disabled"), True), (False, False))
        self.assertEqual(plan.parse_hpa(line.format("100/100", "ACCESSIBLE MAX ADDRESS enabled"), True), (False, True))
        self.assertEqual(plan.parse_hpa(line.format("100/100", "HPA is disabled"), True), (False, None))
        self.assertEqual(plan.parse_hpa(line.format("100/1", "HPA setting seems invalid"), False), (None, False))
        self.assertEqual(plan.parse_hpa("", True), (None, None))
        self.assertIs(plan.parse_dco("\tReal max sectors: 200\n", 100), True)
        self.assertIs(plan.parse_dco("\tReal max sectors: 100\n", 100), False)
        self.assertIsNone(plan.parse_dco("DCO_IDENTIFY: Input/output error", 100))

    def test_sanitize_status(self):
        text = "Sanitize status:\n    State:    SD{}\n    Progress: 0x8000 (50%)\n{}"
        done = plan.parse_sanitize_status(text.format("0 Sanitize Idle",
                                                      "    Last Sanitize Operation Completed Without Error\n"))
        self.assertEqual((done["state"], done["ok"]), ("idle", True))
        busy = plan.parse_sanitize_status(text.format("2 Sanitize operation In Process", ""))
        self.assertEqual((busy["state"], busy["ok"], busy["percent"]), ("inProgress", False, 50))
        self.assertEqual(plan.parse_sanitize_status(text.format("1 Sanitize Frozen", ""))["state"], "frozen")
        self.assertIsNone(plan.parse_sanitize_status("")["state"])
        for said in ("Drive in SD3 Sanitize Operation Failed state",
                     "SANITIZE device error reason: Last Sanitize Command completed unsuccessfully"):
            failed = plan.parse_sanitize_status("Issuing SANITIZE_STATUS command\n" + said)
            self.assertEqual((failed["state"], failed["ok"]), ("failed", False), said)

    def test_security_protocol_list(self):
        listed = bytes(6) + b"\x00\x02\x00\x01" + bytes(500)
        self.assertEqual(plan.security_protocols(listed), {0, 1})
        for broken in (b"", bytes(6) + b"\x00\x00" + bytes(8), bytes(6) + b"\x02\x00" + bytes(8),
                       b"\x01" + listed[1:], bytes(6) + b"\x00\x01\x01"):
            self.assertIsNone(plan.security_protocols(broken), broken[:12])

    def test_nvme_structures(self):
        data = bytearray(4096)
        data[4:24], data[24:64] = b"FAKE-NVME".ljust(20), b"Example NVMe".ljust(40)
        data[256], data[328], data[516], data[524] = 0x03, 0x02, 1, 0x02
        found = plan.nvme_controller(bytes(data))
        self.assertEqual((found["serial"], found["model"], found["format"], found["security"], found["fna"]),
                         ("FAKE-NVME", "Example NVMe", True, True, 2))
        self.assertEqual(found["sanitize"], {"crypto": False, "block": True, "overwrite": False})
        self.assertIsNone(plan.nvme_controller(b"short"))
        data[26] = 0x21
        self.assertEqual(plan.nvme_lbaf(bytes(data)), 0x11)
        for sstat, state in ((0x101, "idle"), (2, "inProgress"), (3, "failed"), (0, "idle")):
            log = plan.parse_sanitize_log(struct.pack("<HHI", 0x8000, sstat, 0x12))
            self.assertEqual((log["sstat"], log["state"], log["action"], log["percent"]), (sstat & 7, state, 2, 50))
        self.assertIsNone(plan.parse_sanitize_log(b""))

    def test_locking_discovery(self):
        def answer(code, flags):
            descriptor = struct.pack(">HBB", code, 0x10, 12) + bytes([flags]) + bytes(11)
            return struct.pack(">I", 44 + len(descriptor)) + bytes(44) + descriptor
        self.assertIs(plan.discovery_locking(answer(2, 0x03)), True)
        self.assertIs(plan.discovery_locking(answer(2, 0x01)), False)
        self.assertIs(plan.discovery_locking(answer(1, 0xFF)), False)
        self.assertIsNone(plan.discovery_locking(bytes(512)))
        self.assertIsNone(plan.discovery_locking(b""))
        self.assertEqual(plan.parse_security_recv(b"NVME Security Receive Command Success\nraw"), b"raw")
        self.assertEqual(plan.parse_security_recv(b"raw\nbytes"), b"raw\nbytes")

    def test_emmc_features(self):
        line = "Secure Feature support [SEC_FEATURE_SUPPORT: 0x{}]\n"
        self.assertIs(plan.emmc_secure(line.format("55")), True)
        self.assertIs(plan.emmc_secure(line.format("15")), False)
        self.assertIs(plan.emmc_secure(line.format("40")), False)
        self.assertIsNone(plan.emmc_secure(""))


class Words(unittest.TestCase):
    def test_no_claim_we_cannot_make(self):
        for key, (japanese, english) in erase.TEXT.items():
            self.assertTrue(key.startswith("erase.") and japanese and english)
            for banned in ("NIST", "認定", "復元不可能", "100%", "DoD", "証明", "保証", "certificat", "unrecoverable"):
                self.assertNotIn(banned.lower(), (japanese + english).lower(), key)
