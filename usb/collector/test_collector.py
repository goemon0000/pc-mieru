import datetime as dt
import io
import json
from pathlib import Path
import sys
import tempfile
import time
import types
import unittest
from unittest.mock import patch

import collector
from collector import Collector, Unavailable, parse_nvme_log, nvme_health, ata_health, serialize, summary, HEALTH_FIELDS, HEALTH_LABELS, readable_bytes
from main import mounted_medium, save

FIXTURES = Path(__file__).resolve().parents[2] / "tests/Shared/condition"
SERIAL = "ZX-SERIAL-982564"
UUID = "6a54f8e3-d720-40f4-ac3f-5c1e23a4b781"
MAC = "ae:1a:23:9f:bc:07"
HOST = "distinct-host-7742"
TAG = "asset-tag-66031"
MARKERS = (SERIAL, UUID, MAC, HOST, TAG)
DMI = f"""Handle 0x0000, DMI type 0, 24 bytes
BIOS Information
\tVersion: F10
\tRelease Date: 07/01/2021
Handle 0x0001, DMI type 1, 27 bytes
System Information
\tManufacturer: Example
\tProduct Name: Example {SERIAL}
\tSerial Number: {SERIAL}
\tUUID: {UUID}
Handle 0x0002, DMI type 2, 15 bytes
Base Board Information
\tManufacturer: Example Board
\tProduct Name: Board {TAG}
\tAsset Tag: {TAG}
Handle 0x0003, DMI type 3, 22 bytes
Chassis Information
\tType: Desktop
\tSerial Number: {SERIAL}
Handle 0x0010, DMI type 16, 23 bytes
Physical Memory Array
\tUse: System Memory
\tNumber Of Devices: 2
Handle 0x0011, DMI type 17, 40 bytes
Memory Device
\tSize: 8 GB
\tLocator: DIMM A
\tType: DDR5
\tConfigured Memory Speed: 5600 MT/s
\tManufacturer: Example
\tPart Number: Memory {UUID}
\tSerial Number: {SERIAL}
Handle 0x0012, DMI type 17, 40 bytes
Memory Device
\tSize: 8 GB
\tLocator: DIMM B
\tType: DDR5
\tConfigured Memory Speed: 5600 MT/s
\tManufacturer: Example
\tPart Number: EXM8G56
"""
ATA = {"temperature": {"current": 34}, "power_on_time": {"hours": 28110},
       "power_cycle_count": 2050, "smart_status": {"passed": True},
       "serial_number": SERIAL, "asset_tag": TAG, "uuid": UUID, "hostname": HOST, "mac_address": MAC,
       "ata_smart_attributes": {"table": [{"id": k, "raw": {"value": n}}
                                           for k, n in [(5, 8), (197, 0), (198, 0), (199, 3)]]}}


def nvme_raw(counter=4321, percent=3, warning=0):
    raw = bytearray(512)
    raw[0] = warning
    raw[1:3] = (311).to_bytes(2, "little")
    raw[3:6] = bytes((100, 10, percent))
    for offset, n in [(32, counter), (48, counter), (112, 1234), (128, 4321),
                      (144, 12), (160, 0)]:
        raw[offset:offset+16] = n.to_bytes(16, "little")
    return bytes(raw)


class Synthetic(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.dmi = DMI
        self.raw = nvme_raw()
        for path in ("sys/class/block", "sys/class/net", "sys/class/power_supply",
                     "sys/class/drm", "sys/class/hwmon", "sys/bus/pci/devices"):
            (self.root / path).mkdir(parents=True)
        self.put("proc/sys/kernel/hostname", HOST)
        self.put("proc/cpuinfo", f"model name : Example CPU {MAC}\nSerial : {SERIAL}\n")
        for i in range(2):
            base = f"sys/devices/system/cpu/cpu{i}"
            self.put(base + "/topology/physical_package_id", 0)
            self.put(base + "/topology/core_id", 0)
            self.put(base + "/cpufreq/cpuinfo_max_freq", 4600000)
        self.drive("nvme0n1", "nvme/nvme0/nvme0n1", f"Example NVMe {HOST}")
        self.drive("sda", "ata1/host0/target0:0:0/0:0:0:0/block/sda", "Example HDD")
        self.drive("sdb", "ata2/host1/target1:0:0/1:0:0:0/block/sdb", "Example SSD")
        self.drive("sdc", "usb1/1-1/host2/block/sdc", "USB stick")
        self.drive("vda", "virtio0/block/vda", "Virtual")
        self.drive("sdd", "ata3/host3/block/sdd", "Boot disk")
        net = self.root / "sys/devices/pci0000:00/net/eth0"
        net.mkdir(parents=True)
        (net / "device").mkdir()
        (net / "address").write_text(MAC)
        (self.root / "sys/class/net/eth0").symlink_to(net)
        gpu = "sys/bus/pci/devices/0000:00:02.0"
        self.put(gpu + "/class", "0x030000")
        self.put(gpu + "/vendor", "0x1234")
        self.put(gpu + "/device", "0xabcd")
        self.put("usr/share/misc/pci.ids", "1234  Example\n\tabcd  GPU\n")
        self.put("sys/class/hwmon/hwmon0/name", "coretemp")
        self.put("sys/class/hwmon/hwmon0/temp1_input", 41500)
        self.put("sys/class/drm/card0-eDP-1/status", "connected")
        self.put("sys/class/drm/card0-eDP-1/modes", "1920x1200")
        edid = bytearray(128)
        edid[:8] = b"\x00\xff\xff\xff\xff\xff\xff\x00"
        edid[21:23] = bytes((30, 19))
        edid[54:54+len(SERIAL)] = SERIAL.encode()
        edid[127] = -sum(edid[:127]) % 256
        (self.root / "sys/class/drm/card0-eDP-1/edid").write_bytes(edid)

    def put(self, path, data):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(str(data))

    def drive(self, name, location, model):
        target = "sys/devices/pci0000:00/0000:00:01.0/" + location
        for key, data in {"device/model": model, "device/serial": SERIAL,
                          "device/firmware_rev": "EX2.1", "device/rev": "0001",
                          "queue/rotational": int(name == "sda"), "size": 1000,
                          "removable": 0}.items():
            self.put(target + "/" + key, data)
        (self.root / "sys/class/block" / name).symlink_to(self.root / target)

    def command(self, args, accepted=lambda code: code == 0, binary=False):
        if args == ["dmidecode"]:
            return self.dmi
        if args[0] == "nvme":
            self.assertTrue(binary)
            self.assertEqual(args, ["nvme", "smart-log", "--raw-binary", "/dev/nvme0n1"])
            return self.raw
        self.assertEqual(args[:-1], ["smartctl", "-a", "-j", "-d", "sat"])
        if args[-1] == "/dev/sda":
            self.assertTrue(accepted(8))
            self.assertFalse(accepted(2))
            return json.dumps(ATA)
        if args[-1] == "/dev/sdb":
            raise Unavailable("timeout")
        self.fail("unexpected command")

    def collect(self, now=None):
        return Collector(self.root, self.command, boot_disk="sdd").collect(
            now or dt.datetime(2026, 12, 22, tzinfo=dt.timezone.utc))

    def test_normal_nvme(self):
        drives = self.collect()["storage"]["value"]
        self.assertEqual(len(drives), 4)
        h = drives[0]["health"]["value"]
        self.assertEqual(h["temperatureC"]["value"], 38)
        self.assertEqual(h["powerOnHours"]["value"], "4321")
        self.assertEqual(h["dataWrittenBytes"]["value"], str(4321*512000))

    def test_128_bit_counters(self):
        self.raw = nvme_raw(2**128-1)
        h = self.collect()["storage"]["value"][0]["health"]["value"]
        # Converted to bytes it no longer fits the counters of the form.
        self.assertEqual(h["dataReadBytes"], {"status": "error", "source": "nvme"})
        largest = (2**128-1) // 512000
        self.raw = nvme_raw(largest)
        h = self.collect()["storage"]["value"][0]["health"]["value"]
        self.assertEqual(h["dataReadBytes"]["value"], str(largest*512000))

    def test_percent_over_100(self):
        self.raw = nvme_raw(percent=104, warning=1)
        doc = self.collect()
        h = doc["storage"]["value"][0]["health"]["value"]
        self.assertEqual(h["percentageUsed"]["value"], 104)
        self.assertEqual(h["criticalWarning"]["value"], 1)
        self.assertIn("Device reported warning values", summary(doc))

    def test_ata_reallocated(self):
        h = self.collect()["storage"]["value"][1]["health"]["value"]
        self.assertEqual(h["reallocatedSectors"]["value"], "8")
        self.assertEqual(h["smartPassed"]["value"], True)
        self.assertEqual(h["dataWrittenBytes"]["status"], "unsupported")

    def test_timeout(self):
        self.assertEqual(self.collect()["storage"]["value"][2]["health"],
                         {"status": "timeout", "source": "ata"})

    def test_no_battery(self):
        h = self.collect()["battery"]["value"]
        self.assertFalse(h["present"]["value"])
        self.assertEqual(h["designMwh"]["status"], "unsupported")

    def add_battery(self, index, design, full):
        for k, v in {"type": "Battery", "present": 1, "energy_full_design": design,
                     "energy_full": full, "cycle_count": 20, "technology": "Li-ion",
                     "serial_number": SERIAL}.items():
            self.put(f"sys/class/power_supply/BAT{index}/{k}", v)

    def test_two_batteries(self):
        self.add_battery(0, 30_000_000, 25_000_000)
        self.add_battery(1, 20_000_000, 18_000_000)
        h = self.collect()["battery"]["value"]
        self.assertTrue(h["present"]["value"])
        self.assertEqual(h["designMwh"]["value"], 50000)
        self.assertEqual(h["fullMwh"]["value"], 43000)
        self.assertEqual(h["cycleCount"]["status"], "unsupported")

    def test_portable_pc_without_a_visible_battery_is_not_called_batteryless(self):
        # Surface and Snapdragon notebooks need a driver this USB may not have.
        for chassis in ("Notebook", "Laptop", "Convertible", "Detachable", "Tablet", "Other", "Unknown"):
            with self.subTest(chassis):
                self.dmi = DMI.replace("Type: Desktop", "Type: " + chassis)
                doc = self.collect()
                self.assertEqual(doc["battery"]["value"]["present"], {"status": "unsupported", "source": "sysfs"})
                self.assertNotIn("Battery: none", summary(doc))
                self.assertIn("Battery: ", summary(doc))

    def test_battery_absence_needs_a_readable_chassis(self):
        self.dmi = "invalid"
        self.assertEqual(self.collect()["battery"]["value"]["present"]["status"], "unsupported")

    def test_desktop_without_battery_says_none(self):
        self.assertIn("Battery: none", summary(self.collect()).splitlines())

    def test_zero_cycle_count_means_not_reported(self):
        self.add_battery(0, 30_000_000, 25_000_000)
        self.put("sys/class/power_supply/BAT0/cycle_count", 0)
        self.assertEqual(self.collect()["battery"]["value"]["cycleCount"], {"status": "unsupported", "source": "sysfs"})

    def test_memory_type_that_the_firmware_does_not_say_is_not_other(self):
        for raw, expected in (("Unknown", None), ("<OUT OF SPEC>", None), ("Other", "other"),
                              ("LPDDR3", "other"), ("DDR3", "ddr3")):
            with self.subTest(raw):
                self.dmi = DMI.replace("Type: DDR5", "Type: " + raw)
                kind = self.collect()["memory"]["modules"]["value"][0]["type"]
                self.assertEqual((kind["status"], kind.get("value")), ("ok" if expected else "unsupported", expected))

    def test_zero_capacity_means_not_reported(self):
        self.add_battery(0, 0, 0)
        for others in (0, 1):
            with self.subTest(others):
                if others:
                    self.add_battery(1, 20_000_000, 18_000_000)
                h = self.collect()["battery"]["value"]
                self.assertTrue(h["present"]["value"])
                self.assertEqual(h["designMwh"]["status"], "unsupported")
                self.assertEqual(h["fullMwh"]["status"], "unsupported")

    def test_chassis_names(self):
        for raw, expected in (("Convertible", "notebook"), ("Detachable", "notebook"), ("Tablet", "tablet"),
                              ("Low Profile Desktop", "desktop"), ("Space-saving", "desktop"),
                              ("Stick PC", "mini"), ("Main Server Chassis", "server"), ("Docking Station", "other")):
            with self.subTest(raw):
                self.dmi = DMI.replace("Type: Desktop", "Type: " + raw)
                self.assertEqual(self.collect()["system"]["chassis"]["value"], expected)

    def test_broken_dmidecode(self):
        self.dmi = "invalid " + SERIAL
        d = self.collect()
        self.assertEqual(d["system"]["product"]["status"], "error")
        self.assertEqual(d["memory"]["modules"]["status"], "error")
        self.assertEqual(d["storage"]["status"], "ok")

    def test_wrong_clock(self):
        doc = self.collect(dt.datetime(2021, 1, 1, tzinfo=dt.timezone.utc))
        self.assertFalse(doc["clockTrusted"])
        self.assertIn("Clock (PC clock, time zone unknown): 2021-01-01 00:00:00", summary(doc))

    def test_recent_clock_is_also_untrusted(self):
        self.put("sys/class/rtc/rtc0/date", "2026-12-22")
        doc = self.collect()
        self.assertFalse(doc["clockTrusted"])
        self.assertEqual(doc["measuredAtUtc"], "2026-12-22T00:00:00Z")
        self.assertIn("Clock (PC clock, time zone unknown): 2026-12-22 00:00:00", summary(doc).splitlines())
        self.assertNotIn("2026-12-22T00:00:00Z", summary(doc))

    def test_producer_version_from_release_file(self):
        self.assertEqual(self.collect()["producer"]["version"],
                         Path(__file__).with_name("VERSION").read_text().strip())
        self.put("VERSION", "9.8.7\n")
        with patch("collector.__file__", str(self.root / "collector.py")):
            self.assertEqual(self.collect()["producer"]["version"], "9.8.7")

    def test_placeholder_and_real_serial_echoes(self):
        real = "XZ78K2QL"
        self.dmi = DMI.replace(f"Product Name: Example {SERIAL}", "Product Name: Example XZ78-K2QL")
        self.dmi = self.dmi.replace(f"Serial Number: {SERIAL}", f"Serial Number: {real}", 1)
        self.dmi = self.dmi.replace(f"Product Name: Board {TAG}", "Product Name: Board 1")
        self.dmi = self.dmi.replace(f"Asset Tag: {TAG}", "Asset Tag: 1")
        self.dmi = self.dmi.replace(f"Part Number: Memory {UUID}\n\tSerial Number: {SERIAL}",
                                    "Part Number: RAM 101\n\tSerial Number: 0")
        doc = self.collect()
        self.assertEqual(doc["system"]["product"]["status"], "notCollected")
        self.assertEqual(doc["system"]["boardProduct"]["value"], "Board 1")
        self.assertEqual(doc["system"]["biosVersion"]["value"], "F10")
        self.assertEqual(doc["memory"]["modules"]["value"][0]["partNumber"]["value"], "RAM 101")
        self.assertEqual(doc["storage"]["value"][0]["firmware"]["value"], "EX2.1")
        self.assertNotIn(real, serialize(doc).decode())
        self.assertNotIn("XZ78-K2QL", serialize(doc).decode() + summary(doc))

    def test_short_markers_match_whole_words_only(self):
        collector = Collector(self.root, self.command)
        collector.remember(["0", "1", "00000000", "A-A-A", "AB12", "ZX-789", "123456789"])
        for text in ("F10", "Board 1", "00000000", "AAA", "AB123", "XAB12"):
            self.assertEqual(collector.text(text), text)
        for text in ("ab-12", "Example AB12", "Example AB-12 Board", "x_ab12", "Example zx789 Board", "Model 123456789"):
            with self.subTest(text=text), self.assertRaises(Unavailable):
                collector.text(text)

    def test_paths_are_withheld(self):
        collector = Collector(self.root, self.command)
        for text in (r"C:\Users\alice\PC01", "D:/work/alice", r"Board \\alice-pc\share", "/home/alice/PC01", "x /Users/alice/y"):
            with self.subTest(text=text), self.assertRaises(Unavailable) as caught:
                collector.text(text)
            self.assertEqual(caught.exception.status, "notCollected")
        with self.assertRaises(Unavailable):
            collector.text("Board seller@example.com")
        for text in ("i7-4770@3.40GHz", "PRIME B650M-A/CSM", "Intel(R) Wi-Fi 6/6E", "Rev: 1.0", "HP 255 G8 Notebook PC / 8A2F"):
            self.assertEqual(collector.text(text), text)

    def test_texts_the_importer_refuses_are_an_error_here(self):
        collector = Collector(self.root, self.command)
        for text in ("A\u2028B", "A\u2029B", "A\ufffdB", "A\u200fB", "\U0001f4bb" * 65, "A" * 129):
            with self.subTest(text=ascii(text)[:20]), self.assertRaises(ValueError):
                collector.text(text)
        for text in ("\U0001f4bb" * 64, "A" * 128):
            self.assertEqual(collector.text(text), text)

    def test_drive_that_appears_while_listing_is_not_lost(self):
        for entry in (self.root / "sys/class/block").iterdir():
            entry.unlink()
        original, looks = Collector.unread_storage, []
        def late(collector):
            if not looks:
                self.drive("sdq", "host6/target6:0:0/block/sdq", "Late drive")
            looks.append(1)
            return original(collector)
        with patch.object(Collector, "unread_storage", late):
            doc = self.collect()
        self.assertEqual([d["model"].get("value") for d in doc["storage"]["value"]], ["Late drive"])
        self.assertEqual(len(looks), 2)

    def test_drive_list_that_never_settles_is_an_error(self):
        original, looks = Collector.unread_storage, []
        def moving(collector):
            looks.append(1)
            self.put(f"sys/class/nvme/nvme{20 + len(looks)}/transport", "tcp")
            return original(collector)
        with patch.object(Collector, "unread_storage", moving):
            doc = self.collect()
        self.assertEqual(doc["storage"], {"status": "error", "source": "sysfs"})
        self.assertNotIn("none found", summary(doc))

    def test_zero_size_is_not_a_capacity(self):
        self.drive("sdr", "host7/target7:0:0/block/sdr", "Broken disk")
        self.put("sys/class/block/sdr/size", 0)
        doc = self.collect()
        row = next(d for d in doc["storage"]["value"] if d["model"].get("value") == "Broken disk")
        self.assertEqual(row["capacityBytes"], {"status": "error", "source": "sysfs"})
        self.assertIn("Broken disk, not measured (error)", summary(doc))

    def test_unsupported_internal_disks(self):
        self.drive("sde", "host4/end_device-4:0/target4:0:0/block/sde", "SAS disk")
        self.drive("sdf", "host5/target5:0:0/block/sdf", f"RAID {SERIAL}")
        self.drive("xvda", "xen/block/xvda", "Other disk")
        (self.root / "sys/class/block/sdf/size").unlink()
        result = self.collect()
        drives = result["storage"]["value"]
        others = [drive for drive in drives if drive["bus"]["value"] == "other"]
        self.assertEqual(len(others), 4)
        self.assertEqual([drive["model"].get("value") for drive in others],
                         ["SAS disk", None, "Virtual", "Other disk"])
        self.assertEqual(others[1]["model"]["status"], "notCollected")
        self.assertEqual(others[1]["capacityBytes"]["status"], "unsupported")
        for drive in others:
            self.assertEqual(drive["health"], {"status": "unsupported", "source": "sysfs"})
        self.assertEqual(others[0]["capacityBytes"]["value"], 512000)
        self.assertEqual([drive["index"] for drive in drives], list(range(len(drives))))
        self.assert_no_leak(result)

    def test_excluded_block_devices(self):
        for name in ("dm-0", "loop0", "zram0", "ram0", "md0", "sr0", "fd0", "mmcblk0boot0"):
            self.drive(name, "block/" + name, "Excluded")
        self.drive("sdg", "host6/block/sdg", "Removable")
        self.put("sys/class/block/sdg/removable", 1)
        self.drive("sdh", "host7/block/sdh", "Partition")
        self.put("sys/class/block/sdh/partition", 1)
        self.drive("sdi", "host8/session1/target8:0:0/block/sdi", "Network")
        (self.root / "sys/class/block/sdj").symlink_to(self.root / "sys/devices/virtual/block/sdj")
        self.assertEqual(len(self.collect()["storage"]["value"]), 4)

    def test_sd_card_in_a_pci_reader_is_not_an_internal_drive(self):
        # These readers report removable=0, so only the card type tells.
        for index, kind in enumerate(("SD", "SDcombo", "MMC", None)):
            name = f"mmcblk{index}"
            self.drive(name, f"mmc_host/mmc{index}/mmc{index}:0001/block/{name}", "Unused")
            target = f"sys/class/block/{name}/device/"
            self.put(target + "name", f"Card {kind}")
            if kind:
                self.put(target + "type", kind)
        cards = [(drive["model"].get("value"), drive["bus"]["value"]) for drive in self.collect()["storage"]["value"]
                 if drive["bus"]["value"] == "emmc" or drive["model"].get("value") in ("Unused", "Card SD", "Card SDcombo")]
        # A card whose type cannot be read stays: a drive is not dropped on a guess.
        self.assertEqual(cards, [("Card MMC", "emmc"), ("Unused", "other")])

    def test_unknown_removability_keeps_row_without_smart(self):
        self.drive("sdg", "ata6/host6/block/sdg", "Unknown removability")
        (self.root / "sys/class/block/sdg/removable").unlink()
        drive = next(d for d in self.collect()["storage"]["value"]
                     if d["model"].get("value") == "Unknown removability")
        self.assertEqual(drive["bus"]["value"], "other")
        self.assertEqual(drive["health"]["status"], "unsupported")

    def test_hidden_nvme_remapping(self):
        self.put("sys/bus/pci/devices/0000:00:17.0/remapped_nvme", 2)
        self.put("sys/bus/pci/devices/0000:00:18.0/remapped_nvme", 1)
        self.put("sys/bus/pci/devices/0000:00:19.0/remapped_nvme", 0)
        doc = self.collect()
        drives = doc["storage"]["value"]
        self.assertEqual(len(drives), 7)
        for index in range(4, 7):
            self.assertEqual(drives[index], {
                "index": index, "bus": {"status": "ok", "source": "sysfs", "value": "raid"},
                **{key: {"status": "notCollected", "source": "sysfs"} for key in
                   ("model", "firmware", "mediaType", "capacityBytes", "health")},
            })
        self.assertEqual(summary(doc).splitlines().count("3 drive(s) hidden by the firmware RAID mode"), 1)
        self.assertEqual(doc["thermal"]["value"][-1]["celsius"],
                         {"status": "notCollected", "source": "sysfs"})

    def assert_hidden_rows(self, doc, *buses):
        rows = doc["storage"]["value"][4:]
        self.assertEqual([row["bus"].get("value") for row in rows], list(buses))
        for row in rows:
            for key in ("model", "firmware", "mediaType", "capacityBytes", "health"):
                self.assertEqual(row[key], {"status": "notCollected", "source": "sysfs"})
        line = f"{len(buses)} drive(s) or storage controller(s) found but not readable"
        self.assertEqual(summary(doc).splitlines().count(line), 1 if buses else 0)

    def controller(self, address, code, driver=True):
        base = f"sys/bus/pci/devices/{address}"
        self.put(base + "/class", code)
        if driver:
            (self.root / base / "driver").mkdir()

    def test_nvme_controller_without_namespace_is_a_row(self):
        # A failed SSD: the controller is there, its namespace is not.
        self.controller("0000:02:00.0", "0x010802")
        self.put("sys/bus/pci/devices/0000:02:00.0/nvme/nvme1/transport", "pcie")
        nvme = self.root / "sys/bus/pci/devices/0000:02:00.0/nvme/nvme1"
        (nvme / "device").symlink_to(self.root / "sys/bus/pci/devices/0000:02:00.0")
        (self.root / "sys/class/nvme").mkdir()
        (self.root / "sys/class/nvme/nvme1").symlink_to(nvme)
        self.assert_hidden_rows(self.collect(), "nvme")

    def test_nvme_controller_that_failed_to_start_is_a_row(self):
        for driver in (True, False):
            self.controller(f"0000:0{2 + driver}:00.0", "0x010802", driver)
        self.assert_hidden_rows(self.collect(), "nvme", "nvme")

    def test_storage_controller_without_driver_is_a_row(self):
        self.controller("0000:03:00.0", "0x010400", driver=False)
        self.assert_hidden_rows(self.collect(), None)

    def test_controllers_that_show_everything_add_no_row(self):
        self.controller("0000:00:17.0", "0x010601")
        # The controller of the drives in setUp, as the real bus links it.
        self.put("sys/devices/pci0000:00/0000:00:01.0/class", "0x010802")
        (self.root / "sys/bus/pci/devices/0000:00:01.0").symlink_to(
            self.root / "sys/devices/pci0000:00/0000:00:01.0")
        self.assert_hidden_rows(self.collect())

    def test_failed_nvme_alone_is_not_an_empty_pc(self):
        for entry in (self.root / "sys/class/block").iterdir():
            entry.unlink()
        self.controller("0000:02:00.0", "0x010802")
        self.assertNotIn("none found", summary(self.collect()))

    def test_sata_names_come_from_the_drive(self):
        with patch.dict(ATA, model_name="Example HDD with a name longer than SCSI", firmware_version="FW123456"):
            drives = self.collect()["storage"]["value"]
        self.assertEqual(drives[1]["model"]["value"], "Example HDD with a name longer than SCSI")
        self.assertEqual(drives[1]["firmware"]["value"], "FW123456")
        # No answer from this one: what Linux knows.
        self.assertEqual(drives[2]["model"]["value"], "Example SSD")

    def test_sata_name_with_serial_is_withheld(self):
        with patch.dict(ATA, model_name="Drive " + SERIAL):
            doc = self.collect()
        self.assertEqual(doc["storage"]["value"][1]["model"]["status"], "notCollected")
        self.assert_no_leak(doc)

    def test_serial_known_only_from_vpd_is_withheld(self):
        secret = "ONLYVPD77123"
        self.drive("sdx", "ata9/host9/block/sdx", "Disk " + secret)
        self.put("sys/class/block/sdx/device/serial", "")
        (self.root / "sys/class/block/sdx/removable").unlink()
        (self.root / "sys/class/block/sdx/device/vpd_pg80").write_bytes(
            b"\x00\x80\x00\x14        " + secret.encode())
        doc = self.collect()
        self.assertEqual(len(doc["storage"]["value"]), 5)
        self.assertNotIn(secret, serialize(doc).decode() + summary(doc))

    def test_identification_pages_do_not_hide_the_model(self):
        # Page 83 of a SATA drive repeats the model before the serial number.
        model, serial = "Samsung SSD 870 EVO 1TB", "S5Y1NJ0R123456"
        self.drive("sdb1x", "ata9/host9/block/sdb1x", model)
        (self.root / "sys/class/block/sdb1x/removable").unlink()
        device = self.root / "sys/class/block/sdb1x/device"
        (device / "vpd_pg80").write_bytes(b"\x00\x80\x00\x14" + serial.rjust(20).encode())
        (device / "vpd_pg83").write_bytes(b"\x00\x83\x00\x48\x02\x01\x00\x44ATA     "
                                          + model.ljust(40).encode() + serial.rjust(20).encode())
        models = [d["model"].get("value") for d in self.collect()["storage"]["value"]]
        self.assertIn(model, models)

    def test_unknown_connector_is_not_called_external(self):
        (self.root / "sys/class/drm/card0-eDP-1").rename(self.root / "sys/class/drm/card0-Unknown-1")
        self.assertEqual(self.collect()["displays"]["value"][0]["internal"],
                         {"status": "unsupported", "source": "sysfs"})

    def test_connector_that_cannot_tell_is_not_no_display(self):
        self.put("sys/class/drm/card0-VGA-1/status", "unknown")
        self.assertEqual(len(self.collect()["displays"]["value"]), 1)
        self.put("sys/class/drm/card0-eDP-1/status", "disconnected")
        self.assertEqual(self.collect()["displays"], {"status": "unsupported", "source": "sysfs"})
        self.put("sys/class/drm/card0-VGA-1/status", "disconnected")
        self.assertEqual(self.collect()["displays"]["value"], [])

    def test_battery_whose_presence_cannot_be_read(self):
        self.add_battery(0, 30_000_000, 25_000_000)
        self.add_battery(1, 20_000_000, 15_000_000)
        original = Collector.read
        for name in ("present", "scope"):
            self.put(f"sys/class/power_supply/BAT1/{name}", "1")
            def broken(collector, path, name=name):
                if path.endswith("BAT1/" + name):
                    raise OSError(5, "Input/output error")
                return original(collector, path)
            with self.subTest(name=name), patch.object(Collector, "read", broken):
                battery = self.collect()["battery"]["value"]
                self.assertEqual(battery["present"]["value"], True)
                for key in ("designMwh", "fullMwh", "cycleCount", "chemistry"):
                    self.assertEqual(battery[key], {"status": "error", "source": "sysfs"})
        def none_readable(collector, path):
            if path.endswith("/present"):
                raise OSError(5, "Input/output error")
            return original(collector, path)
        self.put("sys/class/power_supply/BAT0/present", "1")
        with patch.object(Collector, "read", none_readable):
            battery = self.collect()["battery"]["value"]
        self.assertEqual({v["status"] for v in battery.values()}, {"error"})

    def test_network_adapter_without_driver_is_a_row(self):
        before = self.collect()["network"]["value"]
        self.controller("0000:04:00.0", "0x028000", driver=False)
        self.controller("0000:05:00.0", "0x020000", driver=False)
        rows = self.collect()["network"]["value"]
        self.assertEqual(len(rows), len(before) + 2)
        self.assertEqual([row["kind"].get("value") for row in rows[len(before):]], [None, "ethernet"])

    def test_empty_storage(self):
        for entry in (self.root / "sys/class/block").iterdir():
            entry.unlink()
        doc = self.collect()
        self.assertEqual(doc["storage"], {"status": "ok", "source": "sysfs", "value": []})
        self.assertIn("Internal drives: none found", summary(doc).splitlines())

    def test_only_hidden_nvme_is_not_empty(self):
        for entry in (self.root / "sys/class/block").iterdir():
            entry.unlink()
        self.put("sys/bus/pci/devices/0000:00:17.0/remapped_nvme", 1)
        doc = self.collect()
        self.assertEqual(doc["storage"]["value"][0]["bus"]["value"], "raid")
        self.assertIn("1 drive(s) hidden by the firmware RAID mode", summary(doc))
        self.assertNotIn("none found", summary(doc))

    def assert_no_leak(self, doc):
        rendered = serialize(doc).decode() + summary(doc)
        for marker in MARKERS:
            self.assertNotIn(marker.casefold(), rendered.casefold())

    def test_privacy(self):
        self.add_battery(0, 1000, 1000)
        # Reserved NVMe log bytes must never be copied to the result.
        raw = bytearray(self.raw)
        secret = "|".join(MARKERS).encode()
        raw[320:320+len(secret)] = secret
        self.raw = bytes(raw)
        self.put("sys/class/power_supply/BAT0/technology", TAG)
        self.put("sys/class/dmi/id/product_uuid", UUID)
        self.put("sys/class/dmi/id/chassis_asset_tag", TAG)
        doc = self.collect()
        self.assert_no_leak(doc)
        self.assertEqual(doc["system"]["product"]["status"], "notCollected")
        self.assertEqual(doc["cpu"]["name"]["status"], "notCollected")
        self.assertEqual(doc["storage"]["value"][0]["model"]["status"], "notCollected")
        self.assertEqual(doc["memory"]["modules"]["value"][1]["partNumber"]["value"], "EXM8G56")

    def test_privacy_assertion_detects_mutation(self):
        # Disable pre-emission echo filtering. The very same test must go red.
        with patch.object(Collector, "text", lambda self, raw: raw):
            with self.assertRaises(AssertionError):
                self.test_privacy()

    def test_fixture_structure(self):
        def keys(actual, example, path=""):
            if isinstance(example, dict):
                self.assertIsInstance(actual, dict, path)
                # Value wrappers have only the two allowed shapes.
                if "status" in example:
                    self.assertEqual(set(actual), {"status", "source", "value"} if actual["status"] == "ok"
                                     else {"status", "source"}, path)
                    if "value" in actual and "value" in example:
                        keys(actual["value"], example["value"], path + ".value")
                else:
                    self.assertEqual(set(actual), set(example), path)
                    for k in actual:
                        keys(actual[k], example[k], path + "." + k)
            elif isinstance(example, list):
                self.assertIsInstance(actual, list, path)
                for i, item in enumerate(actual):
                    if example:
                        keys(item, example[min(i, len(example)-1)], path + "[]")
        self.add_battery(0, 30_000_000, 25_000_000)
        doc = self.collect()
        for fixture in FIXTURES.glob("*.json"):
            keys(doc, json.loads(fixture.read_text()))
        self.assertEqual(set(doc["storage"]["value"][0]["health"]["value"]),
                         set(json.loads((FIXTURES / "usb-desktop-warnings.json").read_text())
                             ["storage"]["value"][0]["health"]["value"]))

    def test_field_failure_is_local(self):
        data = dict(ATA, temperature={"current": 400})
        health = ata_health(data)["value"]
        self.assertEqual(health["temperatureC"]["status"], "error")
        self.assertEqual(health["reallocatedSectors"]["value"], "8")
        self.assertRaises(ValueError, parse_nvme_log, b"")
        self.assertEqual(nvme_health({"percent_used": -1})["value"]["percentageUsed"]["status"], "error")

    def test_medium_mount_record(self):
        sys = self.root / "sys"
        block = sys / "devices/pci0000:00/usb1/1-1/block/sdc/sdc1"
        block.mkdir(parents=True)
        (block / "partition").write_text("1")
        dev = sys / "dev/block"
        dev.mkdir(parents=True)
        (dev / "8:33").symlink_to(block)
        record = "31 20 8:33 / /run/live/medium ro,noatime - vfat /dev/sdc1 ro"
        self.assertEqual(mounted_medium(record, sys), ("8:33", "sdc", True))
        with self.assertRaises(ValueError):
            mounted_medium(record.replace("vfat", "ext4"), sys)
        with self.assertRaises(ValueError):
            mounted_medium(record + "\n" + record, sys)
        (dev / "8:33").unlink()
        (dev / "8:33").symlink_to(sys / "devices/pci0000:00/0000:00:01.0/ata1/host0/target0:0:0/0:0:0:0/block/sda")
        with self.assertRaises(ValueError):
            mounted_medium(record, sys)


class Saving(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.medium = self.root / "medium"
        self.parent = self.medium / "PCMieru"
        self.parent.mkdir(parents=True)
        self.directory = self.parent / "results"
        self.document = {"measuredAtUtc": "2026-12-22T01:02:03Z", "clockTrusted": False}
        self.device = ("8:33", "sdc")
        self.readonly = True
        self.remounts = []
        self.addCleanup(patch.stopall)
        patch("main.MEDIUM", self.medium).start()
        patch("main.live_medium", side_effect=lambda: (*self.device, self.readonly)).start()
        patch("main.run", side_effect=self.remount).start()

    def remount(self, args):
        self.assertEqual(args[:2], ["mount", "-o"])
        self.assertEqual(args[3], str(self.medium))
        self.assertIn(args[2], ("remount,rw", "remount,ro"))
        self.remounts.append(args[2])
        self.readonly = args[2] == "remount,ro"

    def test_create_missing_results_only_after_rw_remount(self):
        def remount(args):
            if args[2] == "remount,rw":
                self.assertFalse(self.directory.exists())
            self.remount(args)
        with patch("main.run", side_effect=remount):
            save(self.document, self.device)
        destination = self.directory / "pcm-condition-20261222-010203.json"
        self.assertEqual(destination.read_bytes(), serialize(self.document))
        self.assertEqual(list(self.directory.iterdir()), [destination])
        self.assertEqual(self.remounts, ["remount,rw", "remount,ro"])
        self.assertTrue(self.readonly)

    def test_results_symlink_refused(self):
        for target in (self.root / "outside", self.root / "missing"):
            with self.subTest(target=target):
                if target.name == "outside":
                    target.mkdir()
                self.directory.symlink_to(target, target_is_directory=True)
                with self.assertRaises(ValueError):
                    save(self.document, self.device)
                self.assertEqual(self.remounts, [])
                self.assertTrue(self.readonly)
                self.directory.unlink()
        self.assertEqual(list((self.root / "outside").iterdir()), [])

    def test_pcmieru_symlink_refused(self):
        self.parent.rmdir()
        target = self.root / "outside"
        target.mkdir()
        self.parent.symlink_to(target, target_is_directory=True)
        with self.assertRaises(ValueError):
            save(self.document, self.device)
        self.assertEqual(self.remounts, [])
        self.assertEqual(list(target.iterdir()), [])

    def test_check_directory_again_after_remount(self):
        target = self.root / "outside"
        target.mkdir()
        def remount(args):
            self.remount(args)
            if args[2] == "remount,rw":
                self.directory.symlink_to(target, target_is_directory=True)
        with patch("main.run", side_effect=remount), self.assertRaises(ValueError):
            save(self.document, self.device)
        self.assertEqual(self.remounts, ["remount,rw", "remount,ro"])
        self.assertTrue(self.readonly)
        self.assertEqual(list(target.iterdir()), [])

    def test_a_full_drive_is_refused_before_writing(self):
        room = types.SimpleNamespace(f_bavail=1, f_frsize=4096)
        with patch("main.os.statvfs", return_value=room), self.assertRaises(OSError):
            save(self.document, self.device)
        self.assertEqual(self.remounts, ["remount,rw", "remount,ro"])
        self.assertFalse(self.directory.exists())

    def test_save_to_existing_results_and_refuse_overwrite(self):
        self.directory.mkdir()
        readme = self.directory / "README.txt"
        readme.write_text("results")
        save(self.document, self.device)
        destination = self.directory / "pcm-condition-20261222-010203.json"
        self.assertEqual(readme.read_text(), "results")
        with self.assertRaises(FileExistsError):
            save(self.document, self.device)
        self.assertEqual(destination.read_bytes(), serialize(self.document))
        self.assertTrue(self.readonly)


class ScreenTest(unittest.TestCase):
    def fixture(self, name):
        root = Path(__file__).resolve().parents[2] / "tests/Shared/condition"
        return json.loads((root / (name + ".json")).read_text(encoding="utf-8"))

    def test_command_that_hangs_is_left_behind(self):
        code = "import signal, time; signal.signal(signal.SIGTERM, signal.SIG_IGN); time.sleep(30)"
        with patch.object(collector, "TIMEOUT", 0.5):
            start = time.monotonic()
            with self.assertRaises(Unavailable) as caught:
                collector.run([sys.executable, "-c", code])
        self.assertEqual(caught.exception.status, "timeout")
        self.assertLess(time.monotonic() - start, 5)

    def test_long_command_has_its_own_limit_and_can_be_cancelled(self):
        with patch.object(collector, "TIMEOUT", 0.2):
            self.assertEqual(collector.run([sys.executable, "-c", "import time; time.sleep(1.2); print('done')"],
                                           timeout=20).strip(), "done")
        start = time.monotonic()
        with self.assertRaises(Unavailable) as caught:
            collector.run([sys.executable, "-c", "import time; time.sleep(30)"], timeout=60,
                          cancelled=lambda: time.monotonic() - start > 0.3)
        self.assertEqual(caught.exception.status, "cancelled")
        self.assertLess(time.monotonic() - start, 5)

    def test_unkillable_command_is_not_waited_for(self):
        class Stuck:
            def __init__(self, *args, **kwargs):
                self.stdout, self.stderr = io.BytesIO(), io.BytesIO()
            def communicate(self, timeout=None):
                if timeout is None:
                    raise AssertionError("waited without a limit")
                raise collector.subprocess.TimeoutExpired("x", timeout)
            def kill(self):
                pass
            def wait(self, timeout=None):
                raise AssertionError("waited for a process that cannot die")
        with patch.object(collector.subprocess, "Popen", Stuck), patch.object(collector, "TIMEOUT", 0.2):
            with self.assertRaises(Unavailable) as caught:
                collector.run(["x"])
        self.assertEqual(caught.exception.status, "timeout")

    def test_every_health_field_has_a_label(self):
        self.assertEqual(set(HEALTH_FIELDS), set(HEALTH_LABELS))

    def test_only_readings_the_drive_kind_has_are_listed_as_missing(self):
        text = summary(self.fixture("usb-desktop-warnings"))
        self.assertIn("not measured: written, read", text)
        self.assertIn("reallocated sectors 8", text)
        self.assertIn("wear estimate 104%", text)
        self.assertNotIn("unsupported), ", text)
        self.assertEqual(text.count("Device reported warning values"), 2)
        self.assertIn("Battery: none", text)
        self.assertLess(max(map(len, text.splitlines())), 160)

    def test_sizes(self):
        self.assertEqual([readable_bytes("0"), readable_bytes(512110190592), readable_bytes(17179869184, True),
                          readable_bytes("340282366920938463463")],
                         ["0 B", "512.1 GB", "16 GB", "340282366920938463463 B"])

if __name__ == "__main__":
    unittest.main()
