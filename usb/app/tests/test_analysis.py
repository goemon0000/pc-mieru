"""A fake PC with made-up identifiers in every place the file is made from."""
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import modules
import pages
import redact
import session as sessions
from modules import analysis
from tests import test_app

collector = sessions.collector

# name -> identifier. Every one is planted somewhere below.
SECRETS = {
    "nvme": "S9ZZNX0W123456A", "ata": "WD-QQ77PLM4411", "usb": "4C530001230987654321", "board": "MB-77Q1-ZK093",
    "system": "PF9XQ2LM", "uuid": "a1b2c3d4-e5f6-4718-9a0b-1c2d3e4f5a6b", "asset": "KAISHA-PC-0042",
    "dimm": "3F7A91C2", "battery": "BATQ55102", "mac": "02:42:ac:11:5e:c7", "eui": "0025385a71b2c3d4",
    "pcie": "00-25-38-ff-fe-9a-bc-de", "host": "tanaka-desktop", "disk": "9f0c1a2b-3344-4d55-8e66-778899aabbcc",
    "label": "TANAKA_DATA", "ip": "192.168.31.77", "mail": "tanaka@example.co.jp",
}
WWN = "5000c500a7e4d321"  # smartctl has it in three numbers
MODELS = ("FAKEDISK PRO 1TB", "EXAMPLE HDD 2000", "Fictional 8GB DDR4", "Sample Board Z1")
ERRORS = ("ata1.00: error: { UNC }", "critical medium error, dev nvme0n1", "ACPI BIOS Error (bug): AE_NOT_FOUND")

DMESG = f"""[    1.000000] usb 1-1: SerialNumber: {SECRETS['usb']}
[    2.000000] nvme nvme0: missing or invalid SUBNQN field.
[    2.100000] nvme nvme0: nqn.2014.08.org.nvmexpress:144d144d{SECRETS['nvme']}    FAKEDISK
[    2.200000] subsysnqn nqn.2014-08.org.example:{SECRETS['nvme']}
[    3.000000] pcieport 0000:00:1c.0: Device Serial Number {SECRETS['pcie']}
[    4.000000] ACPI BIOS Error (bug): AE_NOT_FOUND
[    5.000000] ata1.00: error: {{ UNC }}
[    5.100000] ata1.00: ATA-9: EXAMPLE HDD 2000, {SECRETS['ata'].replace('-', '')}, max UDMA/133
[    6.000000] critical medium error, dev nvme0n1
[    7.000000] EXT4-fs (sdb1): mounted {SECRETS['disk']} {SECRETS['label'].lower()} by {SECRETS['mail']}
[    8.000000] r8169 eth0: {SECRETS['mac'].upper()}, IP {SECRETS['ip']} on {SECRETS['host']}
[    9.000000] wwn 0x{WWN} eui.{SECRETS['eui'].upper()} board {SECRETS['board']}
"""

DMI = f"""Handle 0x0001, DMI type 1, 27 bytes
System Information
\tManufacturer: Fictional
\tProduct Name: Sample Laptop 5
\tSerial Number: {SECRETS['system']}
\tUUID: {SECRETS['uuid']}
Handle 0x0002, DMI type 2, 15 bytes
Base Board Information
\tProduct Name: Sample Board Z1
\tSerial Number: {SECRETS['board']}
\tAsset Tag: {SECRETS['asset']}
\tVersion: rev {SECRETS['board']}
Handle 0x0011, DMI type 17, 40 bytes
Memory Device
\tPart Number: Fictional 8GB DDR4
\tSize: 8 GB
\tSerial Number: {SECRETS['dimm']}
Handle 0x0016, DMI type 22, 26 bytes
Portable Battery
\tName: Cell 3
\tSerial Number: {SECRETS['battery']}
Handle 0x000b, DMI type 11, 5 bytes
OEM Strings
\tString 1: {SECRETS['asset']}
"""

SMART_NVME = {"smartctl": {"version": [7, 4], "exit_status": 0, "argv": ["smartctl", SECRETS["nvme"]]},
              "model_name": "FAKEDISK PRO 1TB", "serial_number": SECRETS["nvme"],
              "nvme_namespaces": [{"eui64": {"oui": 0x002538, "ext_id": 0x5a71b2c3d4}}],
              "firmware_version": "1B2QEXP7", "vendor_note": SECRETS["host"],
              "nvme_error_information_log": {"table": [{"lba": 0, "serial_number": "x", "text": SECRETS["nvme"]}]}}
SMART_ATA = {"smartctl": {"version": [7, 4], "exit_status": 64}, "model_name": "EXAMPLE HDD 2000",
             "serial_number": SECRETS["ata"], "wwn": {"naa": 5, "oui": 0x000c50, "id": 0x0a7e4d321},
             "ata_smart_data": {"note": SECRETS["ata"][::-1]},
             "ata_device_statistics": {"pages": [{"name": f"wwn {WWN}", "lun": SECRETS["ata"].lower()}]}}
SMART_LOG = {"temperature": 310, "media_errors": 2, "percent_used": 4, "serial": SECRETS["nvme"]}
ERROR_LOG = {"errors": [{"error_count": 3, "lba": 77, "status_field": 641, "info": SECRETS["nvme"]},
                        {"error_count": 0, "lba": 0}]}
ID_CTRL = {"sn": SECRETS["nvme"] + "   ", "mn": "FAKEDISK PRO 1TB", "fr": "1B2QEXP7",
           "subnqn": "nqn.2014-08.org.example:" + SECRETS["nvme"], "fguid": "0" * 32, "wctemp": 355}

CMDLINE = (f"BOOT_IMAGE=/live/vmlinuz boot=live live-media=/dev/disk/by-uuid/{SECRETS['disk']} "
           f"nopersistence quiet loglevel=3 secretword=aaa {SECRETS['host']}")
OUTPUT = {"dmesg": DMESG, "dmidecode": DMI, "lspci": "00:00.0 Host bridge [0600]: Fictional [1234:5678]\n",
          "nvme version": "nvme version 2.13\n", "dmidecode --version": "3.6\n", "lspci --version": "lspci 3.13\n",
          "smart-log": json.dumps(SMART_LOG), "error-log": json.dumps(ERROR_LOG), "id-ctrl": json.dumps(ID_CTRL)}

DRIVES = [("nvme0n1", "nvme", {}, "notCollected"), ("sda", "ata", {}, "notCollected"),
          ("mmcblk0", "emmc", {}, "notCollected"), (None, "raid", {}, "notCollected")]


class FakePc:
    def __init__(self):
        self.folder = tempfile.TemporaryDirectory()
        self.root, self.called, self.broken = Path(self.folder.name), [], {}
        for name, text in {
                "proc/cmdline": CMDLINE,
                "proc/sys/kernel/hostname": SECRETS["host"],
                "proc/sys/kernel/osrelease": "6.12.0-amd64",
                "proc/cpuinfo": "processor\t: 0\nmodel name\t: Fictional CPU 3000\nflags\t\t: fpu vme\n"
                                f"Serial\t\t: {SECRETS['system']}\n\nprocessor\t: 1\nmodel name\t: second\n",
                "proc/meminfo": "MemTotal:        8000000 kB\nMemFree:          100000 kB\n",
                "sys/class/hwmon/hwmon0/name": "coretemp",
                "sys/class/hwmon/hwmon0/temp1_input": "45000",
                "sys/class/thermal/thermal_zone0/type": "acpitz",
                "sys/class/thermal/thermal_zone0/temp": "40000",
                "sys/class/power_supply/BAT0/type": "Battery",
                "sys/class/power_supply/BAT0/energy_full": "40000000",
                "sys/class/power_supply/BAT0/model_name": "Cell 3",
                "sys/class/power_supply/BAT0/serial_number": SECRETS["battery"],
                "sys/class/power_supply/hid/type": "Battery",
                "sys/class/power_supply/hid/scope": "Device",
                "sys/class/block/nvme0n1/size": "2000000",
                "sys/class/block/nvme0n1/device/model": "FAKEDISK PRO 1TB",
                "sys/class/block/mmcblk0/device/life_time": "0x01 0x02"}.items():
            self.put(name, text)

    def put(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def command(self, args, accepted=lambda code: code == 0, binary=False):
        self.called.append(args)
        if args[0] == "smartctl":
            key, text = "smartctl", json.dumps(SMART_NVME if "nvme" in args[-1] else SMART_ATA)
        else:
            key = next(k for k in (" ".join(args), *args[1:2], args[0]) if k in OUTPUT)
            text = OUTPUT[key]
        if key in self.broken:
            raise collector.Unavailable(self.broken[key])
        return text.encode() if binary else text

    def session(self, **more):
        session = sessions.Session(self.root, self.command, **more)
        session.identifiers = {collector.normalize(SECRETS["label"]), collector.normalize(SECRETS["ip"])}
        return session


class Base(unittest.TestCase):
    def setUp(self):
        self.pc = FakePc()
        self.addCleanup(self.pc.folder.cleanup)
        drives = patch.object(collector.Collector, "list_drives", lambda self: DRIVES)
        drives.start()
        self.addCleanup(drives.stop)

    def made(self, session=None):
        data = analysis.build(session or self.pc.session())
        text = data.decode("utf-8")
        return data, text, json.loads(text.split("=== JSON ===\n")[1])


class Content(Base):
    def test_nothing_identifies_this_pc(self):
        session = self.pc.session()
        session.condition = {"format": "pcm-condition/1", "measuredAtUtc": "2026-12-24T00:00:00Z", "checks": [],
                             "note": SECRETS["system"], "systemUuid": "x"}
        session.records = {"demo": {"status": "failed", "seconds": 2, "kernel": DMESG.splitlines(),
                                    "serial": "x", SECRETS["dimm"]: [SECRETS["asset"]]}}
        session.kinds = {"demo": None}
        _, text, document = self.made(session)
        squeezed = collector.normalize(text)
        for name, secret in {**SECRETS, "wwn": WWN}.items():
            marker = collector.normalize(secret)
            for spelled in (marker, marker[::-1]):
                with self.subTest(name, spelled=spelled):
                    self.assertNotIn(spelled, squeezed)
        self.assertIn(redact.HIDDEN, text)
        for kept in MODELS + ERRORS:
            self.assertIn(kept, text)
        self.assertEqual(document["format"], "pcm-analysis/1")
        self.assertEqual(document["checkup"]["checks"]["demo"]["status"], "failed")
        self.assertEqual(document["condition"]["format"], "pcm-condition/1")

    def test_the_parts(self):
        _, text, document = self.made()
        nvme, ata, emmc, raid = document["drives"]
        self.assertEqual(nvme["capacityBytes"], 1024000000)
        self.assertEqual(nvme["smartctl"]["model_name"], "FAKEDISK PRO 1TB")
        self.assertNotIn("vendor_note", nvme["smartctl"])
        self.assertEqual(nvme["smartLog"], {"temperature": 310, "percent_used": 4, "media_errors": 2})
        self.assertEqual(nvme["errorLog"], [{"error_count": 3, "status_field": 641, "lba": 77}])
        self.assertEqual(nvme["idController"], {"mn": "FAKEDISK PRO 1TB", "fr": "1B2QEXP7", "wctemp": 355})
        self.assertEqual(ata["smartctlExitStatus"], 64)
        self.assertEqual(emmc["lifeTime"], "0x01 0x02")
        self.assertEqual(raid, {"index": 3, "kind": "raid"})
        self.assertEqual(document["dmi"]["memoryModule"], [{"Size": "8 GB", "Part Number": "Fictional 8GB DDR4"}])
        self.assertEqual(document["cpuinfo"], {"model name": "Fictional CPU 3000", "flags": "fpu vme"})
        self.assertEqual(document["meminfo"]["MemTotal"], "8000000 kB")
        self.assertEqual(document["sensors"]["hwmon"]["hwmon0"], {"name": "coretemp", "temp1_input": 45000})
        self.assertEqual(document["powerSupplies"],
                         [{"type": "Battery", "model_name": "Cell 3", "energy_full": "40000000"}])
        self.assertEqual(document["kernelCommandLine"],
                         f"BOOT_IMAGE=/live/vmlinuz boot=live live-media={redact.HIDDEN} nopersistence quiet "
                         f"loglevel=3 secretword={redact.HIDDEN} {redact.HIDDEN}")
        self.assertEqual(document["versions"]["nvme"], "nvme version 2.13")
        self.assertIn({"name": "condition", "reason": "notMeasured"}, document["notCollected"])
        self.assertIn({"name": "drive3", "reason": "notReadable"}, document["notCollected"])

    def test_only_reading_commands_with_fixed_arguments(self):
        self.made()
        self.assertEqual(self.pc.called, [
            ["smartctl", "-x", "-j", "/dev/nvme0n1"],
            ["nvme", "smart-log", "-o", "json", "/dev/nvme0n1"],
            ["nvme", "error-log", "-o", "json", "/dev/nvme0n1"],
            ["nvme", "id-ctrl", "-o", "json", "/dev/nvme0n1"],
            ["smartctl", "-x", "-j", "-d", "sat", "/dev/sda"],
            ["dmesg", "--level=emerg,alert,crit,err,warn"], ["dmidecode"], ["lspci", "-nn"],
            ["nvme", "version"], ["dmidecode", "--version"], ["lspci", "--version"]])

    def test_missing_tools_and_broken_output(self):
        self.pc.broken = {"lspci": "gone", "dmesg": "denied", "lspci --version": "gone"}
        with patch.dict(OUTPUT, {"dmidecode": "nonsense", "smart-log": "{broken", "error-log": "[1]"}):
            _, _, document = self.made()
        missed = {m["name"]: m["reason"] for m in document["notCollected"]}
        self.assertEqual((missed["pci"], missed["kernelMessages"], missed["drive0.smartLog"],
                          missed["drive0.errorLog"], missed["dmi"]),
                         ("noTool", "denied", "badOutput", "badOutput", "error"))
        self.assertIsNone(document["pci"])
        self.assertIsNone(document["kernelMessages"])
        self.assertIn("smartctl", document["drives"][0])

    def test_a_drive_that_hangs_is_asked_once(self):
        self.pc.broken = {"smartctl": "timeout"}
        _, _, document = self.made()
        self.assertFalse([a for a in self.pc.called if a[0] == "nvme" and a[1] != "version"])
        missed = {m["name"]: m["reason"] for m in document["notCollected"]}
        self.assertEqual((missed["drive0.smartctl"], missed["drive0.idController"], missed["drive1.smartctl"]),
                         ("timeout", "skippedAfterTimeout", "timeout"))
        self.assertIsNotNone(document["kernelMessages"])

    def test_cancel_runs_no_command(self):
        document = analysis.collect(self.pc.session(), lambda: True)
        self.assertEqual(self.pc.called, [])
        self.assertIn({"name": "kernelMessages", "reason": "cancelled"}, document["notCollected"])


class Size(Base):
    def test_small_enough_and_says_what_went(self):
        session = self.pc.session()
        session.records = {"long": {"status": "passed", "samples": [
            {"second": i, "celsius": 40, "note": "x" * 100} for i in range(20000)]}}
        data, _, document = self.made(session)
        self.assertLessEqual(len(data), analysis.LIMIT)
        samples = document["checkup"]["checks"]["long"]["samples"]
        self.assertEqual((samples[0]["second"], samples[-1]["second"]), (0, 19999))
        left = {o["at"]: o["entries"] for o in document["omitted"]}
        self.assertEqual(left["checkup.checks.long.samples"], 20000 - len(samples))

    def test_a_part_that_cannot_be_shortened_goes_whole(self):
        document = {"checkup": {"text": "x" * 5000}, "drives": [], "notCollected": []}
        data = analysis.fit(document, len(analysis.HEADER.encode()) + 300)
        self.assertIsNone(document["checkup"])
        self.assertIn(b'"rule": "tooLarge"', data)


@unittest.skipIf(os.name == "nt", "sysfs names have colons")
class Listing(unittest.TestCase):
    def test_drives_are_listed_without_asking_them(self):
        pc = FakePc()
        self.addCleanup(pc.folder.cleanup)
        target = pc.root / "sys/devices/pci0000:00/0000:00:17.0/ata1/host0/target0:0:0/0:0:0:0/block/sda"
        target.mkdir(parents=True)
        (target / "removable").write_text("0")
        (pc.root / "sys/class/block/sda").symlink_to(target)
        analysis.collect(pc.session())
        self.assertEqual([a for a in pc.called if "/dev/sda" in a], [["smartctl", "-x", "-j", "-d", "sat", "/dev/sda"]])


class Screens(Base):
    def setUp(self):
        super().setUp()
        self.files = {}

        def keep(payload, name, identity, step=None, overwrite=False):
            self.files[name] = payload

        def measure(session, progress=None):
            session.condition = session.collected
        for target in (patch.object(sessions.Session, "measure", measure),
                       patch.object(sessions.medium, "save_payload", keep),
                       patch.object(sessions.medium, "save", lambda *a, **k: None)):
            target.start()
            self.addCleanup(target.stop)

    def open(self, size=(1366, 768), language="ja", identity=("8:1", "sda")):
        found = modules.load(("analysis",))
        app, session, home = test_app.make(found, size, identity)
        app.words.language = language
        session.root, session.command, session.outputs = self.pc.root, self.pc.command, analysis.OUTPUTS
        app.open(analysis.page(app, session))
        app.draw()
        return app, session

    def choose(self, app, name):
        widget = next(w for w, box in app.hits if w.id == name)
        widget.action()
        test_app.settle(app)
        app.draw()

    def test_read_and_save(self):
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                with self.subTest(size=size, language=language):
                    app, session = self.open(size, language)
                    page = app.page
                    self.pc.called.clear()
                    self.assertEqual(self.pc.called, [])
                    self.choose(app, "read")
                    self.assertIsNotNone(session.condition)
                    self.assertIn("=== AI へのお願い ===", page.lines)
                    # Paging shows every line: nothing is below the edge, where the page keys could not reach.
                    seen = []
                    while True:
                        self.assertEqual(app.most, 0)
                        seen += page.lines[page.at:page.at + page.per_screen()]
                        if not next(b for b in page.buttons() if b.id == "next").enabled:
                            break
                        test_app.press(app, "pagedown")
                    self.assertEqual(seen, page.lines)
                    page.at = 0
                    app.draw()
                    test_app.press(app, "pagedown")
                    self.assertEqual(page.at, page.per_screen())
                    test_app.press(app, "pageup")
                    self.assertEqual(page.at, 0)
                    for widget, box in app.hits:
                        if box:
                            self.assertTrue(0 <= box[0] and box[2] <= size[0] and box[3] <= size[1], widget.id)
                    self.assertEqual(self.files, {})
        self.choose(app, "save")
        self.assertEqual(app.page.note[0], "analysis.saved")
        payload = next(v for k, v in self.files.items() if k.startswith("pcm-analysis-") and k.endswith(".txt"))
        self.assertIn(b"pcm-analysis/1", payload)
        self.assertEqual(app.most, 0)

    def test_no_usb_drive_and_a_failed_save(self):
        app, session = self.open(identity=None)
        self.assertFalse(next(b for b in app.page.buttons() if b.id == "save").enabled)
        for gone, words in ((False, "home.saveFailed"), (True, "home.usbGone")):
            app, session = self.open()
            with patch.object(sessions.medium, "save_payload", side_effect=OSError("SECRET")), \
                    patch.object(pages, "usb_gone", return_value=gone):
                self.choose(app, "save")
            self.assertEqual(app.page.note, (words, "danger"))


if __name__ == "__main__":
    unittest.main()
