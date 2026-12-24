import datetime as dt
import itertools
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import erase
import erase.run as runmod
import session as sessions
import ui

SECTORS = 8192  # 4 MiB
SIZE = SECTORS * 512
MIB = 1024 * 1024
SERIAL = "FAKE-SERIAL-9Z8Y"
NOW = dt.datetime(2026, 12, 24, tzinfo=dt.timezone.utc)
CONTENT = (bytes(range(1, 252)) * (SIZE // 251 + 1))[:SIZE]
NOISE = (bytes(range(250, 0, -3)) * (SIZE // 84 + 1))[:SIZE]


def identify(serial, supported, enabled, wwn):
    words = [0] * 256
    for start, text, length in ((10, serial, 20), (27, "Example Disk", 40)):
        raw = text.ljust(length).encode()
        words[start:start + length // 2] = [int.from_bytes(raw[i:i + 2], "big") for i in range(0, length, 2)]
    words[59], words[82], words[83], words[100] = supported["sanitize"], supported["82"], supported["83"], SECTORS
    words[108:112] = [0x5000, 1, 2, wwn]
    words[128] = 0x21 | (0x02 if enabled else 0) | supported["128"]
    words[89] = words[90] = 3
    words[217], words[48] = supported["rotation"], supported["48"]
    return "\n/dev/sda:\n" + "".join(" ".join(f"{w:04x}" for w in words[i:i + 8]) + "\n" for i in range(0, 256, 8))


class Job:
    def __init__(self, fake, finish, polls):
        self.fake, self.finish, self.polls, self.done = fake, finish, polls, None

    def poll(self):
        if self.polls:
            self.polls -= 1
            return None
        if self.done is None:
            self.done = self.finish()
        return self.done[0]

    def output(self):
        return self.done[1]


class Device:
    def __init__(self, fake, name, write):
        self.fake, self.name, self.write = fake, name, write

    def pread(self, offset, size):
        if self.fake.read_error is not None and offset >= self.fake.read_error:
            raise OSError("SECRET read")
        if self.fake.read_bad is not None and offset <= self.fake.read_bad < offset + size:
            raise OSError("SECRET read")
        return bytes(self.fake.data[offset:offset + size])

    def pwrite(self, offset, data):
        assert self.write
        start, end = self.fake.write_bad
        if offset >= self.fake.write_stops or offset < end and offset + len(data) > start:
            self.fake.on_write_error()
            raise self.fake.write_exception("SECRET write")
        self.fake.data[offset:offset + len(data)] = data
        return len(data)

    def flush(self):
        pass

    def close(self):
        pass


class Fake:
    """An executor that keeps one drive in memory. No program and no device is behind it."""

    def __init__(self):
        self.calls, self.data, self.read_only = [], bytearray(CONTENT), {}
        self.serial, self.wwn, self.enabled = SERIAL, 3, False
        self.ata = {"sanitize": 0xB000, "82": 0x0002, "83": 0x4400, "128": 0, "rotation": 1, "48": 0}
        self.missing, self.claimed = set(), False
        # How each way of erasing behaves: ok, lie (says it worked, changes nothing), fail, hang, mute.
        self.does = {}
        self.pending, self.status, self.action = 0, "never", 0
        self.read_error, self.write_stops, self.write_exception = None, SIZE, OSError
        self.disable_works, self.foreign = True, False  # foreign: the password is not this program's
        self.read_bad, self.write_bad, self.on_write_error = None, (0, 0), lambda: None
        self.on_settle = lambda: 0
        self.oacs, self.namespaces, self.protocols = 0x02, 1, None
        self.on_issue = lambda key: None

    def erased(self, key, value):
        behaviour = self.does.get(key, "ok")
        if behaviour == "ok":
            self.data[:] = value
        return behaviour

    def sanitize(self, key, value, action):
        self.on_issue(key)
        if self.does.get(key) == "reject":  # the drive turns the command down and its log stays as it was
            return 2, b""
        behaviour = self.erased(key, value)
        self.action, self.pending = action, 10 ** 9 if behaviour == "hang" else 2
        self.status = {"fail": "failed", "mute": "mute"}.get(behaviour, "success")
        return (2 if behaviour == "fail" else 0), b""

    def state(self):
        if self.status == "mute":
            return "mute"
        if self.pending:
            self.pending -= 1
            return "inProgress"
        return self.status

    def command(self, args, timeout=60, stderr=False):
        self.calls.append(" ".join(args))
        tool, joined = args[0], " ".join(args)
        if tool in self.missing:
            return 127, b""
        if tool == "blockdev":
            self.read_only[args[2]] = args[1] == "--setro"
            return 0, b""
        if tool == "udevadm":
            return self.on_settle(), b""
        if tool == "sg_raw":  # a Level 0 Discovery answer with no Locking feature
            return 0, struct.pack(">I", 44) + bytes(508)
        if args[1:2] == ["version"] or args[1] in ("-V", "--version"):
            return 0, f"{tool} version 0.0\n".encode()
        if tool == "hdparm":
            if "--Istdout" in args:
                return 0, identify(self.serial, self.ata, self.enabled, self.wwn).encode()
            if "--sanitize-status" in args:
                state = self.state()
                if state == "mute":
                    return 1, b""
                if state == "failed":  # as hdparm 9.65: said on stderr only, with a failing exit code
                    said = b"Drive in SD3 Sanitize Operation Failed state\n" if stderr else b""
                    return 5, b"Issuing SANITIZE_STATUS command\n" + said
                sd = "2" if state == "inProgress" else "0"
                done = "Last Sanitize Operation Completed Without Error" if state == "success" else ""
                return 0, f"State:    SD{sd}\n{done}\n".encode()
            if "--sanitize-block-erase" in args:
                return self.sanitize("block", bytes(SIZE), 2)
            if "--sanitize-crypto-scramble" in args:
                return self.sanitize("crypto", NOISE, 4)
            if "--sanitize-overwrite" in args:
                return self.sanitize("sanitize-overwrite", bytes(SIZE), 3)
            if "--security-set-pass" in args:
                if self.does.get("set-pass") == "fail":
                    return 5, b""
                self.enabled = True
                return 0, b""
            if "--security-unlock" in args:
                if self.foreign or self.ata["128"] & 0x08:
                    return 5, b""
                self.ata["128"] &= ~0x04
                return 0, b""
            if "--security-disable" in args:  # a locked or frozen drive aborts it
                works = self.disable_works and not self.foreign and not self.ata["128"] & 0x0C
                if works:
                    self.enabled = False
                return (0 if works else 5), b""
        if tool == "nvme":
            if args[1] == "id-ctrl":
                data = bytearray(4096)
                data[4:24], data[24:64] = self.serial.encode().ljust(20), b"Example NVMe".ljust(40)
                data[256], data[328], data[516] = self.oacs, 0x03, self.namespaces
                return 0, bytes(data)
            if args[1] == "list-ns":
                return 0, b"[   0]:0x1\n"
            if args[1] == "security-recv":
                if self.protocols is None:
                    return 1, b""
                if "--secp=0" in args:
                    listed = bytes(6) + len(self.protocols).to_bytes(2, "big") + bytes(self.protocols)
                    return 0, b"NVME Security Receive Command Success\n" + listed.ljust(512, b"\0")
                return 0, struct.pack(">I", 44) + bytes(2044)
            if args[1] == "id-ns":
                return 0, bytes(4096)
            if args[1] == "sanitize-log":
                state = self.state()
                if state == "mute":
                    return 1, b""
                sstat = {"never": 0, "success": 1, "inProgress": 2, "failed": 3}[state]
                return 0, struct.pack("<HHI", 0, sstat, self.action) + bytes(504)
            if args[1] == "sanitize":
                action = int(args[-1])
                key, value = ("block", bytes(SIZE)) if action == 2 else ("crypto", NOISE)
                if self.does.get(key) == "stale":  # an older success of another action stays in the log
                    self.status, self.action = "success", 1
                    return 0, b""
                return self.sanitize(key, value, action)
        if tool == "mmc":
            return 0, b"[SEC_FEATURE_SUPPORT: 0x55]\n"
        raise AssertionError("unexpected command " + joined)

    def start(self, args):
        self.calls.append(" ".join(args))
        if args[0] == "nvme":
            key, good = "format", b"Success formatting namespace:ffffffff\n"
        elif args[0] == "mmc":
            key, good = "mmc-" + args[1], b""
        else:
            key, good = "secure", b""

        def finish():
            behaviour = self.erased(key, bytes(SIZE))
            if behaviour == "fail":
                return 1, b""
            if key == "secure" and behaviour != "stays":
                self.enabled = False
            if behaviour == "quiet":  # exit code 0 without saying that it worked
                return 0, b""
            return 0, good
        self.on_issue(key)
        return Job(self, finish, 10 ** 9 if self.does.get(key) == "hang" else self.does[key] if isinstance(self.does.get(key), int) else 2)

    def open(self, path, write=False, exclusive=False):
        name = path.rpartition("/")[2]
        if self.claimed:
            raise OSError("SECRET busy")
        if write:
            if self.read_only.get(path, True):
                raise PermissionError("read-only")
            self.calls.append("write " + path)
        return Device(self, name, write)


class Base(unittest.TestCase):
    kind = "sata"
    real_topology = False

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.buses = {}
        self.put("proc/self/mountinfo", "20 1 8:240 / /run/live/medium ro - vfat /dev/sdz1 ro\n")
        self.put("proc/swaps", "Filename Type\n")
        self.put("sys/class/dmi/id/chassis_type", "3")
        (self.root / "sys/class/power_supply").mkdir(parents=True)
        if self.kind:
            self.add(self.kind)
        ticks = itertools.count()
        self.time = 0

        def sleep(seconds):
            self.time += seconds
        self.session = sessions.Session(self.root, command=None, boot_disk="sdz", sleep=sleep,
                                        clock=lambda: self.time + next(ticks) * 0.001, now=lambda: NOW)
        self.fake = Fake()
        if not self.real_topology:
            fake_buses = patch.object(runmod, "_topology", lambda session, name: self.buses[name])
            fake_buses.start()
            self.addCleanup(fake_buses.stop)
        for target in (patch.object(runmod, "CHUNK", 1024 * 1024),
                       # Nothing here may reach a real program or device.
                       patch("subprocess.run", side_effect=AssertionError("real command")),
                       patch("subprocess.Popen", side_effect=AssertionError("real command")),
                       patch("os.open", side_effect=self.no_device(__import__("os").open))):
            target.start()
            self.addCleanup(target.stop)

    def no_device(self, real):
        def guard(path, *args, **more):
            if str(path).startswith("/dev"):
                raise AssertionError("real device")
            return real(path, *args, **more)
        return guard

    def put(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text + "\n", encoding="utf-8")

    def add(self, kind):
        name, part, dev, bus = {
            "sata": ("sda", "sda1", "8:0", ("pci0000:00", "0000:00:17.0", "ata1", "host0", "sda")),
            "nvme": ("nvme0n1", "nvme0n1p1", "259:0", ("pci0000:00", "0000:01:00.0", "nvme", "nvme0n1")),
            "emmc": ("mmcblk0", "mmcblk0p1", "179:0", ("pci0000:00", "0000:00:1a.0", "mmc_host", "mmcblk0")),
            "usb": ("sdb", "sdb1", "8:16", ("pci0000:00", "0000:00:14.0", "usb1", "1-1", "sdb")),
        }[kind]
        self.buses[name], self.name = bus, name
        base = f"sys/class/block/{name}"
        for folder, number in ((base, dev), (f"{base}/{part}", dev[:-1] + "1")):
            self.put(folder + "/dev", number)
            (self.root / folder / "holders").mkdir(parents=True)
        self.put(f"{base}/{part}/partition", "1")
        self.put(f"sys/class/block/{part}/partition", "1")
        self.put(base + "/size", str(SECTORS))
        self.put(base + "/removable", "0")
        if kind == "nvme":
            (self.root / base / "device/nvme0").mkdir(parents=True)
        if kind == "emmc":
            for key, value in (("type", "MMC"), ("name", "EXAMPLE"), ("serial", "0xfake1234"), ("cid", "00fake")):
                self.put(f"{base}/device/{key}", value)

    def scan(self):
        found = erase.scan(self.session, self.fake)
        self.assertEqual(len(found), 1)
        return found[0]

    def erase(self, cancelled=lambda: False, progress=lambda key, part=None: None, drive=None, agreed=()):
        drive = drive or self.scan()
        record = erase.erase_drive(self.session, drive, self.fake, progress, cancelled, agreed)
        text = json.dumps(record, allow_nan=False)
        self.assertNotIn(SERIAL, text)
        self.assertNotIn("SECRET", text)
        # Whatever happened, everything that was opened for writing is read-only again.
        self.assertTrue(all(self.fake.read_only.values()), self.fake.read_only)
        return record

    def outcome(self, record):
        return record["verdict"], record["reason"], [(a["method"], a["result"]) for a in record["attempts"]]


class Guard(Base):
    def test_no_executor_without_saying_so(self):
        with self.assertRaises(TypeError):
            erase.scan(self.session)
        with self.assertRaises(TypeError):
            erase.erase_drive(self.session, {})
        for cmdline in (None, "boot=live", "boot=live pcmieru.mode=rescue"):
            if cmdline:
                self.put("proc/cmdline", cmdline)
            with self.assertRaises(RuntimeError):
                erase.real_io(self.session)
        self.put("proc/cmdline", "boot=live pcmieru.mode=erase")
        self.assertIsInstance(erase.real_io(self.session), runmod.RealIO)

    def test_stderr_is_read_only_when_asked(self):
        self.put("proc/cmdline", "pcmieru.mode=erase")
        done = subprocess.CompletedProcess([], 5, b"out", b"err")
        with patch("subprocess.run", return_value=done):
            real = erase.real_io(self.session)
            self.assertEqual((real.command(["x"]), real.command(["x"], stderr=True)), ((5, b"out"), (5, b"outerr")))

    def test_scan_only_reads(self):
        drive = self.scan()
        self.assertEqual(drive["plan"]["refusals"], [])
        self.assertEqual(self.fake.calls, ["hdparm --Istdout /dev/sda", "hdparm --sanitize-status /dev/sda"])
        self.assertEqual(self.session.identifiers, {"fakeserial9z8y"})


class Scanning(Base):
    def test_udev_is_waited_for_before_the_use_is_judged(self):
        def settled():
            self.put("proc/swaps", "Filename Type\n/dev/sda1 partition")
            return 1  # a failing settle does not stop anything by itself
        drive = self.scan()
        self.fake.on_settle = settled
        self.assertEqual(self.outcome(self.erase(drive=drive)), ("refused", "inUse", []))
        self.assertIn("udevadm settle --timeout=10", self.fake.calls)
        self.assertNotIn("--setrw", " ".join(self.fake.calls))

    def test_a_failing_settle_does_not_stop_it(self):
        self.fake.on_settle = lambda: 1
        self.assertEqual(self.erase()["verdict"], "completed")

    def test_locking_is_asked_without_opening_for_writing(self):
        self.fake.ata["48"] = 0x4001
        self.assertEqual(self.scan()["plan"]["refusals"], [])
        self.assertEqual([c.split()[:2] for c in self.fake.calls if c.startswith("sg_raw")], [["sg_raw", "-R"]])


class Sampling(Base):
    """A mostly blank drive: the content is not where 32 evenly spaced pieces would look."""

    def setUp(self):
        super().setUp()
        self.fake.data[:] = bytes(SIZE)
        self.fake.data[:4096] = CONTENT[:4096]
        self.fake.does = {"block": "lie"}

    def test_content_between_the_even_places_is_found(self):
        self.fake.data[MIB + 4096:MIB + 31 * 4096] = CONTENT[:30 * 4096]

        def only_the_first_piece(key):
            self.fake.data[:4096] = bytes(4096)
        self.fake.on_issue = only_the_first_piece
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("failed", "unchanged"))
        self.assertEqual(record["verify"]["samplesUnchanged"], 30)

    def test_too_few_samples_cannot_tell(self):
        def other_values(key):  # changed, but neither blank nor enough to compare
            self.fake.data[:4096] = bytes(4096)
            self.fake.data[SIZE - 9000] = 7
        self.fake.on_issue = other_values
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "undetermined"))
        self.assertEqual((record["verify"]["samplesCompared"], record["verify"]["samplesUnchanged"]), (1, 0))

    def test_an_unreadable_piece_does_not_lose_the_other_samples(self):
        self.fake.data[:] = CONTENT
        self.fake.read_bad = 2 * MIB
        self.fake.on_issue = lambda key: setattr(self.fake, "read_bad", None)
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("failed", "unchanged"))


class Overwrite(Base):
    def setUp(self):
        super().setUp()
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08

    def test_a_bad_spot_is_skipped_and_counted(self):
        bad = MIB + 8192
        self.fake.write_bad = (bad, bad + 512)
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "writeError", [("overwrite", "failed")]))
        attempt = record["attempts"][0]
        self.assertEqual((attempt["writeErrorBytes"], attempt["response"]["writtenBytes"]), (4096, SIZE - 4096))
        self.assertEqual(self.fake.data[bad + 4096:], bytes(SIZE - bad - 4096))
        self.assertEqual(self.fake.data[:bad], bytes(bad))

    def test_a_vanished_drive_stops_it(self):
        def gone():
            shutil.rmtree(self.root / "sys/class/block/sda")
        self.fake.write_stops, self.fake.on_write_error = MIB, gone
        record = self.erase()
        self.assertEqual(record["attempts"][0]["writeErrorBytes"], 0)
        self.assertEqual(record["attempts"][0]["response"]["writtenBytes"], MIB)


@unittest.skipIf(os.name == "nt", "needs the names and links of a real sysfs")
class Multipath(Base):
    """Native NVMe multipath: the disk is under /sys/devices/virtual. The real topology code runs."""
    kind = None
    real_topology = True

    def link(self, name, target):
        (self.root / name).parent.mkdir(parents=True, exist_ok=True)
        os.symlink(self.root / target, self.root / name, target_is_directory=True)

    def controller(self, number, slot="01"):
        folder = f"sys/devices/pci0000:00/0000:00:1d.0/0000:{slot}:00.0/nvme/nvme{number}"
        for key, value in (("transport", "pcie"), ("model", "Example NVMe"), ("serial", SERIAL)):
            self.put(f"{folder}/{key}", value)
        self.link(f"sys/class/nvme/nvme{number}", folder)
        return folder

    def disk(self, *numbers):
        subsystem = "sys/devices/virtual/nvme-subsystem/nvme-subsys0"
        head = f"{subsystem}/nvme0n1"
        for folder, number in ((head, "259:0"), (f"{head}/nvme0n1p1", "259:1")):
            self.put(folder + "/dev", number)
            (self.root / folder / "holders").mkdir(parents=True)
        self.put(f"{head}/nvme0n1p1/partition", "1")
        self.put(f"{head}/size", str(SECTORS))
        self.put(f"{head}/removable", "0")
        self.put(f"{subsystem}/model", "Example NVMe")
        self.link(f"{head}/device", subsystem)
        self.link("sys/class/block/nvme0n1", head)
        self.link("sys/class/block/nvme0n1p1", f"{head}/nvme0n1p1")
        for number in numbers:
            self.link(f"{subsystem}/nvme{number}", self.controller(number, f"0{number + 1}"))

    def test_one_controller(self):
        self.disk(1)  # the numbers of the disk and of its controller need not agree
        drive = self.scan()
        self.assertEqual((drive["facts"]["name"], drive["facts"]["nodes"], drive["facts"]["connection"]),
                         ("nvme1", ["nvme0n1"], "pcie"))
        self.assertEqual(drive["plan"]["refusals"], [])
        record = self.erase(drive=drive)
        self.assertEqual(record["verdict"], "completed")
        self.assertIn("nvme sanitize /dev/nvme1 -a 2", record["attempts"][0]["commands"])

    def test_two_controllers_are_listed_as_unreachable(self):
        self.disk(0, 1)
        drive = self.scan()
        self.assertEqual((drive["facts"]["nodes"], drive["plan"]["refusals"]), (["nvme0n1"], ["unreachable"]))
        self.assertEqual(self.fake.calls, [])

    def test_a_controller_without_a_disk_is_listed(self):
        self.disk(0)
        self.controller(2, "03")
        found = erase.scan(self.session, self.fake)
        self.assertEqual([(d["facts"]["name"], d["plan"]["refusals"]) for d in found],
                         [("nvme0", []), ("nvme2", ["unreachable"])])


class Words(unittest.TestCase):
    def test_every_key_has_words(self):
        folder = Path(runmod.__file__).parent
        source = (folder / "run.py").read_text(encoding="utf-8") + (folder / "plan.py").read_text(encoding="utf-8")
        reasons = ["changed", "unlock", "error", "methodFailed", "stillRunning", "notZero", "unchanged", "cancelled",
                   "readError", "undetermined", "hiddenAreas", "hiddenUnknown", "writeError", "unseenNamespaces",
                   "passwordLeft"]
        for reason in reasons:
            self.assertIn(f'"{reason}"', source)
            self.assertTrue({f"erase.reason.{reason}", f"erase.refuse.{reason}"} & set(erase.TEXT), reason)
        for note in ("readOnlyNotRestored", "passwordLeft", "hidden", "sanitizeFailed", "allNamespaces", "emmcBoot"):
            self.assertIn(f"erase.note.{note}", erase.TEXT)
        self.assertIn("erase.confirm.mainsPower", erase.TEXT)
        for stage in ("preparing", "erasing", "cannotStop", "writing", "checking"):
            self.assertIn(f"erase.stage.{stage}", erase.TEXT)


class Sata(Base):
    def test_completed_record(self):
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("ata-sanitize-block", "success")]))
        self.assertEqual((record["format"], record["at"], record["method"], record["category"]),
                         ("pcm-erase/1", "2026-12-24T00:00:00Z", "ata-sanitize-block", "purge"))
        self.assertEqual(record["drive"], {"kind": "ata", "connection": "sata", "media": "ssd", "model": "Example Disk",
                                           "bytes": SIZE, "serialLast4": "9Z8Y"})
        self.assertEqual((record["verify"]["result"], record["verify"]["readBytes"], record["verify"]["uniform"]),
                         ("erased", SIZE, "0x00"))
        self.assertIn("hdparm --yes-i-know-what-i-am-doing --sanitize-block-erase /dev/sda",
                      record["attempts"][0]["commands"])
        self.assertEqual({c for c in self.fake.calls if c.startswith("blockdev")},
                         {"blockdev --setrw /dev/sda", "blockdev --setro /dev/sda", "blockdev --setro /dev/sda1"})
        words = ui.Words()
        words.add(erase.TEXT)
        for language in ("ja", "en"):
            words.language = language
            shown = str(erase.lines(record, words))
            self.assertIn("IEEE 2883-2022", shown)

    def test_a_failure_moves_to_the_next_method(self):
        self.fake.does = {"block": "fail"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("ata-sanitize-block", "failed"),
                                                                    ("ata-sanitize-crypto", "success")]))
        self.assertEqual(record["method"], "ata-sanitize-crypto")
        self.assertIn("sanitizeFailed", record["notes"])

    def test_a_failed_sanitize_is_seen_at_the_next_scan(self):
        self.fake.does = {"block": "fail", "crypto": "fail"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "methodFailed", [("ata-sanitize-block", "failed"),
                                                                          ("ata-sanitize-crypto", "failed")]))
        plan = self.scan()["plan"]
        self.assertEqual([one["id"] for one in plan["methods"]], ["ata-sanitize-block", "ata-sanitize-crypto"])
        self.assertIn("sanitizeFailed", plan["notes"])

    def test_every_method_down_to_overwrite(self):
        # Turned down, not failed: after a failed sanitize nothing but sanitize is allowed.
        self.fake.does = {"block": "reject", "crypto": "reject", "secure": "fail"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [
            ("ata-sanitize-block", "failed"), ("ata-sanitize-crypto", "failed"), ("ata-secure-erase", "failed"),
            ("overwrite", "success")]))
        self.assertEqual((record["category"], record["security"]), ("clear", "disabled"))

    def test_partial_overwrite(self):
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08
        self.fake.write_stops = SIZE // 2
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "writeError", [("overwrite", "failed")]))
        self.assertEqual(record["attempts"][0]["response"], {"writtenBytes": SIZE // 2, "totalBytes": SIZE})
        self.assertEqual(record["attempts"][0]["writeErrorBytes"], MIB)  # gave up, did not go to the end
        self.assertIsNone(record["method"])
        self.assertNotIn("IEEE", str(erase.lines(record, lambda key: erase.TEXT[key][0])))

    def test_unexpected_exception(self):
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08
        self.fake.write_stops, self.fake.write_exception = SIZE // 2, RuntimeError
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"], record["method"]), ("failed", "error", None))

    def test_an_error_while_the_drive_erases_by_itself(self):
        ways = {"sanitize": "sata", "secure": "sata", "nvme": "nvme"}
        for (way, kind), stage in itertools.product(ways.items(), ("erasing", "checking")):
            with self.subTest(way, stage=stage):
                self.kind = kind
                self.setUp()
                if way == "secure":
                    self.fake.ata["sanitize"] = 0

                def broken(key, part=None):
                    if key == "erase.stage." + stage:
                        raise RuntimeError("SECRET")
                record = self.erase(progress=broken)
                self.assertEqual((record["verdict"], record["reason"]),
                                 ("incomplete", "stillRunning") if stage == "erasing" else ("failed", "error"))

    def test_hdd(self):
        self.fake.ata.update(rotation=7200, sanitize=0x5000)
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("ata-sanitize-overwrite", "success")]))
        self.assertIn("--sanitize-overwrite-passes 1 --sanitize-overwrite hex:00000000",
                      " ".join(record["attempts"][0]["commands"]))

    def test_an_overwrite_that_does_not_read_as_zero(self):
        self.fake.ata.update(rotation=7200, sanitize=0x5000)
        self.fake.does = {"sanitize-overwrite": "lie"}
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("failed", "notZero"))

    def test_success_reported_but_nothing_changed(self):
        self.fake.does = {"block": "lie"}
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("failed", "unchanged"))
        self.assertGreater(record["verify"]["samplesUnchanged"], 0)

    def test_read_error_while_checking(self):
        self.fake.on_issue = lambda key: setattr(self.fake, "read_error", SIZE // 2)
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "readError"))

    def test_hidden_areas(self):
        self.fake.ata["82"] = 0x0402
        real = self.fake.command

        answer = [0, b" max sectors   = 8000/8192, HPA is enabled\n"]

        def command(args, timeout=60, **more):
            if "-N" in args:
                return tuple(answer)
            return real(args, timeout, **more)
        self.fake.command = command
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "hiddenAreas"))
        self.assertIn("hidden", record["notes"])
        answer[:] = 5, b""
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "hiddenUnknown"))

    def test_power_that_only_the_person_can_confirm(self):
        drive = self.scan()
        self.assertEqual(drive["plan"]["confirm"], [])
        self.put("sys/class/dmi/id/chassis_type", "2")
        # Also when it shows up only in the reading right before erasing.
        self.assertEqual(self.outcome(self.erase(drive=drive)), ("refused", "power", []))
        drive = self.scan()
        self.assertEqual((drive["plan"]["refusals"], drive["plan"]["confirm"]), ([], ["mainsPower"]))
        before = len(self.fake.calls)
        self.assertEqual(self.outcome(self.erase(drive=drive)), ("refused", "power", []))
        self.assertEqual(self.fake.calls[before:], [])
        self.assertEqual(self.erase(drive=drive, agreed=["mainsPower"])["verdict"], "completed")

    def test_security_erase_is_waited_for_longer_than_hdparm_does(self):
        for size in (10 ** 12, 8 * 10 ** 12):
            for minutes in (None, 2):
                limit = runmod._secure_erase_limit({"bytes": size, "eraseMinutes": minutes})
                self.assertGreater(limit, size // (30 * MIB) + 1800, (size, minutes))
        # and that limit is the one used: here the drive takes longer than the two hours of a small one
        self.fake.ata["sanitize"] = 0
        self.fake.does = {"secure": 10 ** 4 // runmod.POLL * 2}
        with patch.object(runmod, "_secure_erase_limit", return_value=10 ** 5):
            record = self.erase()
        self.assertEqual(self.outcome(record)[2], [("ata-secure-erase", "success")])

    def test_never_ending_sanitize(self):
        self.fake.does = {"block": "hang"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("incomplete", "stillRunning", [("ata-sanitize-block", "unknown")]))
        self.assertGreaterEqual(self.time, 4 * 3600)
        self.assertNotIn("--sanitize-crypto", " ".join(self.fake.calls))

    def test_status_that_cannot_be_read(self):
        self.fake.does = {"block": "mute"}
        record = self.erase()
        self.assertEqual(self.outcome(record)[:2], ("incomplete", "stillRunning"))
        self.assertLess(self.time, 3600)

    def test_security_erase(self):
        self.fake.ata["sanitize"] = 0
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("ata-secure-erase", "success")]))
        self.assertEqual((record["security"], record["category"]), ("disabled", "clear"))
        self.assertIn("hdparm --user-master u --security-erase-enhanced pcmieru /dev/sda",
                      record["attempts"][0]["commands"])

    def test_failed_security_erase_removes_the_password(self):
        self.fake.ata["sanitize"] = 0
        for does in ({"secure": "fail"}, {"set-pass": "fail"}):
            self.fake.does = does
            record = self.erase()
            self.assertEqual(record["attempts"][0]["result"], "failed", does)
            self.assertEqual((record["security"], self.fake.enabled), ("disabled", False), does)
        self.assertNotIn("passwordLeft", record["notes"])

    def test_password_that_stays(self):
        self.fake.ata["sanitize"] = 0
        self.fake.does, self.fake.disable_works = {"secure": "fail", "overwrite": "ok"}, False
        record = self.erase()
        self.assertEqual(record["security"], "enabled")
        self.assertIn("passwordLeft", record["notes"])
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "passwordLeft"))

    def test_security_erase_that_leaves_security_on(self):
        self.fake.ata["sanitize"] = 0
        self.fake.does = {"secure": "stays"}
        record = self.erase()
        self.assertEqual(record["attempts"][0]["result"], "failed")

    def test_security_erase_that_never_ends(self):
        self.fake.ata["sanitize"] = 0
        self.fake.does = {"secure": "hang"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("incomplete", "stillRunning", [("ata-secure-erase", "unknown")]))
        self.assertEqual(record["security"], "unknown")
        self.assertIn("passwordLeft", record["notes"])
        self.assertNotIn("--security-disable", " ".join(self.fake.calls))

    def test_interrupted_between_password_and_erase(self):
        self.fake.ata["sanitize"] = 0

        def broken(key):
            raise RuntimeError("SECRET")
        self.fake.does, self.fake.start = {}, broken
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("failed", "error"))
        self.assertIn("passwordLeft", record["notes"])

    def changed(self, **change):
        drive = self.scan()
        before = len(self.fake.calls)
        for key, value in change.items():
            if key in ("serial", "wwn", "claimed"):
                setattr(self.fake, key, value)
            else:
                self.put(key, value)
        record = self.erase(drive=drive)
        self.assertEqual(record["attempts"], [])
        issued = " ".join(self.fake.calls[before:])
        self.assertNotIn("--setrw", issued)
        self.assertNotIn("--yes-i-know", issued)
        return record["verdict"], record["reason"]

    def test_another_drive_under_the_same_name(self):
        for change in ({"serial": "FAKE-OTHER-0000"}, {"wwn": 4}, {"sys/class/block/sda/size": "16384"},
                       {"sys/class/block/sda/dev": "8:32"}):
            with self.subTest(change):
                self.fake = Fake()
                self.put("sys/class/block/sda/size", str(SECTORS))
                self.put("sys/class/block/sda/dev", "8:0")
                self.assertEqual(self.changed(**change), ("refused", "changed"))

    def test_refused_when_asked_to_start(self):
        self.assertEqual(self.changed(**{"proc/swaps": "Filename Type\n/dev/sda1 partition"}), ("refused", "inUse"))
        self.put("proc/swaps", "Filename Type")
        self.assertEqual(self.changed(claimed=True), ("refused", "inUse"))
        self.fake = Fake()
        self.put("sys/class/dmi/id/chassis_type", "10")
        drive = self.scan()
        self.assertEqual(drive["plan"]["refusals"], ["power"])
        self.assertEqual(self.outcome(self.erase(drive=drive)), ("refused", "power", []))

    def test_swapped_between_methods(self):
        self.fake.does = {"block": "fail"}
        self.fake.on_issue = lambda key: setattr(self.fake, "serial", "FAKE-OTHER-0000")
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "changed", [("ata-sanitize-block", "failed")]))

    def test_only_methods_that_were_shown(self):
        drive = self.scan()
        drive["plan"]["methods"] = drive["plan"]["methods"][:1]
        self.fake.does = {"block": "fail"}
        self.assertEqual(self.outcome(self.erase(drive=drive))[2], [("ata-sanitize-block", "failed")])

    def test_nothing_shown_is_left(self):
        drive = self.scan()
        drive["plan"]["methods"] = [{"id": "nvme-format"}]
        record = self.erase(drive=drive)
        self.assertEqual((record["verdict"], record["reason"], record["attempts"]), ("refused", "noMethod", []))

    def test_unlock_fails(self):
        real = self.fake.command
        self.fake.command = lambda args, *a, **more: (1, b"") if "--setrw" in args else real(args, *a, **more)
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("refused", "unlock"))
        self.assertNotIn("--yes-i-know", " ".join(self.fake.calls))

    def test_cannot_be_made_read_only_again(self):
        drive = self.scan()
        real = self.fake.command
        self.fake.command = lambda args, *a, **more: (1, b"") if "--setro" in args else real(args, *a, **more)
        record = erase.erase_drive(self.session, drive, self.fake)
        self.assertIn("readOnlyNotRestored", record["notes"])

    def test_missing_tool(self):
        self.fake.missing = {"hdparm"}
        drive = self.scan()
        self.assertEqual(drive["plan"]["refusals"], ["noTool"])
        self.assertEqual(self.outcome(self.erase(drive=drive)), ("refused", "noTool", []))

    def test_trusted_computing_without_the_tool(self):
        self.fake.ata["48"] = 0x4001
        self.fake.missing = {"sg_raw"}
        self.assertEqual(self.scan()["plan"]["refusals"], ["noTool"])

    def test_mounted_held_and_unknown(self):
        self.put("proc/self/mountinfo", "30 1 8:1 / /mnt ro - ext4 /dev/disk ro")
        self.assertEqual(self.scan()["plan"]["refusals"], ["inUse"])
        self.put("proc/self/mountinfo", "30 1 0:40 / /mnt ro - btrfs /dev/sda ro")
        self.assertEqual(self.scan()["plan"]["refusals"], ["inUse"])
        self.put("proc/self/mountinfo", "")
        (self.root / "sys/class/block/sda/sda1/holders/md0").mkdir()
        self.assertEqual(self.scan()["plan"]["refusals"], ["inUse"])
        (self.root / "proc/swaps").unlink()
        self.assertEqual(self.scan()["plan"]["refusals"], ["useUnknown"])

    def test_cancel_before_starting(self):
        record = self.erase(cancelled=lambda: True)
        self.assertEqual(self.outcome(record), ("cancelled", None, []))
        self.assertNotIn("--yes-i-know", " ".join(self.fake.calls))

    def cancel_at(self, stage):
        flag, seen = [False], []

        def progress(key, part=None):
            seen.append(key)
            if key == stage:
                flag[0] = True
        return self.erase(cancelled=lambda: flag[0], progress=progress), seen

    def test_cancel_during_overwrite(self):
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08
        record, _ = self.cancel_at("erase.stage.writing")
        self.assertEqual(self.outcome(record), ("cancelled", None, [("overwrite", "cancelled")]))
        self.assertIsNone(record["method"])

    def test_cancel_during_firmware_erase(self):
        record, seen = self.cancel_at("erase.stage.erasing")
        self.assertIn("erase.stage.cannotStop", seen)
        self.assertEqual(record["attempts"][0]["result"], "success")
        self.assertEqual((record["verdict"], record["reason"], record["verify"]["result"]),
                         ("incomplete", "cancelled", "cancelled"))
        self.assertNotIn("erase.stage.checking", seen)

    def test_cancel_during_check(self):
        record, _ = self.cancel_at("erase.stage.checking")
        self.assertEqual((record["verdict"], record["reason"], record["verify"]["result"]),
                         ("incomplete", "cancelled", "cancelled"))
        self.assertLess(record["verify"]["readBytes"], SIZE)


class Nvme(Base):
    kind = "nvme"

    def test_block_erase(self):
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("nvme-sanitize-block", "success")]))
        self.assertIn("nvme sanitize /dev/nvme0 -a 2", record["attempts"][0]["commands"])
        self.assertEqual(record["attempts"][0]["response"]["sstat"], 1)

    def test_exit_code_zero_is_not_success(self):
        for does in ("stale", "fail"):
            self.fake = Fake()
            self.fake.does = {"block": does}
            record = self.erase()
            self.assertEqual(self.outcome(record)[2], [("nvme-sanitize-block", "failed"),
                                                       ("nvme-sanitize-crypto", "success")], does)

    def test_status_log_decides(self):
        real = self.fake.sanitize

        def sanitize(key, value, action):
            code, out = real(key, value, action)
            self.fake.status = "failed"
            return 0, out  # the command itself reports no problem
        self.fake.sanitize = sanitize
        record = self.erase()
        self.assertEqual([a["result"] for a in record["attempts"]], ["failed"] * len(record["attempts"]))
        self.assertNotEqual(record["verdict"], "completed")

    def test_crypto_leaves_other_values(self):
        self.fake.does = {"block": "fail"}
        record = self.erase()
        self.assertEqual((record["verdict"], record["verify"]["uniform"]), ("completed", None))
        self.assertGreater(record["verify"]["samplesCompared"], 0)

    def test_every_namespace_is_counted_without_namespace_management(self):
        self.fake.namespaces = 32
        for oacs, listed in ((0x02, "nvme list-ns /dev/nvme0"), (0x0A, "nvme list-ns /dev/nvme0 --all")):
            self.fake.oacs, self.fake.calls = oacs, []
            self.assertNotIn("unseenNamespaces", self.scan()["plan"]["notes"])
            self.assertIn(listed, self.fake.calls)

    def test_locking_of_a_drive_with_security_commands(self):
        self.fake.oacs = 0x03
        for protocols, refusals, asked in (([0], [], False), ([0, 0xEA], [], False), ([0, 1], [], True),
                                           (None, ["tcgUnknown"], True)):
            self.fake.protocols, self.fake.calls = protocols, []
            self.assertEqual(self.scan()["plan"]["refusals"], refusals, protocols)
            self.assertEqual("--secp=1" in " ".join(self.fake.calls), asked, protocols)

    def test_a_controller_without_a_disk_is_listed(self):
        for key, value in (("model", "Example Empty"), ("serial", "FAKE-EMPTY-1111")):
            self.put("sys/class/nvme/nvme1/" + key, value)
        found = erase.scan(self.session, self.fake)
        self.assertEqual([(d["facts"]["name"], d["facts"].get("model"), d["plan"]["refusals"]) for d in found],
                         [("nvme0", "Example NVMe", []), ("nvme1", "Example Empty", ["unreachable"])])
        self.assertIn("fakeempty1111", self.session.identifiers)

    def test_format(self):
        rejected = {"block": "reject", "crypto": "reject"}
        self.fake.does = rejected
        record = self.erase()
        self.assertEqual(record["method"], "nvme-format")
        self.assertIn("nvme format /dev/nvme0 --namespace-id=0xffffffff --lbaf=0 --ses=1 --force --timeout=14400000",
                      record["attempts"][-1]["commands"])
        self.fake = Fake()
        self.fake.does = {**rejected, "format": "fail"}
        self.assertEqual(self.erase()["method"], "overwrite")
        self.fake = Fake()
        self.fake.does = {**rejected, "format": "hang"}
        self.assertEqual(self.outcome(self.erase())[:2], ("incomplete", "stillRunning"))

    def test_format_that_does_not_say_it_worked(self):
        self.fake.does = {"block": "reject", "crypto": "reject", "format": "quiet"}
        self.assertEqual(self.outcome(self.erase())[2][2], ("nvme-format", "failed"))

    def test_after_a_failed_sanitize_only_sanitize_is_left(self):
        self.fake.does = {"block": "fail", "crypto": "fail"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "methodFailed", [("nvme-sanitize-block", "failed"),
                                                                          ("nvme-sanitize-crypto", "failed")]))
        self.assertIn("sanitizeFailed", record["notes"])


class Others(Base):
    kind = "emmc"

    def test_emmc(self):
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [("emmc-secure-erase", "success")]))
        self.assertEqual(record["attempts"][0]["commands"],
                         ["mmc erase secure-erase 0 8191 /dev/mmcblk0", "mmc sanitize /dev/mmcblk0 14400000"])
        self.assertIn("emmcBoot", record["notes"])
        self.assertIsNone(record["category"])
        self.fake = Fake()
        self.fake.does = {"mmc-sanitize": "fail"}
        self.assertEqual(self.erase()["method"], "overwrite")

    def test_emmc_without_the_tool(self):
        self.fake.missing = {"mmc"}
        self.assertEqual(self.scan()["plan"]["refusals"], ["noTool"])

    def test_usb_and_boot_and_hidden_raid_are_not_touched(self):
        self.add("usb")
        self.put("sys/bus/pci/devices/0000_00_17.0/remapped_nvme", "1")
        self.session.boot_disk = "mmcblk0"
        found = erase.scan(self.session, self.fake)
        self.assertEqual([(d["facts"]["connection"], d["plan"]["refusals"]) for d in found],
                         [("mmc", ["boot"]), ("usb", ["usb"]), ("raid", ["raid"])])
        self.assertEqual([c for c in self.fake.calls if "sdb" in c], [])

class Release(Base):
    """The password that an interrupted SECURITY ERASE left behind."""

    def lock(self, bits=0x04):
        self.fake.enabled, self.fake.ata["128"] = True, bits

    def sent(self):
        return [call.split()[3] for call in self.fake.calls if "--security-" in call]

    def release(self, drive=None):
        return erase.release(self.session, drive or self.scan(), self.fake)

    def refused(self, drive):
        with self.assertRaises(erase.Stop) as stop:
            self.release(drive)
        self.assertEqual(self.sent(), [])
        return str(stop.exception)

    def test_a_locked_drive_is_unlocked_then_freed(self):
        self.lock()
        drive = self.scan()
        self.assertEqual((drive["plan"]["refusals"], drive["plan"]["release"]), (["locked"], True))
        self.assertEqual(self.release(drive), "disabled")
        self.assertEqual(self.sent(), ["--security-unlock", "--security-disable"])
        self.assertIn("hdparm --user-master u --security-unlock pcmieru /dev/sda", self.fake.calls)
        self.assertIn("hdparm --user-master u --security-disable pcmieru /dev/sda", self.fake.calls)
        self.assertEqual(self.scan()["plan"]["refusals"], [])

    def test_a_password_without_a_lock_is_only_disabled(self):
        self.fake.enabled = True
        self.assertEqual(self.release(), "disabled")
        self.assertEqual(self.sent(), ["--security-disable"])

    def test_the_password_of_someone_else_is_tried_once(self):
        self.lock()
        self.fake.foreign = True
        self.assertEqual(self.release(), "enabled")
        self.assertEqual(self.sent(), ["--security-unlock"])
        self.fake.calls.clear()
        self.fake.ata["128"] = 0
        self.assertEqual(self.release(), "enabled")
        self.assertEqual(self.sent(), ["--security-disable"])

    def test_only_the_disable_fails(self):
        self.lock()
        self.fake.disable_works = False
        self.assertEqual(self.release(), "enabled")
        self.assertEqual(self.sent(), ["--security-unlock", "--security-disable"])

    def test_the_exit_code_is_not_believed(self):
        self.lock()
        real = self.fake.command
        self.fake.command = lambda args, *a, **more: (
            (self.fake.calls.append(" ".join(args)), (0, b""))[1] if "--security-unlock" in args
            else real(args, *a, **more))
        self.assertEqual(self.release(), "enabled")
        self.assertEqual(self.sent(), ["--security-unlock"])

    def test_a_drive_that_stops_answering(self):
        for after in (None, "--security-unlock", "--security-disable"):
            with self.subTest(after):
                self.fake = Fake()
                self.lock()
                drive, real = self.scan(), self.fake.command

                def mute(args, *a, **more):
                    seen = after is None or any(after in call for call in self.fake.calls)
                    if "--Istdout" in args and seen:
                        return 1, b""
                    return real(args, *a, **more)
                self.fake.command = mute
                self.assertEqual(self.release(drive), "unknown")
                self.assertEqual(self.sent(), {None: [], "--security-unlock": ["--security-unlock"],
                                               "--security-disable": ["--security-unlock", "--security-disable"]}[after])

    def test_nothing_is_sent_when_it_may_not_be_tried(self):
        for bits in (0x04 | 0x08, 0x04 | 0x10):
            self.lock(bits)
            drive = self.scan()
            self.assertFalse(drive["plan"]["release"], bits)
            self.assertEqual(self.refused(drive), "changed", bits)
        self.lock()
        drive = self.scan()
        self.fake.ata["128"] = 0x04 | 0x08  # frozen since the list was made
        self.assertEqual(self.refused(drive), "changed")
        self.fake.enabled, self.fake.ata["128"] = False, 0
        self.assertEqual(self.refused(drive), "changed")

    def test_nothing_is_sent_to_another_drive(self):
        self.lock()
        drive = self.scan()
        for name, value in (("serial", "FAKE-OTHER-0000"), ("wwn", 4)):
            setattr(self.fake, name, value)
            self.assertEqual(self.refused(drive), "changed", name)
            self.fake.serial, self.fake.wwn = SERIAL, 3

    def test_nothing_is_sent_to_a_drive_in_use_or_a_boot_drive(self):
        self.lock()
        drive = self.scan()
        self.put("proc/swaps", "Filename Type\n/dev/sda1 partition")
        self.assertEqual(self.refused(drive), "inUse")
        self.put("proc/swaps", "Filename Type")
        self.fake.claimed = True
        self.assertEqual(self.refused(drive), "inUse")
        self.fake.claimed = False
        self.session.boot_disk = "sda"
        self.assertEqual(self.refused(drive), "boot")
        self.assertFalse(self.scan()["plan"]["release"])

    def test_an_external_drive_is_not_offered(self):
        self.lock()
        self.put("sys/class/block/sda/removable", "1")
        drive = self.scan()
        self.assertFalse(drive["plan"]["release"])
        self.assertEqual(self.refused(drive), "removable")

    def test_after_an_erasure_that_left_it_locked(self):
        self.fake.ata["sanitize"] = 0
        real = self.fake.start

        def cut(args):  # the erasure fails and leaves the drive locked
            self.fake.ata["128"] = 0x04
            self.fake.does = {"secure": "fail"}
            return real(args)
        self.fake.start = cut
        record = self.erase()
        self.assertNotIn("passwordLeft", record["notes"])
        self.assertEqual(self.sent(), ["--security-set-pass", "--security-erase-enhanced", "--security-unlock",
                                       "--security-disable"])


if __name__ == "__main__":
    unittest.main()
