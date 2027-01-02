import errno
import json
import os
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

import modules
import pages
import screen
import session as sessions
import ui

drives = modules.load(("drives",))[0]

KIB = 1024
SIZE = 640 * KIB
SERIAL = "FAKESERIAL0001"
WWN = "5000fake00000001"


def ata(**changed):
    values = {"model": "Example HDD " + "with a long name", "temperature": 30, "reallocated": 0, "pending": 0,
              "logged": 0, "passed": True, **changed}
    return {"model_name": values["model"], "serial_number": SERIAL, "wwn": {"naa": 5, "id": 1},
            "smart_status": {"passed": values["passed"]}, "temperature": {"current": values["temperature"]},
            "ata_smart_attributes": {"table": [{"id": 5, "raw": {"value": values["reallocated"]}},
                                               {"id": 197, "raw": {"value": values["pending"]}}]},
            "ata_smart_error_log": {"summary": {"count": values["logged"]}}}


class Box(unittest.TestCase):
    """Fake drives are files under a temporary root. Their time comes from the reads."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.now, self.listed, self.answers, self.commands = 0.0, [], {}, []
        self.seconds = lambda name, offset: 0.001
        self.fail = lambda name, offset, length: None
        real = drives.Drive.read
        test = self

        def read(drive, offset, length):
            name = test.fds[drive.fd]
            test.now += test.seconds(name, offset)
            code = test.fail(name, offset, length)
            if code:
                raise OSError(code, "SECRET")
            return real(drive, offset, length)

        self.fds, self.flags = {}, []
        opened = os.open

        def open_(path, flags, *args):
            fd = opened(path, flags, *args)
            if Path(path).parent == self.root / "dev":
                self.fds[fd] = Path(path).name
                self.flags.append(flags)
            return fd

        for target in (patch.object(drives.Drive, "read", read), patch.object(drives.os, "open", open_),
                       patch.object(sessions.collector.Collector, "list_drives", lambda looker: list(self.listed)),
                       patch.multiple(drives, SEGMENT=16 * KIB, SEGMENTS=9, CHUNK=8 * KIB)):
            target.start()
            self.addCleanup(target.stop)
        self.session = sessions.Session(self.root, self.command, sleep=lambda s: time.sleep(0.001),
                                        clock=lambda: self.now)
        self.words = ui.Words()
        self.words.add(pages.TEXT)
        self.words.add(drives.TEXT)
        self.words.add(ui.COMMON)

    def put(self, path, text):
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_bytes(text if isinstance(text, bytes) else text.encode())

    def add(self, name="sda", kind="ata", size=SIZE, smart=None):
        self.listed.append((name, kind, {}, "unsupported"))
        self.put("dev/" + name, b"\x5a" * size)
        base = f"sys/class/block/{name}"
        self.put(base + "/size", str(size // 512))
        self.put(base + "/device/model", "Example Drive")
        self.put(base + "/device/serial", SERIAL)
        self.put(base + "/wwid", "naa." + WWN)
        self.answers[name] = list(smart or [ata()])

    def command(self, args, accepted=None, binary=False):
        self.commands.append(args)
        answers = self.answers[Path(args[-1]).name]
        answer = answers.pop(0) if len(answers) > 1 else answers[0]
        if isinstance(answer, Exception):
            raise answer
        return json.dumps(answer)

    def run_check(self, targets=None, cancelled=lambda: False, progress=lambda text, part=None: None, others=None):
        record = drives.run(self.session, self.words, progress, cancelled, targets, others)
        self.session.record(drives, record)
        return record

    def one(self, **kw):
        record = self.run_check(**kw)
        return record, record["drives"][0]


class Reading(Box):
    def test_a_good_drive_is_only_read(self):
        self.add()
        record, entry = self.one()
        self.assertEqual((record["status"], entry["status"], entry["mode"]), ("passed", "passed", "quick"))
        self.assertEqual((entry["segmentsPlanned"], entry["segmentsRead"], entry["bytesRead"]), (9, 9, 9 * 16 * KIB))
        lbas = [lba for lba, _ in entry["speedByLba"]]
        self.assertEqual((lbas[0], lbas[-1], len(lbas)), (0, (SIZE - 16 * KIB) // 512, 9))
        self.assertTrue(any(abs(lba - SIZE // 1024) < 32 for lba in lbas), "the middle")
        self.assertTrue(self.flags)
        for flags in self.flags:
            self.assertEqual(flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC), 0)
        self.assertEqual((self.root / "dev/sda").read_bytes(), b"\x5a" * SIZE)
        self.assertEqual(self.commands[0], ["smartctl", "-a", "-j", "-d", "sat", "/dev/sda"])
        self.assertFalse([a for a in self.commands if "-t" in a or a[0] != "smartctl"])

    def test_the_program_has_no_way_to_write(self):
        source = Path(drives.__file__).read_text(encoding="utf-8")
        for word in ("O_WRONLY", "O_RDWR", "os.write", "pwrite", "open(path, \"", "write_"):
            self.assertNotIn(word, source)

    def test_the_whole_drive(self):
        self.add()
        _, entry = self.one(targets={"sda": True})
        self.assertEqual((entry["mode"], entry["bytesRead"], entry["coveragePercent"]), ("full", SIZE, 100))

    def test_speeds_of_a_long_full_read_are_averaged(self):
        self.add()
        with patch.object(drives, "BUCKETS", 7):
            _, entry = self.one(targets={"sda": True})
        self.assertEqual((entry["segmentsRead"], len(entry["speedByLba"])), (40, 7))

    def test_a_bad_place_is_found(self):
        self.add()
        bad = SIZE - 8 * KIB
        self.fail = lambda name, offset, length: errno.EIO if offset <= bad < offset + length else None
        record, entry = self.one()
        self.assertEqual((record["status"], entry["status"], entry["reason"]), ("failed", "failed", "readErrors"))
        self.assertEqual((entry["readErrors"], entry["errorLbas"]), (1, [bad // 512]))
        self.assertNotIn("SECRET", json.dumps(record))

    def test_an_error_that_does_not_come_back_still_counts(self):
        self.add()
        left = [errno.EIO]
        self.fail = lambda name, offset, length: left.pop() if offset == 0 and length > 4096 and left else None
        _, entry = self.one()
        self.assertEqual((entry["status"], entry["readErrors"], entry["errorLbas"]), ("failed", 1, [0]))

    def test_many_errors_end_the_drive(self):
        self.add()
        self.fail = lambda name, offset, length: errno.EIO
        with patch.object(drives, "MAX_ERRORS", 5):
            _, entry = self.one()
        self.assertEqual((entry["readErrors"], entry["stoppedBy"]), (5, "tooManyErrors"))

    def test_a_drive_that_disappears_is_not_called_damaged(self):
        self.add()
        self.fail = lambda name, offset, length: errno.ENODEV
        record, entry = self.one()
        self.assertEqual((record["status"], entry["reason"], entry["readErrors"]), ("error", "gone", 0))
        self.assertEqual(record["reason"], "gone")

    def test_a_very_slow_place(self):
        self.add()
        # 16 KiB a segment: 0.001 s is about 16 MB/s, 1 s is far below the floor.
        self.seconds = lambda name, offset: 1.5 if offset == 0 else 0.000001
        _, entry = self.one()
        self.assertEqual((entry["status"], entry["reason"], entry["slowSegments"]), ("attention", "slow", 1))
        self.assertEqual(entry["slowSegmentLbas"], [0])
        self.assertGreaterEqual(entry["slowReads"], 1)
        self.assertEqual(entry["maxReadMs"], 1500)

    def test_slow_is_judged_against_the_drive_itself(self):
        second = 16 * KIB / 1e6
        def speeds(*mb):
            return drives.speed_values([(i * 32, 16 * KIB, second / m) for i, m in enumerate(mb)], 512)
        self.assertEqual(speeds(100, 100, 100, 100, 21)["slowSegments"], 0)
        self.assertEqual(speeds(100, 100, 100, 100, 19)["slowSegments"], 1)
        self.assertEqual(speeds(3000, 3000, 3000, 3000, 60)["slowSegments"], 0)
        self.assertEqual(speeds(20, 20, 20, 20, 6)["slowSegments"], 0)
        self.assertEqual(speeds(20, 20, 20, 20, 4)["slowSegments"], 1)

    def test_the_sample_ends_at_its_time_limit(self):
        self.add()
        self.seconds = lambda name, offset: 5
        with patch.object(drives, "QUICK_SECONDS", 30):
            _, entry = self.one()
        self.assertEqual(entry["stoppedBy"], "timeLimit")
        self.assertLess(entry["segmentsRead"], 9)
        # What was read still reaches both ends of the drive.
        lbas = [lba for lba, _ in entry["speedByLba"]]
        self.assertEqual((lbas[0], lbas[-1]), (0, (SIZE - 16 * KIB) // 512))

    def test_a_drive_that_stops_answering_does_not_hold_the_next(self):
        self.add("sda")
        self.add("sdb")
        release = threading.Event()
        self.addCleanup(release.set)

        def seconds(name, offset):
            if name == "sda":
                release.wait(10)
            return 0.001
        self.seconds = seconds

        def sleep(amount):
            time.sleep(0.001)
            if self.commands[-1][-1] == "/dev/sda":
                self.now += 5
        self.session.sleep = sleep
        record = self.run_check()
        first, second = record["drives"]
        self.assertEqual((first["status"], first["reason"], first["stoppedResponding"]), ("attention", "noResponse", True))
        self.assertEqual(drives.after(record)[0], "drives.nextKeep")
        self.assertEqual(second["status"], "passed")
        self.assertEqual(sum(a[-1] == "/dev/sda" for a in self.commands), 2)  # before, and the second baseline

    def test_stop(self):
        self.add("sda")
        self.add("sdb")
        stop = []
        self.seconds = lambda name, offset: stop.append(1) or 0.001
        record = self.run_check(cancelled=lambda: bool(stop))
        self.assertEqual(record["status"], "cancelled")
        self.assertEqual([e["device"] for e in record["drives"]], ["sda"])
        self.assertNotIn("sdb", self.fds.values())

    def test_no_drive(self):
        self.listed = [(None, "hiddenNvme", {}, "notCollected")]
        record = self.run_check()
        self.assertEqual((record["status"], record["reason"], record["notChecked"]), ("unsupported", "noDrive", 1))
        self.assertEqual(drives.after(record), ["drives.nextHidden"])
        self.assertTrue(drives.lines(record, self.words))

    def test_the_list_cannot_be_read(self):
        with patch.object(sessions.collector.Collector, "list_drives", side_effect=OSError("SECRET")):
            self.assertEqual(self.run_check(), {"status": "error", "reason": "listFailed", "seconds": 0})

    def test_found_errors_stay_until_the_whole_drive_reads_clean(self):
        self.add()
        self.fail = lambda name, offset, length: errno.EIO if offset == 0 and length > 4096 else None
        self.run_check()
        self.fail = lambda name, offset, length: None
        self.assertEqual(self.run_check()["status"], "failed")
        self.assertEqual(self.run_check({"sda": True})["status"], "passed")

    def test_one_drive_keeps_the_result_of_the_other(self):
        self.add("sda")
        self.add("sdb")
        self.run_check()
        record = self.run_check({"sdb": True})
        self.assertEqual([(e["device"], e["mode"]) for e in record["drives"]], [("sda", "quick"), ("sdb", "full")])


class BesideOthers(Box):
    """others: set when the CPU and memory checks have ended."""

    def setUp(self):
        super().setUp()
        self.others = threading.Event()
        wide = patch.object(drives, "WIDE_SEGMENTS", 21)
        wide.start()
        self.addCleanup(wide.stop)

    def test_more_places_are_read_and_nobody_waits_without_need(self):
        self.add()
        record, entry = self.one(others=self.others)  # they never end: a wait would hang here
        self.assertEqual((record["status"], entry["mode"], entry["stoppedBy"]), ("passed", "beside", None))
        self.assertEqual((entry["segmentsRead"], entry["bytesRead"]), (21, 21 * 16 * KIB))
        self.assertEqual(entry["slowSegmentsReadAgain"], 0)
        _, entry = self.one()
        self.assertEqual((entry["mode"], entry["segmentsRead"], entry["slowSegmentsReadAgain"]), ("quick", 9, None))

    def test_it_ends_with_the_others_but_reads_a_minute_at_least(self):
        self.add()
        for ended, places in ((0, 6), (100, 10)):
            self.now, self.others = 0.0, threading.Event()

            def seconds(name, offset, ended=ended):
                if self.now >= ended:
                    self.others.set()
                return 5  # a place takes 10 s
            self.seconds = seconds
            with patch.multiple(drives, FLOOR_MB=0, SLOW_MB=0):
                _, entry = self.one(others=self.others)
            self.assertEqual((entry["status"], entry["stoppedBy"], entry["segmentsRead"]),
                             ("passed", "timeLimit", places))
            texts = [text for text, _, _ in drives.lines(self.session.records["drives"], self.words)]
            self.assertNotIn(self.words("drives.timeLimit"), texts)
            self.assertIn(self.words("drives.besideAbout"), texts)

    def slow_place(self, when):
        """The first place is slow under that condition. The others end once the drive waits for them."""
        self.add()
        self.seconds = lambda name, offset: 1.5 if offset < 16 * KIB and when() else 0.000001
        real = self.session.sleep

        def sleep(seconds):
            if self.now > 1 and len(self.session_scan().speeds) == 21:
                self.others.set()
            real(seconds)
        self.session.sleep = sleep
        scans, made = [], drives.Scan
        self.session_scan = lambda: scans[-1]

        class Kept(made):
            def __init__(scan, *args):
                scans.append(scan)
                super().__init__(*args)
        with patch.object(drives, "Scan", Kept):
            return self.one(others=self.others)[1]

    def test_a_place_that_was_slow_only_beside_the_others_is_fine(self):
        entry = self.slow_place(lambda: not self.others.is_set())
        self.assertEqual((entry["status"], entry["slowSegments"], entry["slowSegmentsReadAgain"]), ("passed", 0, 1))
        self.assertEqual((entry["segmentsRead"], entry["bytesRead"]), (21, 21 * 16 * KIB))

    def test_a_place_that_stays_slow_counts(self):
        entry = self.slow_place(lambda: True)
        self.assertEqual((entry["status"], entry["reason"], entry["slowSegmentLbas"]), ("attention", "slow", [0]))
        self.assertEqual((entry["segmentsRead"], entry["slowSegmentsReadAgain"]), (21, 1))

    def test_a_stop_while_a_place_is_read_again_keeps_its_first_value(self):
        def when():
            if self.others.is_set():
                self.session_scan().stop.set()
            return not self.others.is_set()
        entry = self.slow_place(when)
        self.assertEqual((entry["segmentsRead"], entry["slowSegments"], entry["slowSegmentsReadAgain"]), (21, 1, 0))

    def test_a_stop_ends_the_wait_for_the_others(self):
        self.add()
        self.seconds = lambda name, offset: 1.5 if offset < 16 * KIB else 0.000001
        stop = []

        def progress(text, part=0):
            if part == 1:
                stop.append(1)
        record, entry = self.one(others=self.others, cancelled=lambda: bool(stop), progress=progress)
        self.assertEqual((record["status"], entry["bytesRead"]), ("cancelled", 21 * 16 * KIB))
        self.assertEqual(entry["slowSegments"], 1, "the value of the first reading stays")

    def test_the_drives_are_read_at_the_same_time(self):
        self.add("sda")
        self.add("sdb")
        both, begun = threading.Barrier(2, timeout=5), set()

        def seconds(name, offset):
            if name not in begun:
                begun.add(name)
                both.wait()
            return 0.000001  # the drives share the clock here
        self.seconds = seconds
        record = self.run_check(others=self.others)
        self.assertEqual([(e["device"], e["status"], e["segmentsRead"]) for e in record["drives"]],
                         [("sda", "passed", 21), ("sdb", "passed", 21)])

    def test_an_error_is_found_and_only_the_whole_drive_clears_it(self):
        self.add()
        self.fail = lambda name, offset, length: errno.EIO if offset == 0 else None
        self.assertEqual(self.run_check(others=self.others)["status"], "failed")
        self.fail = lambda name, offset, length: None
        self.assertEqual(self.run_check(others=self.others)["status"], "failed", "a part of the places")
        with patch.object(drives, "WIDE_SEGMENTS", 100):
            record, entry = self.one(others=self.others)
        self.assertEqual((record["status"], entry["coveragePercent"]), ("passed", 100))


class Smart(Box):
    def test_a_count_that_rises(self):
        self.add(smart=[ata(), ata(), ata(pending=8)])
        record, entry = self.one()
        self.assertEqual((record["status"], entry["reason"]), ("attention", "smartIncreased"))
        self.assertEqual(entry["smart"]["increased"], ["pendingSectors"])
        self.assertEqual((entry["smart"]["before"]["pendingSectors"], entry["smart"]["after"]["pendingSectors"]), (0, 8))

    def test_a_count_that_stays_and_a_temperature_that_rises_pass(self):
        self.add(smart=[ata(reallocated=12), ata(reallocated=12), ata(reallocated=12, temperature=45)])
        _, entry = self.one()
        self.assertEqual((entry["status"], entry["smart"]["after"]["temperatureC"]), ("passed", 45))

    def test_what_smartctl_itself_logs_is_not_the_drive(self):
        self.add(smart=[ata(logged=3), ata(logged=4), ata(logged=5)])
        self.assertEqual(self.one()[1]["status"], "passed")
        self.answers["sda"] = [ata(logged=5), ata(logged=6), ata(logged=8)]
        self.assertEqual(self.one()[1]["smart"]["increased"], ["errorLogEntries"])

    def test_the_drive_says_it_is_failing(self):
        self.add(smart=[ata(passed=False)])
        self.assertEqual(self.one()[1]["reason"], "smartFailing")

    def test_nvme(self):
        log = {"critical_warning": 0, "temperature": 41, "media_errors": 0, "num_err_log_entries": 2}
        self.add("nvme0n1", "nvme", smart=[{"model_name": "Example NVMe", "nvme_smart_health_information_log": log},
                                           {"nvme_smart_health_information_log": log},
                                           {"nvme_smart_health_information_log": {**log, "media_errors": 1}}])
        _, entry = self.one()
        self.assertEqual(self.commands[0], ["smartctl", "-a", "-j", "/dev/nvme0n1"])
        self.assertEqual((entry["bus"], entry["smart"]["increased"]), ("nvme", ["mediaErrors"]))
        self.assertIsNone(entry["smart"]["before"]["reallocatedSectors"])

    def test_no_tool_still_reads_the_drive(self):
        self.add(smart=[sessions.collector.Unavailable("gone")])
        _, entry = self.one()
        self.assertEqual((entry["status"], entry["smart"]["reason"], entry["smart"]["before"]),
                         ("passed", "commandFailed", None))
        self.assertEqual(entry["model"], "Example Drive")

    def test_answers_that_are_not_what_was_expected(self):
        self.add(smart=[{"ata_smart_attributes": [], "smart_status": "yes", "ata_smart_error_log": 1}])
        _, entry = self.one()
        self.assertEqual(entry["status"], "passed")
        self.assertIsNone(entry["smart"]["before"]["smartPassed"])

    def test_no_serial_number_in_the_record_or_on_the_screen(self):
        self.add(smart=[ata(model="Example " + SERIAL)])
        record, entry = self.one()
        self.assertIsNone(entry["model"])
        text = json.dumps(record) + str(drives.lines(record, self.words))
        self.assertNotIn(SERIAL.lower(), text.lower())
        self.assertNotIn(WWN, text.lower())


class Screen(Box):
    def test_pages_in_both_languages_and_sizes(self):
        self.add(smart=[ata(), ata(), ata(pending=8)])
        self.fail = lambda name, offset, length: errno.EIO if offset == 0 and length > 4096 else None
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                words = ui.Words(language)
                words.add(pages.TEXT)
                words.add(drives.TEXT)
                app = ui.App(screen.MemoryScreen(*size), None, words)
                page = drives.page(app, self.session)
                app.open(page)
                app.draw()
                self.assertEqual([w.id for w, _ in app.hits], ["sda.quick", "sda.full", "back"])
                app.handle(("key", "enter", 0, 1))
                while app.page is not page:
                    app.page.job.thread.join(5)
                    app.step()
                app.draw()
                self.assertEqual(self.session.records["drives"]["status"], "failed")
                for widget in page.body():
                    widget.height(app, app.screen.width - 48)


@unittest.skipUnless(os.name == "posix", "needs symbolic links")
class Listing(unittest.TestCase):
    """The collector's rules, over a fake /sys."""

    def test_only_drives_inside_the_pc(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "sys/class/block").mkdir(parents=True)

            def add(name, where, removable="0"):
                target = root / "sys/devices" / where / "block" / name
                (target / "queue").mkdir(parents=True)
                (target / "removable").write_text(removable)
                (target / "size").write_text("2048")
                (root / "sys/class/block" / name).symlink_to(target)

            sata = "pci0000:00/0000:00:17.0/ata1/host0/target0:0:0/0:0:0:0"
            add("sda", sata)
            add("sdb", "pci0000:00/0000:00:14.0/usb1/1-1/host6")  # a USB disk that says it is fixed
            add("sdc", sata.replace("ata1", "ata2"))  # what the PC was started from
            add("sr0", sata.replace("ata1", "ata3"), "1")
            for name in ("loop0", "zram0", "ram0"):
                add(name, "virtual")
            found, hidden = drives.find_drives(sessions.Session(root, boot_disk="sdc"))
            self.assertEqual(([d["device"] for d in found], hidden), (["sda"], 0))
            self.assertEqual((found[0]["bus"], found[0]["capacityBytes"]), ("sata", 2048 * 512))


if __name__ == "__main__":
    unittest.main()
