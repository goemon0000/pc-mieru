import builtins
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import modules
import pages
import screen
import session as sessions
import ui

windows, = modules.load(("windows",))
KEY_TEXT = "FAKE0-KEY00-NEVER-READ0-00000"


def ok(value):
    return {"status": "ok", "value": value, "source": "sysfs"}


NO = {"status": "unsupported", "source": "sysfs"}


def condition(cores=4, mhz=3000, memory=8 * 1024**3, drives=(256 * 10**9,), secure=True, tpm="2.0"):
    wrap = lambda v: NO if v is None else ok(v)
    return {"cpu": {"cores": wrap(cores), "maxClockMhz": wrap(mhz)},
            "memory": {"totalBytes": wrap(memory)},
            "storage": NO if drives is None else ok([{"capacityBytes": wrap(d)} for d in drives]),
            "system": {"secureBoot": wrap(secure), "tpmVersion": wrap(tpm)}}


class Case(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.put("proc/cpuinfo", "processor : 0\nflags\t\t: fpu lm popcnt sse4_2\n")
        self.put("sys/firmware/efi/efivars/SecureBoot-8be4df61", "x")
        self.put("sys/firmware/acpi/tables/DSDT", "x")

    def put(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text)

    def run_check(self, cancelled=lambda: False, **values):
        session = sessions.Session(root=self.root, clock=lambda: 0.0)
        session.condition = condition(**values)
        words = ui.Words()
        words.add(windows.TEXT)
        return windows.run(session, words, lambda *a: None, cancelled), words

    def test_all_read_and_met_still_leaves_the_cpu_list_open(self):
        record, t = self.run_check()
        self.assertEqual(record["status"], "passed")
        self.assertEqual({k for k, v in record["items"].items() if v != "met"}, {"cpuList"})
        self.assertIs(record["windowsKeyInFirmware"], False)
        self.assertIn(t("windows.byTool"), [row[1] for row in windows.lines(record, t)])

    def test_the_borders(self):
        for name, value, item, state in (
                ("cores", 2, "cpu", "met"), ("cores", 1, "cpu", "unmet"),
                ("mhz", 1000, "cpu", "met"), ("mhz", 999, "cpu", "unmet"), ("mhz", None, "cpu", "unknown"),
                ("memory", 4 * 1024**3, "memory", "met"), ("memory", 4 * 1024**3 - 1, "memory", "unmet"),
                ("memory", None, "memory", "unknown"),
                ("drives", (64 * 10**9,), "storage", "met"), ("drives", (62_537_072_640,), "storage", "unknown"),
                ("drives", (60_022_480_896,), "storage", "unmet"), ("drives", (10**10, 10**12), "storage", "met"),
                ("drives", (10**10, None), "storage", "unknown"), ("drives", (), "storage", "unknown"),
                ("drives", None, "storage", "unknown"),
                ("tpm", "1.2", "tpm", "unmet"), ("tpm", None, "tpm", "unknown"), ("secure", False, "secureBoot", "met")):
            with self.subTest((name, value)):
                record, _ = self.run_check(**{name: value})
                self.assertEqual(record["items"][item], state)
                self.assertEqual(record["status"], {"met": "passed", "unmet": "attention", "unknown": "unsupported"}[state])

    def test_instructions_and_a_broken_cpuinfo(self):
        self.put("proc/cpuinfo", "flags : fpu lm sse4_2\n")
        record, _ = self.run_check()
        self.assertEqual((record["items"]["instructions"], record["status"]), ("unmet", "attention"))
        self.put("proc/cpuinfo", "\x00garbage")
        record, _ = self.run_check()
        self.assertEqual((record["items"]["instructions"], record["items"]["cpu"]), ("unknown", "unknown"))
        self.assertIsNone(record["sse42"])

    def test_firmware_without_secure_boot_and_a_legacy_start(self):
        (self.root / "sys/firmware/efi/efivars/SecureBoot-8be4df61").unlink()
        record, _ = self.run_check(secure=None)
        self.assertEqual(record["items"]["secureBoot"], "unknown")  # no variables could be read
        self.put("sys/firmware/efi/efivars/BootOrder-8be4df61", "x")
        record, _ = self.run_check(secure=None)
        self.assertEqual(record["items"]["secureBoot"], "unmet")
        for path in (self.root / "sys/firmware/efi/efivars").iterdir():
            path.unlink()
        (self.root / "sys/firmware/efi/efivars").rmdir()
        (self.root / "sys/firmware/efi").rmdir()
        record, t = self.run_check(secure=None)
        self.assertEqual((record["uefiBoot"], record["items"]["uefi"], record["items"]["secureBoot"]),
                         (False, "unknown", "unknown"))
        self.assertIn(t("windows.legacy"), [row[1] for row in windows.lines(record, t)])
        self.assertEqual(windows.after(record), ["windows.nextUefi"])

    def test_the_key_table_is_never_opened(self):
        self.put("sys/firmware/acpi/tables/MSDM", KEY_TEXT)
        opened = []

        def guard(real):
            def call(path, *args, **kwargs):
                if "MSDM" in str(path):
                    opened.append(path)
                    raise AssertionError("MSDM opened")
                return real(path, *args, **kwargs)
            return call
        with patch.object(builtins, "open", guard(builtins.open)), patch.object(io, "open", guard(io.open)), \
                patch.object(os, "open", guard(os.open)), patch.object(Path, "open", guard(Path.open)):
            record, t = self.run_check()
        self.assertEqual(opened, [])
        self.assertIs(record["windowsKeyInFirmware"], True)
        self.assertNotIn(KEY_TEXT, json.dumps(record) + str(windows.lines(record, t)))

    def test_it_uses_the_measurement_that_is_there_and_measures_without_one(self):
        def measure(session, progress=None):
            session.condition = condition(cores=1)
            return session.condition
        with patch.object(sessions.Session, "measure", measure):
            session = sessions.Session(root=self.root, command=None)
            record = windows.run(session, lambda key: key, lambda *a: None, lambda: False)
        self.assertEqual(record["cpuCores"], 1)
        with patch.object(sessions.Session, "measure", side_effect=AssertionError):
            self.run_check()

    def test_stop(self):
        record, t = self.run_check(cancelled=lambda: True)
        self.assertEqual(record["status"], "cancelled")
        self.assertEqual(windows.lines(record, t), [])

    def test_the_page_draws_at_both_sizes_in_both_languages(self):
        record, _ = self.run_check(tpm=None)
        for size in ((640, 480), (1366, 768)):
            for language in ("ja", "en"):
                words = ui.Words(language)
                words.add(pages.TEXT)
                words.add(windows.TEXT)
                app = ui.App(screen.MemoryScreen(*size), None, words)
                session = sessions.Session()
                session.record(windows, record)
                app.open(pages.CheckPage(app, session, windows))
                app.draw()
                self.assertIn("start", [widget.id for widget, box in app.hits if box])


if __name__ == "__main__":
    unittest.main()
