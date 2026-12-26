import json
import os
from pathlib import Path
import threading
import time
import unittest

from modules import sound
from session import collector
from tests.test_app import make

CARDS = """card 0: HDMI [HDMI], device 3: HDMI 0 [HDMI 0]
card 1: SerialSecret [SerialSecret], device 0: Analog [Analog]"""


class SoundTest(unittest.TestCase):
    def setUp(self):
        self.app, self.s, _ = make([sound])
        self.addCleanup(self.s.folder.cleanup)
        self.calls, self.played = [], []
        self.s.command = self.command
        self.page = sound.page(self.app, self.s)

    def command(self, args, **kwargs):
        self.calls.append(args)
        self.assertIn("timeout", kwargs)
        if "-l" in args:
            return CARDS
        if args[0] == "aplay":
            self.played.append(Path(args[-1]).read_bytes())
        if args[0] == "arecord":
            self.assertEqual(args[-3:-1], ["-d", "3"])
            self.path = Path(args[-1])
            self.assertTrue(str(self.path).startswith("/proc/"))
            self.path.write_bytes(b"\x00\x70" * sound.RATE * 6)
            self.assertFalse(kwargs["cancelled"]())
            self.assertGreater(self.page.worker.level, 0)

    def test_missing(self):
        self.s.command = lambda *a, **k: ""
        self.assertFalse(sound.present(self.s))
        self.app.open(self.page)
        self.assertEqual(self.s.records["sound"]["reason"], "noSound")
        self.assertEqual(self.s.records["sound"]["status"], "unsupported")
        self.app.draw()
        self.app.back()

    def test_switch_output_and_volume(self):
        self.app.open(self.page)
        self.page.select(self.page.outputs)
        self.page.body()[2].action()
        self.assertTrue(self.page.outputs[0][2])
        self.page.step()
        self.page.worker.work(self.page.outputs, self.page.inputs, self.page.volume, False)
        self.assertIn("30%", str(self.calls))
        self.assertTrue(any("plughw:0,3" in args for args in self.calls))
        self.app.back()

    def test_outputs_and_answers(self):
        self.app.open(self.page)
        self.assertEqual(self.page.outputs, [(1, 0, False), (0, 3, True)])
        self.assertNotIn("SerialSecret", str(vars(self.page)))
        self.app.draw()
        self.page.worker.work(self.page.outputs, self.page.inputs, self.page.volume, False)
        self.assertEqual(len(self.played), 3)
        left, right, both = (memoryview(pcm).cast("h") for pcm in self.played)
        self.assertFalse(any(left[1::2]))
        self.assertFalse(any(right[::2]))
        self.assertTrue(any(left[::2]) and any(right[1::2]))
        self.assertEqual(list(both[::2]), list(both[1::2]))
        self.assertLessEqual(max(sound.LEVELS), 70)
        self.assertGreater(max(memoryview(sound.tone("left", 70)).cast("h")), max(left))
        self.assertIn("15%", str(self.calls))
        self.page.answer(sound.ITEMS[0])
        self.page.finish()
        self.assertEqual(self.s.records["sound"]["answers"][sound.ITEMS[0]], "yes")

    @unittest.skipUnless(hasattr(os, "memfd_create"), "Linux")
    def test_recording_dropped_after_close(self):
        self.app.open(self.page)
        self.page.worker.work(self.page.outputs, self.page.inputs, self.page.volume, True)
        self.assertEqual(len(self.played), 1)
        self.assertEqual(len(self.played[0]), sound.RATE * 12)
        self.assertLessEqual(max(memoryview(self.played[0]).cast("h")), 22000)
        self.assertTrue(any(self.played[0]))
        self.page.answer("mic")
        self.page.finish()
        self.assertFalse(self.path.exists())
        self.assertEqual(self.page.worker.level, 0)
        for value in vars(self.page).values():
            self.assertNotIsInstance(value, (bytes, memoryview, bytearray, sound.array.array))

    def test_no_mic_data_in_record(self):
        self.app.open(self.page)
        self.page.answer("mic")
        self.page.finish()
        record = self.s.records["sound"]
        self.assertEqual(set(record), {"seconds", "finishedAtUtc", "status", "answers", "by"})
        self.assertEqual(set(record["answers"]), set(sound.ITEMS))
        self.assertEqual(set(record["answers"].values()), {"yes", "skip"})
        self.assertNotIn("SerialSecret", json.dumps(record))

    @unittest.skipUnless(hasattr(os, "memfd_create"), "Linux")
    def test_unplug_and_exception(self):
        self.app.open(self.page)

        def unplug(args, **kw):
            if args[0] == "arecord":
                self.path = Path(args[-1])
                raise collector.Unavailable("error")

        self.s.command = unplug
        self.page.worker.work(self.page.outputs, self.page.inputs, self.page.volume, True)
        self.assertEqual(self.page.worker.state, "unavailable")
        self.assertFalse(self.path.exists())
        started = threading.Event()

        def hang(args, **kw):
            if args[0] == "arecord":
                self.path = Path(args[-1])
                started.set()
                self.page.worker.stop.wait(2)
                self.assertTrue(kw["cancelled"]())

        self.s.command = hang
        self.page.start_audio(True)
        self.assertTrue(started.wait(2))
        self.app.step = lambda: 1 / 0
        with self.assertRaises(ZeroDivisionError):
            self.app.run()
        self.assertFalse(self.page.worker.thread.is_alive())
        self.assertFalse(self.path.exists())

    def test_refresh_only_during_audio(self):
        self.app.open(self.page)
        self.assertIsNone(self.page.refresh)
        started = threading.Event()

        def command(args, **kw):
            if args[0] == "aplay":
                started.set()
                self.page.worker.stop.wait(4)
        self.s.command = command
        self.addCleanup(self.page.closed)
        self.page.start_audio(False)
        self.assertTrue(started.wait(2))
        self.assertAlmostEqual(self.page.refresh, 0.12)
        self.page.worker.stop.set()
        self.page.worker.thread.join(1)
        self.assertIsNone(self.page.refresh)

    def test_stalled_read_close_and_reopen(self):
        started, release = threading.Event(), threading.Event()
        files = []

        def hang(args, **kwargs):
            if args[0] == "aplay":
                files.append(Path(args[-1]))
                started.set()
                release.wait(7)
                if kwargs["cancelled"]():
                    raise collector.Unavailable("cancelled")

        self.app.open(self.page)
        self.s.command = hang
        self.page.start_audio(False)
        try:
            self.assertTrue(started.wait(2))
            thread = self.page.worker.thread
            self.assertTrue(thread.daemon)
            before = time.monotonic()
            self.app.back()
            self.assertLess(time.monotonic() - before, 2.2)
            self.assertTrue(thread.is_alive())
            again = sound.page(self.app, self.s)
            self.app.open(again)
            self.assertIn(self.app.words("sound.busy"), str(again.body()[0].text))
            self.assertIsNone(again.worker.thread)
            self.app.back()
        finally:
            release.set()
            self.page.worker.thread.join(2)
        self.assertFalse(thread.is_alive())
        self.assertFalse(files[0].exists())
