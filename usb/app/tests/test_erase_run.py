import datetime as dt
import itertools
import json
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import erase
import erase.run as runmod
import session as sessions
import ui

SECTORS = 8192  # 4 MiB
SIZE = SECTORS * 512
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
        return bytes(self.fake.data[offset:offset + size])

    def pwrite(self, offset, data):
        assert self.write
        if offset >= self.fake.write_stops:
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
        self.disable_works = True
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

    def command(self, args, timeout=60):
        self.calls.append(" ".join(args))
        tool, joined = args[0], " ".join(args)
        if tool in self.missing:
            return 127, b""
        if tool == "blockdev":
            self.read_only[args[2]] = args[1] == "--setro"
            return 0, b""
        if args[1:2] == ["version"] or args[1] in ("-V", "--version"):
            return 0, f"{tool} version 0.0\n".encode()
        if tool == "hdparm":
            if "--Istdout" in args:
                return 0, identify(self.serial, self.ata, self.enabled, self.wwn).encode()
            if "--sanitize-status" in args:
                state = self.state()
                if state == "mute":
                    return 1, b""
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
            if "--security-disable" in args:
                if self.disable_works:
                    self.enabled = False
                return (0 if self.disable_works else 5), b""
        if tool == "nvme":
            if args[1] == "id-ctrl":
                data = bytearray(4096)
                data[4:24], data[24:64] = self.serial.encode().ljust(20), b"Example NVMe".ljust(40)
                data[256], data[328], data[516] = 0x02, 0x03, 1
                return 0, bytes(data)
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
        return Job(self, finish, 10 ** 9 if self.does.get(key) == "hang" else 2)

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

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.buses = {}
        self.put("proc/self/mountinfo", "20 1 8:240 / /run/live/medium ro - vfat /dev/sdz1 ro\n")
        self.put("proc/swaps", "Filename Type\n")
        self.put("sys/class/dmi/id/chassis_type", "3")
        (self.root / "sys/class/power_supply").mkdir(parents=True)
        self.add(self.kind)
        ticks = itertools.count()
        self.time = 0

        def sleep(seconds):
            self.time += seconds
        self.session = sessions.Session(self.root, command=None, boot_disk="sdz", sleep=sleep,
                                        clock=lambda: self.time + next(ticks) * 0.001, now=lambda: NOW)
        self.fake = Fake()
        for target in (patch.object(runmod, "_topology", lambda session, name: self.buses[name]),
                       patch.object(runmod, "CHUNK", 1024 * 1024),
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

    def erase(self, cancelled=lambda: False, progress=lambda key, part=None: None, drive=None):
        drive = drive or self.scan()
        record = erase.erase_drive(self.session, drive, self.fake, progress, cancelled)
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

    def test_scan_only_reads(self):
        drive = self.scan()
        self.assertEqual(drive["plan"]["refusals"], [])
        self.assertEqual(self.fake.calls, ["hdparm --Istdout /dev/sda", "hdparm --sanitize-status /dev/sda"])
        self.assertEqual(self.session.identifiers, {"fakeserial9z8y"})


class Words(unittest.TestCase):
    def test_every_key_has_words(self):
        folder = Path(runmod.__file__).parent
        source = (folder / "run.py").read_text(encoding="utf-8") + (folder / "plan.py").read_text(encoding="utf-8")
        reasons = ["changed", "unlock", "error", "methodFailed", "stillRunning", "notZero", "unchanged", "cancelled",
                   "readError", "undetermined", "hiddenAreas", "unseenNamespaces", "passwordLeft"]
        for reason in reasons:
            self.assertIn(f'"{reason}"', source)
            self.assertTrue({f"erase.reason.{reason}", f"erase.refuse.{reason}"} & set(erase.TEXT), reason)
        for note in ("readOnlyNotRestored", "passwordLeft", "hidden", "sanitizeFailed", "allNamespaces"):
            self.assertIn(f"erase.note.{note}", erase.TEXT)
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
                         {f"blockdev --{rule} /dev/{name}" for rule in ("setrw", "setro") for name in ("sda", "sda1")})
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

    def test_every_method_down_to_overwrite(self):
        self.fake.does = {"block": "fail", "crypto": "fail", "secure": "fail"}
        record = self.erase()
        self.assertEqual(self.outcome(record), ("completed", None, [
            ("ata-sanitize-block", "failed"), ("ata-sanitize-crypto", "failed"), ("ata-secure-erase", "failed"),
            ("overwrite", "success")]))
        self.assertEqual((record["category"], record["security"]), ("clear", "disabled"))

    def test_partial_overwrite(self):
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08
        self.fake.write_stops = SIZE // 2
        record = self.erase()
        self.assertEqual(self.outcome(record), ("failed", "methodFailed", [("overwrite", "failed")]))
        self.assertEqual(record["attempts"][0]["response"], {"writtenBytes": SIZE // 2, "totalBytes": SIZE})
        self.assertIsNone(record["method"])
        self.assertNotIn("IEEE", str(erase.lines(record, lambda key: erase.TEXT[key][0])))

    def test_unexpected_exception(self):
        self.fake.ata["sanitize"], self.fake.ata["128"] = 0, 0x08
        self.fake.write_stops, self.fake.write_exception = SIZE // 2, RuntimeError
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"], record["method"]), ("failed", "error", None))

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

    def test_reading_alone_cannot_tell(self):
        self.fake.data[:] = bytes(SIZE)
        self.fake.data[SIZE - 9000] = 7  # between the samples
        self.fake.does = {"block": "lie"}
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "undetermined"))

    def test_read_error_while_checking(self):
        self.fake.on_issue = lambda key: setattr(self.fake, "read_error", SIZE // 2)
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "readError"))

    def test_hidden_areas(self):
        self.fake.ata["82"] = 0x0402
        real = self.fake.command

        def command(args, timeout=60):
            if "-N" in args:
                return 0, b" max sectors   = 8000/8192, HPA is enabled\n"
            return real(args, timeout)
        self.fake.command = command
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("incomplete", "hiddenAreas"))
        self.assertIn("hidden", record["notes"])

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
        self.fake.command = lambda args, timeout=60: (1, b"") if "--setrw" in args else real(args, timeout)
        record = self.erase()
        self.assertEqual((record["verdict"], record["reason"]), ("refused", "unlock"))
        self.assertNotIn("--yes-i-know", " ".join(self.fake.calls))

    def test_cannot_be_made_read_only_again(self):
        drive = self.scan()
        real = self.fake.command
        self.fake.command = lambda args, timeout=60: (1, b"") if "--setro" in args else real(args, timeout)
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
        self.assertEqual(self.scan()["plan"]["refusals"], ["tcgUnknown"])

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
                         ["mmc erase secure-erase 0 8191 /dev/mmcblk0", "mmc sanitize /dev/mmcblk0"])
        self.assertIsNone(record["category"])
        self.fake = Fake()
        self.fake.does = {"mmc-sanitize": "fail"}
        self.assertEqual(self.erase()["method"], "overwrite")

    def test_usb_and_boot_and_hidden_raid_are_not_touched(self):
        self.add("usb")
        self.put("sys/bus/pci/devices/0000_00_17.0/remapped_nvme", "1")
        self.session.boot_disk = "mmcblk0"
        found = erase.scan(self.session, self.fake)
        self.assertEqual([(d["facts"]["connection"], d["plan"]["refusals"]) for d in found],
                         [("mmc", ["boot"]), ("usb", ["usb"]), ("raid", ["raid"])])
        self.assertEqual([c for c in self.fake.calls if "sdb" in c], [])


if __name__ == "__main__":
    unittest.main()
